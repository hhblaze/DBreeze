using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DBreeze.Storage
{
    internal partial class FSR
    {
        // A single replacement owns these paths. Never cache the check across calls.
        internal sealed class RestoreFiles
        {
            internal bool Published;
            internal bool Copied;
            internal bool ReopenFailed;
            internal Exception CleanupFailure;
            internal bool InternalSource;
            internal Exception BackupFailure;

            internal void CheckCleanup()
            {
                if (BackupFailure != null)
                    throw new IOException("Table was replaced. Verify the destination and start a fresh backup from a full copy. Do not retry the replacement.",
                        CleanupFailure == null ? BackupFailure : new AggregateException(BackupFailure, CleanupFailure));
                if (CleanupFailure != null)
                    throw new IOException("Table was replaced. Inspect remaining files before reuse. Do not retry the replacement.", CleanupFailure);
            }

            private readonly string[] _source;
            private readonly string[] _destination;
            internal ReadOnlySpan<string> Source => _source;
            internal ReadOnlySpan<string> Destination => _destination;

            internal RestoreFiles(string newTableFullPath, string destination)
            {
                if (String.IsNullOrEmpty(newTableFullPath))
                    throw new ArgumentNullException(nameof(newTableFullPath));
                _source = Names(Path.GetFullPath(newTableFullPath));
                _destination = Names(Path.GetFullPath(destination));
                Check(_source, _destination);
            }

            private static string[] Names(string path) => new[] { path, path + ".rol", path + ".rhp" };

            // All three names participate, including currently absent companions.
            private static void Check(string[] source, string[] destination)
            {
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                foreach (string from in source)
                    foreach (string to in destination)
                        if (String.Equals(from, to, comparison))
                            throw RestorePathConflict();

                if (!OperatingSystem.IsWindows()) return;

                // Hard links and junctions can make different names refer to the same file.
                // Query metadata only. Either participant may already be open exclusively.
                Span<FileId> ids = stackalloc FileId[3];
                int count = 0;
                foreach (string file in destination)
                    if (TryFileId(file, out ids[count])) count++;
                if (count > 0)
                    foreach (string file in source)
                        CheckFile(file, ids[..count]);
            }
        }

        private static ArgumentException RestorePathConflict() =>
            new ArgumentException("Source and destination table files must be distinct.", "newTableFullPath");

        private static void CheckFile(string path, ReadOnlySpan<FileId> destination)
        {
            if (!TryFileId(path, out var source)) return;
            foreach (ref readonly var id in destination)
                if (id.Volume == source.Volume && id.Low == source.Low && id.High == source.High)
                    throw RestorePathConflict();
        }

        // FILE_ID_INFO consists of a 64-bit volume serial number and a 128-bit file id.
        [StructLayout(LayoutKind.Sequential)]
        private struct FileId
        {
            internal ulong Volume, Low, High;
        }

        // Metadata only. The table or schema may already be open exclusively.
        internal const int WindowsFileIdSize = 24;

        internal static void WriteWindowsFileId(string path, Span<byte> destination)
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("DBreeze file identity requires Windows.");
            if (!TryFileId(path, out var id, requireIndependent: true))
                throw new FileNotFoundException("Missing DBreeze file for identity check.", path);
            WriteId(path, id, destination);
        }

        private static void WriteId(string path, FileId id, Span<byte> destination)
        {
            if ((id.Low | id.High) == 0)
                throw new IOException("The volume returned no usable file identity for " + path);
            BinaryPrimitives.WriteUInt64LittleEndian(destination, id.Volume);
            BinaryPrimitives.WriteUInt64LittleEndian(destination[8..], id.Low);
            BinaryPrimitives.WriteUInt64LittleEndian(destination[16..], id.High);
        }

        internal static bool SameWindowsDirectory(string first, string second)
        {
            if (!TryFileId(first, out var a, directory: true) || !TryFileId(second, out var b, directory: true))
                return false;
            if ((a.Low | a.High) == 0 || (b.Low | b.High) == 0)
                throw new IOException("Cannot identify restore directories.");
            return a.Volume == b.Volume && a.Low == b.Low && a.High == b.High;
        }

        // FILE_STANDARD_INFO. The final BOOLEAN fields and native padding
        // follow NumberOfLinks. The system writes the whole structure.
        [StructLayout(LayoutKind.Sequential)]
        private struct StandardInfo
        {
            internal long AllocationSize, EndOfFile;
            internal uint NumberOfLinks;
            internal byte DeletePending, Directory;
        }

        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true, SetLastError = true)]
        private static extern bool ReadStandardInfo(SafeFileHandle file, int infoClass,
            out StandardInfo info, int size);

        private static bool NeedsPrivateRestoreImage(FileInfo source)
        {
            if ((source.Attributes & FileAttributes.ReparsePoint) != 0)
                return true;
            if (!OperatingSystem.IsWindows())
                return false;

            const int FileStandardInfo = 1;
            string path = source.FullName;
            using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, FileMode.Open, 0u, IntPtr.Zero);
            if (handle.IsInvalid || !ReadStandardInfo(handle, FileStandardInfo, out var info, Marshal.SizeOf<StandardInfo>()))
                throw IdentityError(path, Marshal.GetLastPInvokeError());
            return info.NumberOfLinks != 1;
        }

        // FILE_STANDARD_INFO provides both facts on the same handle. Checking the
        // link count must not add a separate open or a second length query.
        private static long IndependentWindowsLength(SafeFileHandle handle, string path)
        {
            const int FileStandardInfo = 1;
            if (!ReadStandardInfo(handle, FileStandardInfo, out var info, Marshal.SizeOf<StandardInfo>()))
                throw IdentityError(path, Marshal.GetLastPInvokeError());
            if (info.NumberOfLinks != 1)
                throw new InvalidDataException("A registered DBreeze file must have exactly one hard link: " + path);
            return info.EndOfFile;
        }

        private static bool TryFileId(string path, out FileId id, bool directory = false,
            bool requireIndependent = false)
        {
            // The path can be checked even if DBreeze holds the file exclusively.
            using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, FileMode.Open, directory ? 0x02000000u : 0u, IntPtr.Zero); // FILE_FLAG_BACKUP_SEMANTICS
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error is 2 or 3) // file or directory does not exist
                {
                    id = default;
                    return false;
                }
                throw IdentityError(path, error);
            }
            if (requireIndependent)
                IndependentWindowsLength(handle, path);
            id = ReadFileId(handle, path);
            return true;
        }

        private static FileId ReadFileId(SafeFileHandle handle, string path)
        {
            const int FileIdInfo = 18;
            if (!GetFileInformationByHandleEx(handle, FileIdInfo, out var id, Marshal.SizeOf<FileId>()))
                throw IdentityError(path, Marshal.GetLastPInvokeError());
            return id;
        }

        internal sealed class PinnedSettings : TrieSettings
        {
            internal readonly byte[] Ids;
            internal PinnedSettings(byte[] ids) => Ids = ids;
        }

        internal static void RequireWindowsIds(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
        {
            if (!actual.SequenceEqual(expected))
                throw new InvalidDataException("The table files changed after OpenPinned.");
        }

        // Check the exclusive handles before applying any rollback. Refresh the
        // session reference only for files deliberately replaced by this engine.
        private void CheckOpenedFiles(PinnedSettings pin, bool replaced)
        {
            Span<byte> actual = stackalloc byte[3 * WindowsFileIdSize];
            actual = actual[..pin.Ids.Length];
            ReadOpenedIds(actual);
            if (replaced) actual.CopyTo(pin.Ids);
            else RequireWindowsIds(pin.Ids, actual);
        }

        // Paths were checked before the schema opened. Recheck the exclusive
        // handles before a system file can apply rollback or recycle its log.
        private void CheckOpenedSystemFiles(ReadOnlySpan<byte> expected)
        {
            Span<byte> actual = stackalloc byte[expected.Length];
            ReadOpenedIds(actual);
            RequireWindowsIds(expected, actual);
        }

        private void ReadOpenedIds(Span<byte> actual)
        {
            WriteId(_fileName, ReadFileId(_fsData.SafeFileHandle, _fileName), actual);
            if (actual.Length > WindowsFileIdSize)
            {
                WriteId(_fileName, ReadFileId(_fsRollback.SafeFileHandle, _fileName), actual[WindowsFileIdSize..]);
                WriteId(_fileName, ReadFileId(_fsRollbackHelper.SafeFileHandle, _fileName), actual[(2 * WindowsFileIdSize)..]);
            }
        }

        private static IOException IdentityError(string path, int error) =>
            new IOException("Cannot identify table file: " + path, new Win32Exception(error));

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
            IntPtr attributes, FileMode mode, uint flags, IntPtr template);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass,
            out FileId info, int size);
    }
}
