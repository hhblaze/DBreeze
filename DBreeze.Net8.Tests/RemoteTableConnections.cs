// Include in a .NET 8 server using a reference-counted DBreeze handler (1.143 or later).
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using DBreeze.Storage.RemoteInstance;

namespace DBreeze.Deployment;

/// <summary>
/// One host per database root. Allocate one connection per transport lifetime.
/// Dispatch a request once. Dispose that connection when the transport ends,
/// including a failed send of the reply. Never reuse it for a reconnect.
/// </summary>
internal sealed class RemoteTableConnections : IDisposable
{
    private readonly RemoteTablesHandler handler;
    private readonly ReaderWriterLockSlim gate = new();
    private readonly Dictionary<ulong, int> totals = new();
    private bool disposed;

    internal RemoteTableConnections(string databaseRoot)
    {
        // Old handlers close a shared file on the first Close.
        var version = typeof(RemoteTablesHandler).Assembly.GetName().Version;
        if (version is null || version < new Version(1, 143))
            throw new NotSupportedException("The server requires a reference-counted DBreeze handler (1.143 or later).");
        handler = new RemoteTablesHandler(databaseRoot);
    }

    internal Connection Connect()
    {
        gate.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return new Connection(this);
        }
        finally { gate.ExitReadLock(); }
    }

    public void Dispose()
    {
        gate.EnterWriteLock();
        try
        {
            if (disposed) return;
            disposed = true;
            totals.Clear();
            handler.Dispose();
        }
        finally { gate.ExitWriteLock(); }
    }

    internal sealed class Connection : IDisposable
    {
        private const byte Open = 1, Close = 2, Delete = 3, Check = 13, OpenExisting = 14;
        private readonly RemoteTableConnections host;
        private readonly Dictionary<ulong, int> opens = new();
        private bool disposed;

        internal Connection(RemoteTableConnections host) => this.host = host;

        internal byte[] ParseProtocol(byte[] request)
        {
            if (request is not [1, _, ..]) return [255];
            byte command = request[1];
            if (command is Open or OpenExisting or Close or Delete)
            {
                host.gate.EnterWriteLock();
                try
                {
                    if (disposed || host.disposed) return [255];
                    if (command is Open or OpenExisting)
                    {
                        byte[] result = host.handler.ParseProtocol(request);
                        if (result is { Length: 33 } && result[0] == 1)
                        {
                            // Record the server result before handing the reply to the transport.
                            ulong id = BitConverter.ToUInt64(result, 1);
                            opens[id] = opens.GetValueOrDefault(id) + 1;
                            host.totals[id] = host.totals.GetValueOrDefault(id) + 1;
                        }
                        return result;
                    }

                    if (request.Length != 10) return [255];
                    ulong file = BitConverter.ToUInt64(request, 2);
                    if (!opens.TryGetValue(file, out int count)) return [255];
                    // Native Delete closes all references. Recreate needs exclusive ownership.
                    int total = host.totals[file];
                    if (command == Delete && total != 1) return [255];
                    byte[] reply = host.handler.ParseProtocol(request);
                    if (reply is [1])
                    {
                        Release(opens, file, count);
                        Release(host.totals, file, total);
                    }
                    return reply;
                }
                finally { host.gate.ExitWriteLock(); }
            }

            // Reads and writes can proceed concurrently. Disconnect waits for in-flight calls.
            host.gate.EnterReadLock();
            try
            {
                if (disposed || host.disposed) return [255];
                if (command != Check && (request.Length < 10 || !opens.ContainsKey(BitConverter.ToUInt64(request, 2))))
                    return [255];
                return host.handler.ParseProtocol(request);
            }
            finally { host.gate.ExitReadLock(); }
        }

        private static void Release(Dictionary<ulong, int> counts, ulong id, int count)
        {
            if (count == 1) counts.Remove(id);
            else counts[id] = count - 1;
        }

        public void Dispose()
        {
            host.gate.EnterWriteLock();
            try
            {
                if (disposed) return;
                disposed = true;
                if (host.disposed || opens.Count == 0) return;

                // Only openings confirmed by this server and not yet closed are outstanding.
                byte[] close = new byte[10];
                close[0] = 1;
                close[1] = Close;
                bool failed = false;
                foreach (var pair in opens)
                {
                    BitConverter.TryWriteBytes(close.AsSpan(2), pair.Key);
                    for (int i = 0; i < pair.Value; i++)
                    {
                        if (host.handler.ParseProtocol(close) is not [1])
                        {
                            failed = true;
                            break;
                        }
                        Release(host.totals, pair.Key, host.totals[pair.Key]);
                    }
                }
                opens.Clear();
                if (failed)
                    throw new IOException("The server could not release all remote table handles on disconnect.");
            }
            finally { host.gate.ExitWriteLock(); }
        }
    }
}
