using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using DBreeze.Utils;

namespace DBreeze.Storage
{
    internal partial class FSR
    {
        // Only the data file changes identity. Both sides of the rename must be
        // readable with the destination's existing, inactive rollback marker.
        internal void RestoreFromDisk(RestoreFiles files)
        {
            using (AcquireWriteLock())
            {
                if (TransactionalCommitIsStarted || eofRollback != 0 || ReadRestoreMarker(_fsRollbackHelper) != 0)
                    throw new InvalidOperationException("Finish destination writes before replacement.");

                string source = files.Source[0], destination = files.Destination[0];
                var file = new FileInfo(source);
                if (!file.Exists || file.Length == 0)
                    throw new FileNotFoundException("Source table is missing or empty.", source);

                long end;
                using (var helper = OpenCompanion(files.Source[2]))
                    end = ReadRestoreMarker(helper);

                InvalidateCommittedMappedView();
                _fsData.Dispose();
                _fsData = null;
                try
                {
                    // A rename preserves all other names of a hard-linked file.
                    // Publish independent bytes before allowing writes to the new table.
                    if (end != 0 || NeedsPrivateRestoreImage(file) || !TryPublishImage(files, source, destination))
                        PublishCopy(files, end);
                    files.Published = true;
                    DurabilityTestHooks.Hit("restore.replaced");
                }
                finally
                {
                    // A rejected rename leaves the original destination in place.
                    // Never recreate a missing file or reverse a successful rename.
                    try
                    {
                        _fsData = OpenRestoreDataFile(destination);
                        if (_trieSettings is PinnedSettings pin)
                            CheckOpenedFiles(pin, files.Published);
                        if (files.Published)
                        {
                            ResetBuffers();
                            eofData = _physicalDataLength = GetLength(_fsData);
                            Volatile.Write(ref _storageFixTimeTicks, DateTime.UtcNow.Ticks);
                        }
                    }
                    catch
                    {
                        IsOperable = false;
                        files.ReopenFailed = true;
                        throw;
                    }
                }

                // At this point the new data is authoritative. Refresh the trie and
                // detach the donor even if removal of an unused file fails.
                try
                {
                    DurabilityTestHooks.Hit("restore.before-cleanup");
                    if (GetLength(_fsRollback) != 0) _fsRollback.SetLength(0);
                    if (files.Copied)
                    {
                        File.Delete(source);
                        DurabilityTestHooks.Hit("restore.source-removed");
                    }
                    File.Delete(files.Source[2]);
                    DurabilityTestHooks.Hit("restore.helper-removed");
                    File.Delete(files.Source[1]);
                    DurabilityTestHooks.Hit("restore.cleaned");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    files.CleanupFailure = ex;
                }
            }
        }

        private static long ReadRestoreMarker(FileStream helper)
        {
            if (helper == null || GetLength(helper) == 0) return 0;
            if (GetLength(helper) != 8)
                throw new InvalidDataException("Restore table has an invalid rollback marker.");
            byte[] marker = new byte[8];
            ReadExactlyAt(helper, marker, 0);
            long end = marker.To_Int64_BigEndian();
            if (end < 0) throw new InvalidDataException("Restore table has an invalid rollback marker.");
            return end;
        }

        // A live rollback log cannot travel separately from its data. Stage the
        // committed image under a fresh name on the destination volume. The same
        // path handles transfers across volumes without copying over a live file.
        private void PublishCopy(RestoreFiles files, long end)
        {
            string target = files.Destination[0];
            string temporary = target + ".restore-" + Guid.NewGuid().ToString("N");
            bool created = false;
            try
            {
                using (var data = OpenRestoreDataFile(files.Source[0]))
                using (var output = OpenFile(temporary, FileMode.CreateNew))
                {
                    created = true;
                    DurabilityTestHooks.Hit("restore.copy.created");
                    if (end == 0)
                        data.CopyTo(output);
                    else
                    {
                        using var log = OpenCompanion(files.Source[1]);
                        long length = GetLength(data);
                        var records = ReadRestoreRecords(log, length, end, DefaultPointerLen);
                        using var reader = new RestoreReader(data, length, log, records);
                        reader.CopyCommittedTo(output);
                    }
                    FlushFile(output);
                    DurabilityTestHooks.Hit("restore.copy.flushed");
                }

                if (!TryPublishImage(files, temporary, target))
                    throw new IOException("Replacement file is not on the destination volume.");
                created = false;
                files.Copied = true;
            }
            finally
            {
                if (created) File.Delete(temporary);
            }
        }

        private bool TryPublishImage(RestoreFiles files, string source, string destination) =>
            _backupIsActive
                ? _configuration.Backup.TryPublishRestore(files, ulFileName, source, destination)
                : TryPublish(source, destination);

        internal static bool TryPublish(string source, string destination)
        {
            DurabilityTestHooks.Hit("restore.before-replace");
            if (OperatingSystem.IsWindows())
            {
                // Do not permit a cross-volume copy into the destination name.
                const uint ReplaceExisting = 1;
                if (MoveFileExW(source, destination, ReplaceExisting)) return true;
                int error = Marshal.GetLastPInvokeError();
                if (error == 17) return false; // ERROR_NOT_SAME_DEVICE
                throw new IOException("Cannot replace the table file: " + destination, new Win32Exception(error));
            }
            try
            {
                File.Replace(source, destination, null);
                return true;
            }
            catch (IOException e) when (e.HResult == 18) { return false; } // EXDEV
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool MoveFileExW(string source, string destination, uint flags);
    }
}
