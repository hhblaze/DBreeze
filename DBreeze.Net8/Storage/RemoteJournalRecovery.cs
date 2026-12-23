using System;
using System.IO;
using DBreeze.Storage.RemoteInstance;

namespace DBreeze.Storage
{
    // Only allocated for a RemoteInstance participant of a durable decision.
    internal sealed class RemoteRecoverySettings : TrieSettings
    {
        internal const byte Check = 13;
        internal const byte OpenExisting = 14;
        internal bool ExistingOnly { get; private set; }

        internal void CheckFile(IRemoteInstanceCommunicator transport, string path, ref bool? supportsCheck)
        {
            // Only the side-effect-free negotiation can select the legacy path.
            // Never translate a failed check, ambiguous Open or lost reply into a retry.
            supportsCheck ??= Negotiate(transport);
            ExistingOnly = supportsCheck.Value;
            if (ExistingOnly)
            {
                byte[] result = transport.Send(RemoteInstanceCommander.NameCommand(Check, path));
                if (result == null || result.Length != 9 || result[0] != 1)
                    throw new IOException($"Could not check remote journal participant '{path}'.");
                long length = BitConverter.ToInt64(result, 1);
                if (length == -1)
                    throw new FileNotFoundException("Missing remote journal participant.", path);
                ValidateLength(path, length);
                return;
            }

            // A legacy Open may create empty files. Do not initialize a root or
            // touch a rollback marker while inspecting its reported data length.
            var probe = new RemoteInstanceCommander(transport);
            probe.OpenRemoteTable(path);
            try { ValidateLength(path, probe.DataFileLength); }
            finally { probe.CloseRemoteTable(); }
        }

        internal void ValidateLength(string path, long length)
        {
            if (length < ROOT_SIZE)
                throw new InvalidDataException($"Remote journal participant '{path}' has an incomplete root.");
        }

        private static bool Negotiate(IRemoteInstanceCommunicator transport)
        {
            byte[] result = transport.Send(new byte[] { 1, Check });
            if (result is [255])
                return false;
            if (result is [1, Check])
                return true;
            throw new InvalidDataException("Invalid remote recovery capability response.");
        }
    }
}

namespace DBreeze.Storage.RemoteInstance
{
    public partial class RemoteTablesHandler
    {
        // The two-byte query announces support for both recovery commands.
        // The named query neither registers an open nor creates any files.
        private byte[] CheckParticipant(byte[] packet)
        {
            if (packet.Length == 2)
                return new byte[] { 1, RemoteRecoverySettings.Check };
            if (!TryReadTablePath(packet, out string fileName))
                return ErrorResponse();

            _sync.EnterReadLock();
            try
            {
                if (_disposed)
                    return ErrorResponse();
                long length;
                if (_tIds.TryGetValue(fileName, out ulong id))
                    length = _t[id].OpenedDataLength();
                else
                {
                    try
                    {
                        using var data = File.OpenHandle(fileName, FileMode.Open, FileAccess.Read, FileShare.None);
                        length = RandomAccess.GetLength(data);
                    }
                    catch (FileNotFoundException) { length = -1; }
                    catch (DirectoryNotFoundException) { length = -1; }
                }

                byte[] result = new byte[9];
                result[0] = 1;
                BitConverter.TryWriteBytes(result.AsSpan(1), length);
                return result;
            }
            finally { _sync.ExitReadLock(); }
        }
    }
}
