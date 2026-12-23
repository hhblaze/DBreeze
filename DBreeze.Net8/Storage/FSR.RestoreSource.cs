using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using DBreeze.Utils;

namespace DBreeze.Storage
{
    internal partial class FSR
    {
        // Maintenance only. Do not initialize the source or apply its rollback until
        // the committed tree has been checked and the caller can keep using its destination.
        private static FileStream OpenValidatedSource(string path, TrieSettings settings)
        {
            FileStream data = OpenRestoreDataFile(path);
            try
            {
                using var rollback = OpenCompanion(path + ".rol");
                using var helper = OpenCompanion(path + ".rhp");
                ValidateSource(data, rollback, helper, settings);
                return data;
            }
            catch
            {
                data.Dispose();
                throw;
            }
        }

        private static FileStream OpenCompanion(string path)
        {
            try { return OpenFile(path, FileMode.Open); }
            catch (FileNotFoundException) { return null; }
        }

        // Keep the entire source set open until the schema change completes.
        // Opening an ordinary tree here would create missing files or apply rollback.
        internal readonly struct RenameSource : IDisposable
        {
            private readonly FileStream data, rollback, helper;

            internal RenameSource(string path, bool replacing)
            {
                data = OpenFile(path, FileMode.Open);
                rollback = helper = null;
                try
                {
                    rollback = OpenFile(path + ".rol", FileMode.Open);
                    helper = OpenFile(path + ".rhp", FileMode.Open);
                    RestoreReader.CheckRenameRoot(data, rollback, helper, replacing);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                try { helper?.Dispose(); }
                finally
                {
                    try { rollback?.Dispose(); }
                    finally { data?.Dispose(); }
                }
            }
        }

        internal void ValidateOpenSource()
        {
            using (AcquireReadLock())
                ValidateSource(_fsData, _fsRollback, _fsRollbackHelper, _trieSettings);
        }

        private static void ValidateSource(FileStream data, FileStream rollback, FileStream helper, TrieSettings settings)
        {
            long length = GetLength(data);
            if (length < settings.ROOT_SIZE)
                throw new InvalidDataException("Restore source has an incomplete root.");

            long end = ReadRestoreMarker(helper);
            var records = end == 0 ? null : ReadRestoreRecords(rollback, length, end, settings.POINTER_LENGTH);
            using var reader = new RestoreReader(data, length, rollback, records);
            reader.CheckTree(settings);
        }

        private static List<StartupRollbackRecord> ReadRestoreRecords(FileStream rollback, long length, long end, int width)
        {
            if (rollback == null || end > GetLength(rollback))
                throw new InvalidDataException("Restore source has no complete rollback log.");
            var records = ReadStartupRollbackRecords(rollback, end, width);
            foreach (var record in records)
                if (record.DataOffset > length - record.Length)
                    throw new InvalidDataException("Restore rollback extends past the source file.");
            return records;
        }

        private sealed class RestoreReader : IDisposable
        {
            private readonly FileStream _data;
            private readonly long _length;
            private readonly FileStream _rollback;
            private readonly List<StartupRollbackRecord> _records;
            private readonly bool _overlaps;
            private readonly byte[] _small;
            private readonly MemoryMappedViewAccessor _view;

            internal RestoreReader(FileStream data, long length, FileStream rollback, List<StartupRollbackRecord> records)
            {
                _data = data;
                _length = length;
                _rollback = rollback;
                _records = records;
                if (records != null)
                {
                    // PreserveRollbackRange stores disjoint before-images. Older logs can
                    // overlap. In that case the order on disk controls which bytes win.
                    records.Sort(static (a, b) => a.DataOffset.CompareTo(b.DataOffset));
                    for (int i = 1; i < records.Count; ++i)
                    {
                        var last = records[i - 1];
                        if (last.DataOffset + last.Length <= records[i].DataOffset) continue;
                        _overlaps = true;
                        records.Sort(static (a, b) => a.RollbackOffset.CompareTo(b.RollbackOffset));
                        break;
                    }
                }
                if (length <= 8192)
                {
                    _small = ArrayPool<byte>.Shared.Rent((int)length);
                    try
                    {
                        var buffer = _small.AsSpan(0, (int)length);
                        ReadExactlyAt(data, buffer, 0);
                        if (_records != null) Overlay(buffer, 0);
                    }
                    catch { ArrayPool<byte>.Shared.Return(_small); throw; }
                }
                else
                {
                    try
                    {
                        using var map = MemoryMappedFile.CreateFromFile(data, null, 0, MemoryMappedFileAccess.Read,
                            HandleInheritability.None, leaveOpen: true);
                        _view = map.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
                    }
                    catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or OutOfMemoryException)
                    {
                        // Positioned reads work on volumes without mapping support.
                    }
                }
            }

            public void Dispose()
            {
                _view?.Dispose();
                if (_small != null) ArrayPool<byte>.Shared.Return(_small);
            }

            private void Read(long position, Span<byte> bytes)
            {
                if (position < 0 || position > _length - bytes.Length)
                    throw new InvalidDataException("Restore source contains an incomplete record.");
                if (_small != null)
                {
                    _small.AsSpan((int)position, bytes.Length).CopyTo(bytes);
                    return;
                }
                if (_view != null)
                    _view.SafeMemoryMappedViewHandle.ReadSpan((ulong)(_view.PointerOffset + position), bytes);
                else
                    ReadExactlyAt(_data, bytes, position);

                if (_records != null) Overlay(bytes, position);
            }

            internal void CopyCommittedTo(FileStream output)
            {
                byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
                try
                {
                    for (long offset = 0; offset < _length;)
                    {
                        int count = (int)Math.Min(buffer.Length, _length - offset);
                        Read(offset, buffer.AsSpan(0, count));
                        output.Write(buffer, 0, count);
                        offset += count;
                        DurabilityTestHooks.Hit("restore.copy.chunk");
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }

            private void Overlay(Span<byte> bytes, long position)
            {
                // For disjoint records, start at the last possible intersection.
                int high = _records.Count;
                if (!_overlaps)
                {
                    int low = 0;
                    while (low < high)
                    {
                        int mid = low + ((high - low) >> 1);
                        if (_records[mid].DataOffset < position + bytes.Length) low = mid + 1;
                        else high = mid;
                    }
                }
                for (int i = high - 1; i >= 0; --i)
                {
                    var r = _records[i];
                    if (!_overlaps && r.DataOffset + r.Length <= position) break;
                    long start = Math.Max(position, r.DataOffset);
                    long end = Math.Min(position + bytes.Length, r.DataOffset + r.Length);
                    if (start < end)
                        ReadExactlyAt(_rollback, bytes.Slice((int)(start - position), (int)(end - start)),
                            r.RollbackOffset + (start - r.DataOffset));
                }
            }

            private static long Pointer(ReadOnlySpan<byte> bytes)
            {
                long address = 0;
                foreach (byte value in bytes)
                    address = (address << 8) | value;
                if (address < 0) throw new InvalidDataException("Restore source pointer is out of range.");
                return address;
            }

            private static (long First, ulong Count) DecodeRoot(ReadOnlySpan<byte> root, int width, bool requireCommitted = false)
            {
                if (root.IndexOfAnyExcept((byte)0) < 0)
                {
                    // A read after a restart can initialize a missing donor. That
                    // root has no published state, unlike a committed empty table.
                    if (requireCommitted)
                        throw new InvalidOperationException("Replacing a table requires a committed source root.");
                    return default;
                }
                if (root[0] > 1 || root[1] != 1 || !root.Slice(10 + width, 18).SequenceEqual("dbreeze.tiesky.com"u8))
                    throw new InvalidDataException("Unrecognized DBreeze restore source header.");

                long first = Pointer(root.Slice(2, width));
                ulong expected = BinaryPrimitives.ReadUInt64BigEndian(root.Slice(2 + width));
                return (first, expected);
            }

            // A rename changes only schema metadata. Inspect the committed root,
            // not every row in the table. Read an active rollback without applying it.
            internal static void CheckRenameRoot(FileStream data, FileStream rollback, FileStream helper, bool replacing)
            {
                long length = GetLength(data);
                if (length < TrieSettings.DefaultRootSize)
                    throw new InvalidDataException("Rename source has an incomplete root.");

                Span<byte> root = stackalloc byte[TrieSettings.DefaultRootSize];
                int width = new TrieSettings().POINTER_LENGTH;
                long end = ReadRestoreMarker(helper);
                if (end == 0)
                    ReadExactlyAt(data, root, 0);
                else
                {
                    var records = ReadRestoreRecords(rollback, length, end, width);
                    using var reader = new RestoreReader(data, length, rollback, records);
                    reader.Read(0, root);
                }

                var (first, count) = DecodeRoot(root, width, replacing);
                if (first == 0 ? count != 0 : first < root.Length || first > length - 2 - width)
                    throw new InvalidDataException("Rename source has an incomplete first node.");
            }

            internal void CheckTree(TrieSettings settings)
            {
                int width = settings.POINTER_LENGTH;
                int rootSize = settings.ROOT_SIZE;
                Span<byte> root = stackalloc byte[rootSize];
                Read(0, root);
                var (first, expected) = DecodeRoot(root, width);
                ulong count = 0;
                if (first != 0)
                {
                    // Iterative traversal keeps long common prefixes off the call stack.
                    var pending = new Stack<(long Address, int Depth, byte Edge)>();
                    var visited = new HashSet<long>();
                    byte[] path = new byte[32];
                    Span<byte> node = stackalloc byte[width + 256 * (width + 2)];
                    pending.Push((first, 0, 0));
                    while (pending.TryPop(out var branch))
                    {
                        long address = branch.Address;
                        int depth = branch.Depth;
                        if (address < rootSize || !visited.Add(address) || depth > ushort.MaxValue)
                            throw new InvalidDataException("Invalid or repeated node in restore source.");
                        if (depth == path.Length) Array.Resize(ref path, depth * 2);
                        if (depth > 0) path[depth - 1] = branch.Edge;
                        Read(address, node[..2]);
                        int size = BinaryPrimitives.ReadUInt16BigEndian(node);
                        if (size < width || size > node.Length || (size - width) % (width + 2) != 0)
                            throw new InvalidDataException("Invalid restore source node size.");
                        Read(address + 2, node[..size]);

                        long own = Pointer(node[..width]);
                        if (own != 0)
                        {
                            CheckRecord(own, path.AsSpan(0, depth), true, rootSize);
                            count++;
                        }
                        int previous = -1;
                        for (int i = width; i < size; i += width + 2)
                        {
                            long child = Pointer(node.Slice(i + 2, width));
                            if (child == 0) continue; // unused reserved slot
                            byte edge = node[i];
                            if (edge <= previous || node[i + 1] > 1)
                                throw new InvalidDataException("Invalid restore source branch.");
                            previous = edge;
                            if (node[i + 1] == 0)
                                pending.Push((child, depth + 1, edge));
                            else
                            {
                                path[depth] = edge;
                                CheckRecord(child, path.AsSpan(0, depth + 1), false, rootSize);
                                count++;
                            }
                        }
                    }
                }
                if (count != expected)
                    throw new InvalidDataException("Restore source row count does not match the root.");
            }

            private void CheckRecord(long address, ReadOnlySpan<byte> prefix, bool exact, int rootSize)
            {
                if (address < rootSize) throw new InvalidDataException("Restore source row points into the root.");
                Span<byte> header = stackalloc byte[11];
                Read(address, header[..7]);
                if (header[0] > 1) throw new InvalidDataException("Unknown restore source record protocol.");
                int key = BinaryPrimitives.ReadUInt16BigEndian(header[1..]);
                uint value = (header[3] & 128) == 0 ? BinaryPrimitives.ReadUInt32BigEndian(header[3..]) : 0;
                int size = header[0] == 1 ? 11 : 7;
                if (size == 11)
                {
                    Read(address + 7, header[7..]);
                    uint reserved = BinaryPrimitives.ReadUInt32BigEndian(header[7..]);
                    if (reserved < value || address > _length - size - key - reserved)
                        throw new InvalidDataException("Invalid restore source value reservation.");
                }
                if (key < prefix.Length || (exact && key != prefix.Length) || address > _length - size - key - value)
                    throw new InvalidDataException("Incomplete or misplaced restore source record.");

                Span<byte> buffer = stackalloc byte[128];
                long position = address + size;
                while (prefix.Length != 0)
                {
                    int take = Math.Min(prefix.Length, buffer.Length);
                    Read(position, buffer[..take]);
                    if (!prefix[..take].SequenceEqual(buffer[..take]))
                        throw new InvalidDataException("Restore source key does not match its branch.");
                    position += take;
                    prefix = prefix[take..];
                }
            }
        }
    }
}
