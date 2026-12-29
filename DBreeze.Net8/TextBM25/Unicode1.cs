using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DBreeze.TextBM25;

public static partial class BM25
{
    /// <summary>
    /// Split raw text with Unicode1, preserving order and repeated terms.
    /// Use PretokenizedV1 for application-defined segmentation.
    /// </summary>
    public static string[] Tokenize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<string> result = new();
        UnicodeNormalizer normalizer = null;
        int start = 0, end = 0, flags = 0;
        for (int pos = 0; pos < text.Length;)
        {
            int cp = Scalar(text, pos);
            int next = pos + Width(cp);
            int attr = Properties(cp);
            int kind = attr & 3;
            bool attached = start < end && end == pos;
            if (kind == Word || (kind == Mark && attached))
            {
                if (start == end) start = pos;
                end = next;
                flags |= attr;
            }
            else if (kind == Join && attached)
            {
                // Commit a connector only when followed by a letter or digit.
                flags |= attr;
            }
            else if (start < end)
            {
                result.Add(Term(text, start, end, flags, ref normalizer));
                start = end;
                flags = 0;
            }
            pos = next;
        }
        if (start < end) result.Add(Term(text, start, end, flags, ref normalizer));
        return result.ToArray();
    }

    private const int Word = 1, Mark = 2, Join = 3, Normalize = 4, Fold = 8, CompositionTail = 16;

    private static int Scalar(string text, int pos) =>
        char.IsSurrogate(text[pos]) ? Rune.GetRuneAt(text, pos).Value : text[pos];

    private static int Width(int cp) => cp < 0x10000 ? 1 : 2;

    private static int Properties(int cp) => cp switch
    {
        >= 'A' and <= 'Z' => Word | Fold,
        >= 'a' and <= 'z' or >= '0' and <= '9' => Word,
        '.' or '-' or '_' => Join,
        < 128 => 0,
        _ => UnicodeData.Flags(cp)
    };

    private static string Term(string text, int start, int end, int flags, ref UnicodeNormalizer normalizer)
    {
        if ((flags & Normalize) != 0)
            return (normalizer ??= new()).Convert(text, start, end);
        if ((flags & Fold) == 0)
            return text.Substring(start, end - start);

        // Only one-to-one mappings of equal UTF-16 width take this path.
        return string.Create(end - start, (text, start), static (output, state) =>
        {
            for (int i = 0; i < output.Length;)
            {
                int cp = Scalar(state.text, state.start + i);
                if (cp < 128)
                {
                    output[i++] = (char)(cp is >= 'A' and <= 'Z' ? cp + 32 : cp);
                    continue;
                }
                int offset = UnicodeData.Folding(cp);
                int mapped = offset == 0 ? cp : UnicodeData.Int(offset + 4);
                i += new Rune(mapped).EncodeToUtf16(output[i..]);
            }
        });
    }

    // The same versioned 256-scalar pages are compiled into DBreezeRust.
    // UnicodeData is initialized only on the first non-ASCII input.
    private static class UnicodeData
    {
        private const int Pages = 16 + 0x1100 * 2;
        private static readonly byte[] Data = Load();
        private static readonly int Attributes = Int(4);
        private static readonly int Mappings = Int(8);
        private static readonly int Composition = Int(12);
        private static readonly int PairCount = Int(Data.Length - 4);

        private static byte[] Load()
        {
            using var stream = typeof(BM25).Assembly.GetManifestResourceStream("DBreeze.TextBM25.Unicode1")
                ?? throw new InvalidDataException("Missing Unicode1 table.");
            byte[] data = new byte[checked((int)stream.Length)];
            stream.ReadExactly(data);
            if (!data.AsSpan().StartsWith("DBU1"u8)) throw new InvalidDataException("Invalid Unicode1 table.");
            return data;
        }

        internal static int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(Data.AsSpan(p));
        private static int Short(int p) => BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(p));

        private static int Record(int cp)
        {
            int page = Short(16 + (cp >> 8) * 2);
            return Attributes + Short(Pages + (page * 256 + (cp & 255)) * 2) * 6;
        }

        internal static int Flags(int cp) => Data[Record(cp)];
        internal static int Class(int cp) => Data[Record(cp) + 1];

        private static int Mapping(int p)
        {
            int index = Short(p);
            return index == 0 ? 0 : Mappings + 4 * index;
        }

        internal static int Folding(int cp) => Mapping(Record(cp) + 2);
        internal static int Decomposition(int cp) => Mapping(Record(cp) + 4);

        internal static int Pair(int first, int next)
        {
            long key = ((long)first << 21) | (uint)next;
            int lo = 0, hi = PairCount - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                int pos = Composition + mid * 12;
                long pair = BinaryPrimitives.ReadInt64LittleEndian(Data.AsSpan(pos));
                if (pair == key) return Int(pos + 8);
                if (pair < key) lo = mid + 1;
                else hi = mid - 1;
            }
            return -1;
        }
    }

    // NFC, full default case folding, NFC. Do not rely on the host's
    // Unicode tables or globalization settings. Reuse scratch space per call.
    private sealed class UnicodeNormalizer
    {
        private readonly List<int> _input = new();
        private readonly List<int> _folded = new();
        private int[] _sorted = [];

        internal string Convert(string text, int start, int end)
        {
            _input.Clear();
            _folded.Clear();
            for (int pos = start; pos < end;)
            {
                int cp = Scalar(text, pos);
                Decompose(_input, cp);
                pos += Width(cp);
            }

            var normalized = Compose(_input);
            int flags = 0;
            foreach (int cp in normalized) flags |= UnicodeData.Flags(cp);
            if ((flags & Fold) == 0) return ToText(_input, normalized.Length);
            foreach (int cp in normalized)
            {
                int offset = UnicodeData.Folding(cp);
                if (offset == 0) Decompose(_folded, cp);
                else
                {
                    int count = UnicodeData.Int(offset);
                    for (int j = 1; j <= count; j++)
                        Decompose(_folded, UnicodeData.Int(offset + 4 * j));
                }
            }

            return ToText(_folded, Compose(_folded).Length);
        }

        private static string ToText(List<int> values, int count)
        {
            int length = 0;
            foreach (int cp in CollectionsMarshal.AsSpan(values)[..count])
                length = checked(length + Width(cp));
            return string.Create(length, (values, count), static (output, state) =>
            {
                int pos = 0;
                foreach (int cp in CollectionsMarshal.AsSpan(state.values)[..state.count])
                    pos += new Rune(cp).EncodeToUtf16(output[pos..]);
            });
        }

        // Hangul syllables are represented algorithmically in the UCD.
        private const int SBase = 0xAC00, LBase = 0x1100, VBase = 0x1161, TBase = 0x11A7;
        private const int LCount = 19, VCount = 21, TCount = 28, NCount = VCount * TCount;
        private const int SCount = LCount * NCount;

        private static void Decompose(List<int> output, int cp)
        {
            int s = cp - SBase;
            if ((uint)s < SCount)
            {
                output.Add(LBase + s / NCount);
                output.Add(VBase + (s % NCount) / TCount);
                if (s % TCount != 0) output.Add(TBase + s % TCount);
                return;
            }
            int offset = UnicodeData.Decomposition(cp);
            if (offset == 0) output.Add(cp);
            else
            {
                int count = UnicodeData.Int(offset);
                for (int j = 1; j <= count; j++)
                    output.Add(UnicodeData.Int(offset + 4 * j));
            }
        }

        private static int Combine(int first, int next)
        {
            if ((uint)(first - LBase) < LCount && (uint)(next - VBase) < VCount)
                return SBase + ((first - LBase) * VCount + next - VBase) * TCount;
            int s = first - SBase;
            if ((uint)s < SCount && s % TCount == 0 && next > TBase && next < TBase + TCount)
                return first + next - TBase;
            return UnicodeData.Pair(first, next);
        }

        private Span<int> Compose(List<int> values)
        {
            var data = CollectionsMarshal.AsSpan(values);
            int run = 0, previous = 0;
            bool unordered = false;
            for (int i = 0; i < data.Length; i++)
            {
                int cc = UnicodeData.Class(data[i]);
                if (cc == 0)
                {
                    if (unordered) Order(data[run..i]);
                    run = i + 1;
                    unordered = false;
                }
                else if (cc < previous) unordered = true;
                previous = cc;
            }
            if (unordered) Order(data[run..]);

            int starter = -1, written = 0;
            previous = 0;
            foreach (int cp in data)
            {
                int cc = UnicodeData.Class(cp);
                if (starter >= 0 && (previous == 0 || previous < cc) &&
                    (UnicodeData.Flags(cp) & CompositionTail) != 0)
                {
                    int combined = Combine(data[starter], cp);
                    if (combined >= 0)
                    {
                        data[starter] = combined;
                        continue;
                    }
                }
                if (cc == 0) starter = written;
                previous = cc;
                data[written++] = cp;
            }
            return data[..written];
        }

        // Stable canonical ordering, including adversarial long mark runs.
        private void Order(Span<int> marks)
        {
            if (_sorted.Length < marks.Length)
                _sorted = new int[Math.Max(marks.Length, _sorted.Length * 2)];
            Span<int> positions = stackalloc int[256];
            positions.Clear();
            foreach (int cp in marks) positions[UnicodeData.Class(cp)]++;
            int offset = 0;
            for (int i = 0; i < positions.Length; i++)
            {
                int count = positions[i];
                positions[i] = offset;
                offset += count;
            }
            foreach (int cp in marks) _sorted[positions[UnicodeData.Class(cp)]++] = cp;
            _sorted.AsSpan(0, marks.Length).CopyTo(marks);
        }
    }
}
