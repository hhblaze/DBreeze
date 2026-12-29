// Optional offline maintenance for local disk databases. Compile together with
// VerifiedDiskPlacement.cs and DBreeze.Net8/Engine/DiskPlacementRecord.cs.
#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using DBreeze.SchemeInternal;
using DBreeze.LianaTrie;
using DBreeze.Storage;
using DBreeze.Utils;

namespace DBreeze.Deployment;

internal sealed partial class VerifiedDiskPlacement
{
    /// <summary>
    /// Register the independently approved configuration on a closed database.
    /// Check the files of every proposed disk table without opening its tree.
    /// On Windows, all files in the approved set must have one hard link.
    /// No files are moved or copied. Use only after a clean
    /// shutdown and a verified backup, with all other clients stopped.
    /// </summary>
    internal void Register() => UpdateRegistration(null, this);

    /// <summary>Verify an offline move. Existing tables must keep their storage mode.</summary>
    internal void ReplaceRegistration(VerifiedDiskPlacement previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        UpdateRegistration(previous, this);
    }

    /// <summary>Remove this exact approval on a closed database, restoring legacy routing.</summary>
    internal void Unregister() => UpdateRegistration(this, null);

    /// <summary>
    /// Continue the existing physical backup across a placement change. Pass the
    /// closed engine's settings, with an absolute folder and the original interval.
    /// The caller retains ownership of the supplied Backup.
    /// </summary>
    internal void Register(Backup backup) =>
        UpdateRegistration(null, this, backup ?? throw new ArgumentNullException(nameof(backup)));

