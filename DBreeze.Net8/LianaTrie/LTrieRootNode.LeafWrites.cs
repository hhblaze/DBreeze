using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace DBreeze.LianaTrie
{
    public partial class LTrieRootNode
    {
        // After sustained pressure, retain the occupancy of evicted nodes.
        // Only a missing final byte can bypass loading a node. All other
        // operations install the queued pointers before inspecting its kids.
        private sealed class LeafWrites
        {
            // 33,864 bytes of arrays per parent plus the page, index and pool.
            // Cap compact pages at 10.625 MiB even when key prefixes scatter.
            internal const int PageBytes = 34 * 1024;
            private const int MaxPages = 320;
            private readonly Dictionary<LTrieGenerationNode, Page> _pages = new();
            private readonly Stack<Page> _free = new();

            private int _allocated;
            private bool _miss;
            internal bool NeedsPage => _miss && _free.Count == 0 && _allocated < MaxPages;

            internal void Grow()
            {
                _free.Push(new Page());
                _allocated++;
                _miss = false;
            }

            internal void Remember(LTrieGenerationNode parent, LTrieGenerationNode node)
            {
                if (!_pages.TryGetValue(parent, out var page))
                {
                    if (!_free.TryPop(out page))
                    {
                        _miss = true;
                        return;
                    }
                    _pages.Add(parent, page);
                }
                page.Remember(node);
            }

            internal bool TryAppend(LTrieGenerationNode parent, byte label, ref byte[] key,
                ref byte[] value, out byte[] link)
            {
                link = null;
                if (!_pages.TryGetValue(parent, out var page) || !page.Missing(label, key[^1]))
                    return false;

                if (page.Full) page.Flush(parent);
                link = parent.AppendValue(ref key, ref value);
                page.Add(label, key[^1], link);
                return true;
            }

            internal void Attach(LTrieGenerationNode parent, LTrieGenerationNode node)
            {
                if (_pages.TryGetValue(parent, out var page))
                    page.Attach(node);
            }

            internal void BeforeSave(LTrieGenerationNode parent)
            {
                if (!_pages.TryGetValue(parent, out var page)) return;
                page.Flush(parent);
                _pages.Remove(parent);
                page.Clear();
                _free.Push(page);
            }

            internal void Flush()
            {
                foreach (var pair in _pages)
                    pair.Value.Flush(pair.Key);
            }

            private sealed class Page
            {
                // 0 = unknown, -1 = known with no additions, positive = one-based list head.
                private readonly int[] _heads = new int[256];
                private readonly byte[] _occupied = new byte[256 * 32];
                // 16-bit previous head, 8-bit child label, 40-bit address.
                private readonly ulong[] _links = new ulong[3072];
                private int _count;
                internal bool Full => _count == _links.Length;

                internal void Clear() => Array.Clear(_heads);

                internal void Remember(LTrieGenerationNode node)
                {
                    int start = node.Value * 32;
                    _heads[node.Value] = -1;
                    Array.Clear(_occupied, start, 32);
                    for (int i = 0; i < 256; i++)
                        if (node.KidsInNode.ContainsKid(i))
                            _occupied[start + (i >> 3)] |= (byte)(1 << (i & 7));
                }

                internal bool Missing(byte label, byte slot) =>
                    _heads[label] != 0 && (_occupied[label * 32 + (slot >> 3)] & (1 << (slot & 7))) == 0;

                internal void Add(byte label, byte slot, byte[] pointer)
                {
                    _occupied[label * 32 + (slot >> 3)] |= (byte)(1 << (slot & 7));
                    ulong previous = (uint)Math.Max(0, _heads[label]);
                    _links[_count++] = (previous << 48) | ((ulong)slot << 40) |
                        ((ulong)pointer[0] << 32) | BinaryPrimitives.ReadUInt32BigEndian(pointer.AsSpan(1));
                    _heads[label] = _count;
                }

                internal void Attach(LTrieGenerationNode node)
                {
                    int head = _heads[node.Value];
                    if (head > 0) Apply(node, head);
                    _heads[node.Value] = 0;
                }

                private void Apply(LTrieGenerationNode node, int head)
                {
                    var pointer = new byte[5];
                    while (head > 0)
                    {
                        ulong item = _links[head - 1];
                        pointer[0] = (byte)(item >> 32);
                        BinaryPrimitives.WriteUInt32BigEndian(pointer.AsSpan(1), (uint)item);
                        node.KidsInNode.AddKid((byte)(item >> 40), pointer);
                        head = (int)(item >> 48);
                    }
                    node.ToWrite = true;
                }

                internal void Flush(LTrieGenerationNode parent)
                {
                    if (_count == 0) return;
                    for (int i = 0; i < _heads.Length; ++i)
                    {
                        if (_heads[i] <= 0) continue;
                        var node = parent.LoadChild((byte)i);
                        Apply(node, _heads[i]);
                        DetachedBranches.Save(parent, node);
                        _heads[i] = -1;
                    }
                    _count = 0;
                }
            }
        }
    }
}
