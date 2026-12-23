using DBreeze;
using DBreeze.Exceptions;
using DBreeze.Storage;
using DBreeze.Storage.RemoteInstance;

internal static class RemoteCommitTests
{
    // Use the real server. Drop one request or its reply, then let traffic
    // through again. A second failure during undo used to leave Count != rows.
    private sealed class Link(RemoteTablesHandler server, int target, bool after)
        : IRemoteInstanceCommunicator
    {
        internal bool Active, Failed;
        internal int WritesAfterLoss;
        private int markers;

        public byte[] Send(byte[] packet)
        {
            byte command = packet[1];
            if (Failed && command is 3 or 4 or 5 or 6 or 10 or 11 or 12)
            {
                if (++WritesAfterLoss == 2)
                    throw new IOException("Interrupted undo");
            }

            // v1 writes a signed Int64 zero in its sortable big-endian form.
            bool lose = Active && !Failed && command == 6 &&
                packet.AsSpan(19).SequenceEqual(new byte[] { 128, 0, 0, 0, 0, 0, 0, 0 }) &&
                ++markers == target;
            if (lose && !after)
            {
                Failed = true;
                throw new IOException("Request lost");
            }

            byte[] result = server.ParseProtocol(packet);
            if (lose)
            {
                if (result[0] != 1)
                    throw new Exception("Server rejected the marker.");
                Failed = true;
                throw new IOException("Reply lost");
            }
            return result;
        }
    }

    private static DBreezeConfiguration Config(Link link) => new()
    {
        Storage = DBreezeConfiguration.eStorage.RemoteInstance,
        DBreezeDataFolderName = "db",
        RICommunicator = link
    };

    internal static void RecoverCommitDecision(string testRoot)
    {
        string root = Path.Combine(testRoot, "decision-" + Guid.NewGuid().ToString("N"));
        foreach (bool after in new[] { false, true })
        {
            Verify(Path.Combine(root, "single-" + after), ["a"], 1, after);
            // Journal decision, first and second table, removal of decision.
            for (int marker = 1; marker <= 4; marker++)
                Verify(Path.Combine(root, $"pair-{after}-{marker}"), ["a", "b"], marker, after);
        }
        VerifyStorage(Path.Combine(root, "storage"));
        Directory.Delete(root, recursive: true);
    }

    private static void Verify(string root, string[] names, int marker, bool after)
    {
        using var server = new RemoteTablesHandler(root);
        var link = new Link(server, marker, after);
        using (var db = new DBreezeRemoteEngine(Config(link)))
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables(names);
            foreach (string name in names)
            {
                tx.Insert(name, 1, 100);
                tx.Insert(name, 2, "before");
            }
            tx.Commit();
            foreach (string name in names)
            {
                tx.Insert(name, 1, 101);
                tx.Insert(name, 2, "after commit");
                tx.Insert(name, 3, 313);
            }
            link.Active = true;
            Exception failure = null;
            try { tx.Commit(); }
            catch (Exception ex) when (link.Failed) { failure = ex; }
            if (failure == null || db.DBisOperable || failure.GetBaseException() is not IOException)
                throw new Exception("The interrupted commit must stop the engine and report the transport error.", failure);
            if (marker is 1 or 4 && failure is not TableNotOperableException)
                throw new Exception("Expected an unconfirmed storage decision.", failure);
        }
        if (link.WritesAfterLoss != 0)
            throw new Exception("Remote data was changed after the decision became uncertain.");

        // After the first journal marker all participants must be finalized,
        // even if the request for an individual participant never arrived.
        bool committed = after || marker > 1;
        using var reopened = new DBreezeRemoteEngine(Config(new Link(server, 0, false)));
        using var read = reopened.GetTransaction();
        foreach (string name in names)
        {
            var third = read.Select<int, int>(name, 3);
            if ((long)read.Count(name) != (committed ? 3 : 2) ||
                read.Select<int, int>(name, 1).Value != (committed ? 101 : 100) ||
                read.Select<int, string>(name, 2).Value != (committed ? "after commit" : "before") ||
                third.Exists != committed || third.Exists && third.Value != 313)
                throw new Exception($"Inconsistent recovery for {name} at marker {marker}, after={after}.");
        }
    }

    private static void VerifyStorage(string root)
    {
        using var server = new RemoteTablesHandler(root);
        var link = new Link(server, 1, true);
        using var config = Config(link);
        var storage = new StorageLayer(Path.Combine("db", "42"), new TrieSettings(), config);
        try
        {
            storage.Table_WriteByOffset(0L, new byte[] { 7 });
            link.Active = true;
            try { storage.Commit(); }
            catch (IOException) when (link.Failed) { }
            if (!link.Failed)
                throw new Exception("No remote commit marker.");
            foreach (var call in new Action[] { storage.Commit, storage.Rollback, storage.TransactionalCommit,
                storage.TransactionalRollback, storage.TransactionalCommitIsFinished, storage.RecreateFiles,
                () => storage.Table_WriteByOffset(0L, new byte[] { 2 }), () => storage.Table_WriteToTheEnd([3]),
                () => storage.Table_Read(true, 0L, 1) })
            {
                try { call(); }
                catch (InvalidOperationException) { continue; }
                catch (DBreezeException ex) when (ex.InnerException is InvalidOperationException) { continue; }
                throw new Exception("Reused storage with an uncertain commit.");
            }
        }
        finally { storage.Table_Dispose(); }
        if (link.WritesAfterLoss != 0)
            throw new Exception("Uncertain storage wrote to the server.");
    }
}