    internal void ReplaceRegistration(VerifiedDiskPlacement previous, Backup backup)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(backup);
        UpdateRegistration(previous, this, backup);
    }

    internal void Unregister(Backup backup) =>
        UpdateRegistration(this, null, backup ?? throw new ArgumentNullException(nameof(backup)));

    private byte[] Record() => DiskPlacementRecord.Encode(main, rules, main);

    private void UpdateRegistration(VerifiedDiskPlacement? previous, VerifiedDiskPlacement? next,
        Backup? backup = null, CopyCheck? copy = null)
    {
        byte[]? expected = previous?.Record();
        byte[]? replacement = next?.Record();
        string schemaFile = Path.Combine(main, "_DBreezeSchema");
        string journalFile = Path.Combine(main, "_DBreezeTranJrnl");
        // StorageLayer normally creates missing files. Do not initialize a new
        // database or recreate missing companions during offline maintenance.
        RequireClosedTable(schemaFile, copy);
        RequireClosedTable(journalFile, copy);
        if (copy != null)
        {
            copy.CompareTable(Path.Combine(copy.Source.main, "_DBreezeSchema"), schemaFile);
            copy.CompareTable(Path.Combine(copy.Source.main, "_DBreezeTranJrnl"), journalFile);
        }
        if (next != null)
        {
            CheckAuxiliaryTable("_DBreezeResources", copy);
            CheckAuxiliaryTable("_DBreezeTextIndexer", copy);
            CheckAuxiliaryTable("_DBreezeBM25Indexer", copy);
        }

        using var config = new DBreezeConfiguration { DBreezeDataFolderName = main };
        if (backup != null)
        {
            // FSR captures backup activation in its constructor. All schema
            // writes must use the same archive stream as ordinary table creation.
            string folder = Folder(backup.BackupFolderName, null);
            if (!Directory.Exists(folder))
                throw new DirectoryNotFoundException("Missing incremental backup folder: " + folder);
            config.Backup.IncrementalBackupFileIntervalMin = backup.IncrementalBackupFileIntervalMin;
            config.Backup.BackupFolderName = folder;
        }

        WriteRegistration(config, schemaFile, journalFile, expected, replacement, next, previous, copy);
    }

    // A provisioned database may have neither table yet. Once any member
    // exists, validate the entire set before an engine can recreate a file.
    private void CheckAuxiliaryTable(string name, CopyCheck? copy)
    {
        string target = Path.Combine(main, name);
        string source = copy is null or MoveCheck || copy.Source.main == main
            ? target : Path.Combine(copy.Source.main, name);
        if (!HasFiles(target) && (source == target || !HasFiles(source)))
            return;
        RequireClosedTable(target, copy);
        copy?.CompareTable(source, target);
    }

    private static bool HasFiles(string file)
    {
        static bool Present(string path)
        {
            try { _ = File.GetAttributes(path); return true; }
            catch (FileNotFoundException) { return false; }
        }
        return Present(file) || Present(file + ".rol") || Present(file + ".rhp");
    }

    private static void RequireClosedTable(string file, CopyCheck? copy)
    {
        // Copy and move already check destination handles while reading the
        // files. Capture is read-only and allows additional names at source.
        bool checkLinks = copy == null && OperatingSystem.IsWindows();
        long Length(string path)
        {
            if (!checkLinks) return new FileInfo(path).Length;
            try
            {
                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return CopyCheck.IndependentLength(handle, path);
            }
            catch (DirectoryNotFoundException ex)
            {
                // FileInfo.Length also reports a missing parent as a missing file.
                throw new FileNotFoundException("Missing DBreeze table file: " + path, path, ex);
            }
        }

        if (Length(file) < 64)
            throw new InvalidDataException("Incomplete DBreeze table: " + file);
        _ = Length(file + ".rol");
        // Read the single eight-byte pointer without allocating a read-ahead buffer per table.
        string helper = file + ".rhp";
        using var marker = new FileStream(helper, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
        if ((checkLinks ? CopyCheck.IndependentLength(marker.SafeFileHandle, helper) : marker.Length) == 0)
            return;
        // DBreeze uses its sortable signed Int64 encoding for the rollback pointer.
        byte[] pointer = new byte[8];
        marker.ReadExactly(pointer);
        if (pointer.To_Int64_BigEndian() != 0)
            throw new InvalidOperationException("Recover the database using its original placement first: " + file);
    }

    private string TableFolder(string name)
    {
        foreach (var rule in rules)
            if (DbUserTables.PatternsIntersect(rule.Key, name))
                return rule.Value;
        return main;
    }

    private void CheckTableFiles(LTrie schema, VerifiedDiskPlacement? source, CopyCheck? copy)
    {
        // Use the proposed ordered rules. The old volume can already be offline.
        // Match Scheme.ConfiguredRoute, including the first matching memory rule.
        var utf8 = new UTF8Encoding(false, true);
        foreach (var row in schema.IterateForwardStartsWith("@ut"u8.ToArray(), true, false))
        {
            string name = utf8.GetString(row.Key, 3, row.Key.Length - 3);
            string folder = TableFolder(name);
            // The previous rules still identify the storage mode when the source
            // volume is offline. A file move cannot migrate rows to or from memory.
            string? previous = source?.TableFolder(name);
            if (previous != null && (previous.Length == 0) != (folder.Length == 0))
                throw new InvalidDataException("DBreeze placement changes the storage mode of table: " + name);
            if (folder.Length == 0)
                continue;

            // Scheme protocol 1 stores the unsigned file number after a two-byte tag.
            byte[] value = row.GetFullValue(true);
            if (value == null || value.Length < 10 || BinaryPrimitives.ReadUInt16BigEndian(value) != 1)
                throw new InvalidDataException("Invalid DBreeze schema entry for table: " + name);
            ulong number = BinaryPrimitives.ReadUInt64BigEndian(value.AsSpan(2));
            string file = number.ToString();
            string target = Path.Combine(folder, file);
            RequireClosedTable(target, copy);
            if (copy != null)
                copy.CompareTable(previous == folder ? target : Path.Combine(previous!, file), target);
        }
    }

    private static void WriteRegistration(DBreezeConfiguration config, string schemaFile,
        string journalFile, byte[]? expected, byte[]? replacement, VerifiedDiskPlacement? target = null,
        VerifiedDiskPlacement? previous = null, CopyCheck? copy = null)
    {
        LTrie OpenSystemTable(string file)
        {
            var storage = copy is MoveCheck
                ? OpenExistingStorage(file, new TrieSettings(), config, null, false, false, FileMode.Open)
                : new StorageLayer(file, new TrieSettings(), config);
            try { return new LTrie(storage); }
            catch { storage.Table_Dispose(); throw; }
        }

        using var schema = OpenSystemTable(schemaFile);
        using var journal = OpenSystemTable(journalFile);
        if (journal.Count(false) != 0)
            throw new InvalidOperationException("Complete pending DBreeze transactions before changing placement.");

        byte[] key = DiskPlacementRecord.Key;
        var row = schema.GetKey(key, false, false);
        // RegisterCopyOf accepts a pre-registration snapshot. The source schema
        // has already been compared in full (or is the same offline schema).
        if (copy != null && !row.Exists)
            expected = null;
        if (row.Exists != (expected != null) ||
            (expected != null && !expected.AsSpan().SequenceEqual(row.GetFullValue(false))))
            throw new InvalidOperationException("The existing DBreeze placement does not match the previous approval.");

        // The old record must match first. Unregister and provisioning an empty
        // directory have no target files to check.
        target?.CheckTableFiles(schema, previous, copy);
        if (copy is MoveCheck move)
        {
            move.Complete();
            if (move.IsCapture)
                return;
        }
        if (replacement == null)
            schema.Remove(ref key);
        else
            schema.Add(ref key, ref replacement);
        schema.Commit();
    }

    /// <summary>
    /// Provision a new local database in an absent directory. The schema is
    /// registered for its final location before it is visible to an opener.
    /// Use OpenRegistered for subsequent starts, never create on open failure.
    /// </summary>
    internal void CreateRegistered()
    {
        if (Path.Exists(main) || Path.GetDirectoryName(main) is not string parent)
            throw new IOException("A new DBreeze database needs an unused directory: " + main);

        // Stay on the same volume. Concurrent creators prepare independently.
        // The directory rename, not the existence check above, decides the winner.
        byte[] record = Record();
        string stage = Path.Combine(parent, ".dbreeze-" + Guid.NewGuid().ToString("N"));
        string schema = Path.Combine(stage, "_DBreezeSchema");
        string journal = Path.Combine(stage, "_DBreezeTranJrnl");
        Directory.CreateDirectory(stage);
        try
        {
            using (var config = new DBreezeConfiguration { DBreezeDataFolderName = stage })
                WriteRegistration(config, schema, journal, null, record);

            Directory.Move(stage, main);
        }
        catch
        {
            // Never remove the destination or unexpected files. Preserve the
            // original failure if a handle still prevents staging cleanup.
            try
            {
                foreach (string file in new[] { schema, journal })
                {
                    File.Delete(file);
                    File.Delete(file + ".rol");
                    File.Delete(file + ".rhp");
                }
                Directory.Delete(stage);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>
    /// Register a byte-for-byte copy of a known, closed database. Keep both
    /// locations offline and accessible until this call returns. A legacy source
    /// can lack registration. An existing registration must match the source.
    /// A separate database requires separate files. Windows also checks physical
    /// file identities and requires a single hard link for each destination
    /// file, including the rollback files, before registration.
    /// </summary>
    internal void RegisterCopyOf(VerifiedDiskPlacement source) => RegisterCopy(source, null);

    internal void RegisterCopyOf(VerifiedDiskPlacement source, Backup backup) =>
        RegisterCopy(source, backup ?? throw new ArgumentNullException(nameof(backup)));

    private void RegisterCopy(VerifiedDiskPlacement source, Backup? backup)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var copy = new CopyCheck(source, main);
        UpdateRegistration(source, this, backup, copy);
    }

    /// <summary>
    /// Read all files of a known, cleanly closed source before moving it.
    /// Keep the result with the approved source settings, outside the database.
    /// Requires the paired DBreeze.Net8 build. Do not reopen during the move.
    /// </summary>
    internal byte[] CaptureClosedFileSet()
    {
        using var check = new MoveCheck(this, null);
        UpdateRegistration(this, this, copy: check);
        return check.Result!;
    }

    /// <summary>
    /// Confirm a physical move after retiring the original. Reads only the new
    /// locations. On Windows each destination file must have one hard link.
    /// For two independent databases use RegisterCopyOf instead.
    /// </summary>
    internal void RegisterMovedFileSet(VerifiedDiskPlacement source, byte[] snapshot, Backup? backup = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Length != 33 || snapshot[0] != 1)
            throw new InvalidDataException("Invalid closed DBreeze file set.");
        using var check = new MoveCheck(source, (byte[])snapshot.Clone());
        UpdateRegistration(source, this, backup, check);
    }

    // Open only existing system files. Standalone storage in the paired build
    // also defers recycling large system rollback files until an engine open.
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern StorageLayer OpenExistingStorage(string file, TrieSettings settings,
        DBreezeConfiguration config, DBreezeEngine? owner, bool restoreSource, bool userTable, FileMode mode);

    private sealed class MoveCheck : CopyCheck
    {
        private readonly IncrementalHash digest;
        private readonly byte[]? expected;
        internal bool IsCapture => expected == null;
        internal byte[]? Result { get; private set; }

        internal MoveCheck(VerifiedDiskPlacement source, byte[]? expected) : base(source, source.main)
        {
            this.expected = expected;
            byte[] registration = source.Record();
            digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            digest.AppendData("DBreeze closed move v1"u8);
            digest.AppendData(registration);
        }

        internal override void CompareTable(string from, string to)
        {
            AppendFile(to);
            AppendFile(to + ".rol");
            AppendFile(to + ".rhp");
        }

        private void AppendFile(string path)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read, bufferSize: 1, FileOptions.SequentialScan);
            Observe(file.SafeFileHandle, path, destinationFile: !IsCapture);

            // Fixed system names and unsigned table numbers in schema order.
            // Include the role and length even for empty rollback files.
            long remaining = file.Length;
            Span<byte> header = stackalloc byte[64];
            int n = Encoding.ASCII.GetBytes(Path.GetFileName(path.AsSpan()), header[9..]);
            header[0] = (byte)n;
            BinaryPrimitives.WriteInt64BigEndian(header[1..], remaining);
            digest.AppendData(header[..(9 + n)]);
            while (remaining > 0)
            {
                int count = (int)Math.Min(Block, remaining);
                buffer ??= ArrayPool<byte>.Shared.Rent(Block);
                file.ReadExactly(buffer.AsSpan(0, count));
                digest.AppendData(buffer, 0, count);
                remaining -= count;
            }
        }

        internal void Complete()
        {
            byte[] result = new byte[33];
            result[0] = 1;
            digest.GetHashAndReset(result.AsSpan(1));
            if (expected != null && !result.AsSpan().SequenceEqual(expected))
                throw new InvalidDataException("The moved files or original placement differ from the closed DBreeze file set.");
            Result = result;
        }

        public override void Dispose()
        {
            digest.Dispose();
            base.Dispose();
        }
    }

    // Compare closed files directly. The caller supplies the known source.
    // No directory discovery, new on-disk identifiers or automatic copying.
    private class CopyCheck(VerifiedDiskPlacement source, string destination) : IDisposable
    {
        protected const int Block = 64 * 1024;
        protected byte[]? buffer;
        internal readonly VerifiedDiskPlacement Source = source;
        private readonly bool separateDatabase = source.main != destination;
        private readonly HashSet<(ulong Volume, ulong Low, ulong High)>? identities =
            OperatingSystem.IsWindows() ? new() : null;

        internal virtual void CompareTable(string from, string to)
        {
            if (from == to)
            {
                if (separateDatabase)
                    throw new InvalidDataException("A separate DBreeze copy shares a table path: " + to);
                // Moving only selected tables in one database leaves the others
                // in place. A relocated file must not alias one of these either.
                if (identities != null)
                {
                    Observe(from);
                    Observe(from + ".rol");
                    Observe(from + ".rhp");
                }
                return;
            }
            CompareFile(from, to);
            CompareFile(from + ".rol", to + ".rol");
            CompareFile(from + ".rhp", to + ".rhp");
        }

        private void CompareFile(string from, string to)
        {
            static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read,
                FileShare.Read, bufferSize: 1, FileOptions.SequentialScan);
            using var original = Open(from);
            using var target = Open(to);
            if (identities != null)
            {
                Observe(original.SafeFileHandle, from, destinationFile: false);
                Observe(target.SafeFileHandle, to, destinationFile: true);
            }
            long remaining = original.Length;
            if (target.Length != remaining)
                throw new InvalidDataException("DBreeze copy length differs: " + to);

            while (remaining > 0)
            {
                int count = (int)Math.Min(remaining, Block);
                buffer ??= ArrayPool<byte>.Shared.Rent(2 * Block);
                var a = buffer.AsSpan(0, count);
                var b = buffer.AsSpan(Block, count);
                original.ReadExactly(a);
                target.ReadExactly(b);
                if (!a.SequenceEqual(b))
                    throw new InvalidDataException("DBreeze copy differs: " + to);
                remaining -= count;
            }
        }

        private void Observe(string path)
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Observe(handle, path, destinationFile: true);
        }

        // FILE_ID_INFO uses a volume serial number and a 128-bit file ID.
        // Compare across the entire set: two different .rol files may have
        // identical bytes and a link need not point to the matching table.
        protected void Observe(SafeFileHandle handle, string path, bool destinationFile)
        {
            if (identities == null)
                return;
            const int FileIdInfo = 18;
            if (!GetFileInformationByHandleEx(handle, FileIdInfo, out var id, Marshal.SizeOf<FileId>()))
                throw new IOException("Cannot identify DBreeze copy file: " + path,
                    new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
            if ((id.Low | id.High) == 0)
                throw new IOException("No usable file identity for DBreeze copy: " + path);
            if (!identities!.Add((id.Volume, id.Low, id.High)))
                throw new InvalidDataException("DBreeze copy reuses a physical file: " + path);

            // A third database can share the destination without being in the
            // comparison set. Registration itself will write to the schema.
            if (destinationFile)
                IndependentLength(handle, path);
        }

        // FILE_STANDARD_INFO provides both facts in one call on the same file.
        internal static long IndependentLength(SafeFileHandle handle, string path)
        {
            const int FileStandardInfo = 1;
            if (!GetStandardInfo(handle, FileStandardInfo, out var info, Marshal.SizeOf<StandardInfo>()))
                throw new IOException("Cannot check DBreeze destination links: " + path,
                    new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
            if (info.NumberOfLinks != 1)
                throw new InvalidDataException("DBreeze destination requires an independent file: " + path);
            return info.EndOfFile;
        }

        // FILE_STANDARD_INFO, queried on the same handle as FILE_ID_INFO.
        [StructLayout(LayoutKind.Sequential)]
        private struct StandardInfo
        {
            internal long AllocationSize, EndOfFile;
            internal uint NumberOfLinks;
            internal byte DeletePending, Directory;
        }

        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true, SetLastError = true)]
        private static extern bool GetStandardInfo(SafeFileHandle handle,
            int infoClass, out StandardInfo info, int size);

        [StructLayout(LayoutKind.Sequential)]
        private struct FileId
        {
            internal ulong Volume, Low, High;
        }

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,
            int infoClass, out FileId info, int size);

        public virtual void Dispose()
        {
            if (buffer != null)
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}
