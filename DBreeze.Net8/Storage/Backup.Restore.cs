using System;
using System.Buffers;
using System.IO;
using DBreeze.Utils;

namespace DBreeze.Storage
{
    public partial class Backup
    {
        // A rename bypasses ordinary data writes. Keep the whole replacement in
        // one archive interval, including the reset of an internal donor.
        internal bool TryPublishRestore(FSR.RestoreFiles files, ulong number, string source, string destination)
        {
            lock (lock_ibp_fs)
            {
                GetFileStream();
                long start = fs.Position;
                bool published = false;
                try
                {
                    // Reserve the length of the first command. Zero is not a valid
                    // frame length. A stopped writer must not expose a shorter image
                    // as a completed archive, even at an exact record boundary.
                    WriteUInt32BigEndian(_recordHeader, 0, 0);
                    WriteUInt64BigEndian(_recordHeader, 4, number);
                    _recordHeader[12] = 3;
                    fs.Write(_recordHeader, 0, 13);
                    DurabilityTestHooks.Hit("restore.archive.begin");

                    WriteRecord(number, 4, 0, null, 0, 0);
                    WriteRecord(number, 5, 0, null, 0, 0);
                    WriteImage(number, source);
                    byte[] inactive = 0L.To_8_bytes_array_BigEndian();
                    WriteRecord(number, 2, 0, inactive, 0, inactive.Length);

                    if (files.InternalSource)
                    {
                        ulong donor = BackupFNP.ParseFilename(Path.GetFileName(files.Source[0]));
                        // 1.138 closes handles on 5 but keeps the files. Clear
                        // the old tree and marker there before retiring its name.
                        WriteRecord(donor, 3, 0, null, 0, 0);
                        WriteRecord(donor, 4, 0, null, 0, 0);
                        WriteRecord(donor, 5, 0, null, 0, 0);
                        byte[] empty = new byte[TrieSettings.DefaultRootSize];
                        WriteRecord(donor, 0, 0, empty, 0, empty.Length);
                        WriteRecord(donor, 2, 0, inactive, 0, inactive.Length);
                        WriteRecord(donor, 5, 0, null, 0, 0);
                    }
                    FSR.NET_Flush(fs);
                    DurabilityTestHooks.Hit("restore.archive.prepared");
                    published = FSR.TryPublish(source, destination);
                    if (!published) return false;
                }
                finally
                {
                    if (!published)
                    {
                        // This also covers a cross-volume retry with a staged file.
                        fs.SetLength(start);
                        fs.Position = start;
                        FSR.NET_Flush(fs);
                        wasWritten = false;
                    }
                }

                try
                {
                    // Complete the standard nine-byte command without moving
                    // the append cursor. All payload bytes are already durable.
                    DurabilityTestHooks.Hit("restore.archive.before-finalize");
                    RandomAccess.Write(fs.SafeFileHandle, new byte[] { 9 }, start + 3);
                    FSR.NET_Flush(fs);
                    wasWritten = false;
                    DurabilityTestHooks.Hit("restore.archive.completed");
                }
                catch (Exception ex)
                {
                    // The new file is authoritative. Reopen it and refresh the
                    // tree even if the backup device failed after the rename.
                    files.BackupFailure = ex;
                }
                return true;
            }
        }

        private void WriteImage(ulong number, string source)
        {
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None,
                1, FileOptions.SequentialScan);
            long length = input.Length;
            if (length == 0) throw new InvalidDataException("Empty replacement image.");
            byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                for (long offset = 0; offset < length;)
                {
                    int count = (int)Math.Min(length - offset, buffer.Length);
                    input.ReadExactly(buffer, 0, count);
                    WriteRecord(number, 0, offset, buffer, 0, count);
                    offset += count;
                    DurabilityTestHooks.Hit("restore.archive.chunk");
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
    }
}
