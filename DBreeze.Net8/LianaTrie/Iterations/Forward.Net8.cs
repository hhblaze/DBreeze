using System;
using System.Collections.Generic;

namespace DBreeze.LianaTrie.Iterations
{
    public partial class Forward
    {
        // A full scan only needs the ordered links. Keep the compact node for
        // the life of this frame instead of expanding a mutable 256-way index.
        partial void OpenCompactNode(byte[] pointer, bool useCache, ref IEnumerator<LTrieKid> iterator)
        {
            ushort width = _root.Tree.Storage.TrieSettings.POINTER_LENGTH;
            int stride = width + 2;
            int maximum = 2 + width + 256 * stride;
            var cache = _root.Tree.Cache;
            byte[] data = cache.GenerationNodeRead(useCache, pointer, maximum);

            // There is nothing to resume at a prefix with no value or siblings.
            // Never mutate the caller's pointer or any bytes held by the cache.
            byte[] next = null;
            while (data != null && data.Length == width + stride &&
                   data[width + 1] == 0 && EmptyLink(data, 0, width) &&
                   !EmptyLink(data, width + 2, width))
            {
                next ??= new byte[width];
                data.AsSpan(width + 2, width).CopyTo(next);
                data = cache.GenerationNodeRead(useCache, next, maximum);
            }

            if (data == null || data.Length == 0)
            {
                iterator = ((IEnumerable<LTrieKid>)Array.Empty<LTrieKid>()).GetEnumerator();
                return;
            }

            // Validate the order before yielding anything. The original decoder
            // also handles unsorted links and resolves repeated child numbers.
            if (data.Length < width || (data.Length - width) % stride != 0 ||
                !IsOrdered(data, width, stride))
            {
                var kids = new LTrieKidsInNode(width);
                kids.ParseKids(ref data);
                iterator = kids.GetKidsForward().GetEnumerator();
                return;
            }
            iterator = ReadOrderedLinks(data, width, stride);
        }

        private static bool IsOrdered(byte[] data, int width, int stride)
        {
            int previous = -1;
            for (int i = width; i < data.Length; i += stride)
            {
                if (data[i] <= previous)
                {
                    if (EmptyLink(data, i + 2, width))
                        continue;
                    return false;
                }
                previous = data[i];
            }
            return true;
        }

        private static bool EmptyLink(byte[] data, int offset, int width)
        {
            for (int i = offset + width - 1; i >= offset; --i)
                if (data[i] != 0)
                    return false;
            return true;
        }

        private static IEnumerator<LTrieKid> ReadOrderedLinks(byte[] data, int width, int stride)
        {
            // Only IterateForwardCore sees this cursor. A row can outlive
            // the cursor, so its pointer always gets a separate array.
            var kid = new LTrieKid { Exists = true };
            if (!EmptyLink(data, 0, width))
            {
                kid.ValueKid = true;
                kid.Val = 256;
                kid.Ptr = data.AsSpan(0, width).ToArray();
                yield return kid;
                kid.ValueKid = false;
            }
            for (int i = width; i < data.Length; i += stride)
            {
                if (EmptyLink(data, i + 2, width))
                    continue;

                kid.Val = data[i];
                kid.LinkToNode = data[i + 1] != 1;
                kid.Ptr = data.AsSpan(i + 2, width).ToArray();
                yield return kid;
            }
        }
    }
}
