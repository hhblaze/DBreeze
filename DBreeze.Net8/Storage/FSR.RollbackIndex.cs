using System.Collections.Generic;

namespace DBreeze.Storage
{
    internal partial class FSR
    {
        private readonly record struct RollbackRecord(long Offset, long JournalOffset, int Length)
        {
            internal long End => checked(Offset + Length);
        }

        // First images never overlap. Keep the small case flat, then split full
        // pages so a random insertion moves at most one page of records.
        private sealed class RollbackIndex
        {
            private const int PageSize = 256;
            private readonly List<RollbackRecord> _first = new();
            private List<List<RollbackRecord>> _pages;

            internal int Count { get; private set; }

            internal void Clear()
            {
                _first.Clear();
                _pages = null;
                Count = 0;
            }

            // Locate the first range ending after offset, including a range
            // starting before it. Both starts and ends are in ascending order.
            internal void Seek(long offset, out int page, out int slot)
            {
                page = 0;
                var records = _first;
                if (_pages != null)
                {
                    int last = _pages.Count - 1;
                    while (page < last)
                    {
                        int mid = (page + last) >> 1;
                        if (_pages[mid][^1].End <= offset) page = mid + 1;
                        else last = mid;
                    }
                    records = _pages[page];
                }
                slot = 0;
                int high = records.Count;
                while (slot < high)
                {
                    int mid = (slot + high) >> 1;
                    if (records[mid].End <= offset) slot = mid + 1;
                    else high = mid;
                }
            }

            internal bool Get(int page, int slot, out RollbackRecord record)
            {
                var records = _pages == null ? _first : _pages[page];
                if (slot < records.Count)
                {
                    record = records[slot];
                    return true;
                }
                record = default;
                return false;
            }

            internal bool Next(ref int page, ref int slot, out RollbackRecord record)
            {
                if (!Get(page, slot, out record))
                {
                    if (_pages == null || page + 1 >= _pages.Count) return false;
                    record = _pages[++page][0];
                    slot = 0;
                }
                ++slot;
                return true;
            }

            // The caller has already checked that this gap is uncovered.
            internal void Insert(int page, int slot, RollbackRecord record)
            {
                var records = _pages == null ? _first : _pages[page];
                if (records.Count == PageSize)
                {
                    _pages ??= new List<List<RollbackRecord>> { _first };
                    var right = new List<RollbackRecord>(PageSize);
                    // Appends need no copy. Split the page for interior writes.
                    int split = slot == PageSize ? PageSize : PageSize / 2;
                    for (int i = split; i < PageSize; ++i)
                        right.Add(records[i]);
                    records.RemoveRange(split, PageSize - split);
                    _pages.Insert(page + 1, right);
                    if (slot >= split)
                    {
                        slot -= split;
                        records = right;
                    }
                }
                records.Insert(slot, record);
                ++Count;
            }
        }
    }
}

