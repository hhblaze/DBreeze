using DBreeze;
using System.Buffers.Binary;

internal static class RestoreSourceTests
{
    internal static void Run(string root)
    {
        RejectBeforeCreatingDestination(root);
        foreach (bool own in new[] { false, true })
        {
            foreach (string kind in new[] { "one", "short", "cut", "lost", "signature", "version", "count", "pointer",
                "node", "cycle", "protocol", "key", "value", "marker", "missing", "incomplete", "badUndo", "overlap", "undo" })
                TryReplace(root, own, kind);
            ForRealTable(root, own);
        }
    }

    private static void RejectBeforeCreatingDestination(string root)
    {
        string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
        using var db = new DBreezeEngine(home);
        string file = Path.Combine(home, "incoming");
        File.WriteAllBytes(file, new byte[63]);
        using var tx = db.GetTransaction();
        try { tx.RestoreTableFromTheOtherFile("orders", file); }
        catch (InvalidDataException)
        {
            if (!db.Scheme.IfUserTableExists("orders") && File.ReadAllBytes(file).Length == 63)
                return;
        }
        throw new Exception("Invalid donor registered a destination.");
    }

    private static void TryReplace(string root, bool own, string kind)
    {
        string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
        string source;
        using (var db = new DBreezeEngine(home))
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("orders", "stage");
            tx.Insert("orders", (byte)9, new byte[] { 90 });
            tx.Insert("stage", (byte)1, new byte[] { 30, 31, 32, 33, 34 });
            tx.Commit();
            source = db.Scheme.GetTablePathFromTableName("stage");
        }

        string path = own ? source : Path.Combine(home, "incoming");
        byte[] image = File.ReadAllBytes(source);
        int node = BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(3));
        int record = BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(node + 10));
        byte[] undo = new byte[74];
        undo[0] = 1;
        undo[9] = 64;
        image.AsSpan(0, 64).CopyTo(undo.AsSpan(10));
        byte[] marker = new byte[8];
        marker[0] = 128;
        switch (kind)
        {
            case "one": Array.Resize(ref image, 1); break;
            case "short": Array.Resize(ref image, 15); break;
            case "cut": Array.Resize(ref image, 63); break;
            case "lost": Array.Resize(ref image, image.Length - 1); break;
            case "signature": image[16] ^= 1; break;
            case "version": image[1] = 7; break;
            case "count": image[14] = 2; break;
            case "pointer": image[6] = 1; break;
            case "node": image[node + 1] = 11; break;
            case "cycle":
                image[node + 8] = 0;
                image.AsSpan(2, 5).CopyTo(image.AsSpan(node + 9));
                break;
            case "protocol": image[record] = 3; break;
            case "key": image[record + 7] = 2; break;
            case "value": image[record + 6] = (byte)(image.Length - record - 7); break;
            case "marker": Array.Resize(ref marker, 7); break;
            case "missing": marker[7] = 74; break;
            case "incomplete": marker[7] = 73; break;
            case "badUndo": marker[7] = 74; undo[24] = 2; break;
            case "overlap":
                // Existing root was saved first. Its original count must win over
                // the later before-image when replaying the log in reverse.
                Array.Resize(ref undo, 85);
                undo[74] = 1;
                undo[79] = 14;
                undo[83] = 1;
                undo[84] = 2;
                marker[7] = 85;
                Array.Clear(image, 0, 64);
                break;
            case "undo": marker[7] = 74; Array.Clear(image, 0, 64); break;
        }
        File.WriteAllBytes(path, image);
        if (kind == "missing") File.Delete(path + ".rol");
        else File.WriteAllBytes(path + ".rol", undo);
        File.WriteAllBytes(path + ".rhp", marker);
        bool success = kind is "undo" or "overlap";
        string label = kind + (own ? " internal" : " external");
        using (var db = new DBreezeEngine(home))
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("orders", "stage", "log");
            tx.Insert("log", 1, 21);
            try
            {
                tx.RestoreTableFromTheOtherFile("orders", own ? "stage" : path, own);
                if (!success) throw new Exception("Invalid source accepted: " + label);
            }
            catch (InvalidDataException) when (!success)
            {
                if (!File.ReadAllBytes(path).SequenceEqual(image) ||
                    !File.ReadAllBytes(path + ".rhp").SequenceEqual(marker) ||
                    (kind == "missing" ? File.Exists(path + ".rol") : !File.ReadAllBytes(path + ".rol").SequenceEqual(undo)))
                    throw new Exception("Rejected source changed: " + label);
                if (tx.Select<byte, byte[]>("orders", 9).Value[0] != 90)
                    throw new Exception("Destination changed: " + label);
            }
            tx.Commit();
        }
        using var again = new DBreezeEngine(home);
        using var read = again.GetTransaction();
        byte k = success ? (byte)1 : (byte)9;
        if (read.Select<byte, byte[]>("orders", k).Value[0] != (k == 1 ? 30 : 90) ||
            read.Count("orders") != 1 || read.Select<int, int>("log", 1).Value != 21)
            throw new Exception("Unexpected data on reopen: " + label);
    }

    private static void ForRealTable(string root, bool own)
    {
        string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
        string source;
        using (var db = new DBreezeEngine(own ? home : home + "-stage"))
        {
            using var tx = db.GetTransaction();
            tx.Insert<byte[], byte[]>("stage", Array.Empty<byte>(), null);
            tx.Insert("stage", new byte[] { 0 }, Array.Empty<byte>());
            for (int i = 0; i < 2048; i++) tx.Insert("stage", i, new byte[64]);
            tx.Commit();
            tx.Insert("stage", 4, new byte[] { 1, 2, 3 });
            tx.RemoveKey("stage", 300);
            tx.InsertTable("stage", -1, 0).Insert(2, 5);
            tx.Commit();
            source = db.Scheme.GetTablePathFromTableName("stage");
        }
        using var engine = new DBreezeEngine(home);
        using var restore = engine.GetTransaction();
        restore.SynchronizeTables("stage", "orders");
        if (own) _ = restore.Count("stage");
        restore.RestoreTableFromTheOtherFile("orders", own ? "stage" : source, own);
        if (restore.Count("orders") != 2050 || restore.Select<int, byte[]>("orders", 4).Value.Length != 3 ||
            restore.SelectTable("orders", -1, 0).Select<int, int>(2).Value != 5)
            throw new Exception("Valid table was not restored.");
    }
}
