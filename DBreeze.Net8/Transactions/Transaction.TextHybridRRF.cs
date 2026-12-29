using System;
using System.Collections.Generic;
using System.Linq;
using DBreeze.TextBM25;
using static DBreeze.TextBM25.BM25;

namespace DBreeze.Transactions;

public partial class Transaction
{
    private sealed class TermCursor(string word, ulong count, double idf, IEnumerator<BMStore.Entry> rows)
    {
        internal readonly string Word = word;
        internal readonly ulong Count = count;
        internal readonly double Idf = idf;
        internal readonly IEnumerator<BMStore.Entry> Rows = rows;
        internal bool Active;
    }

    private static void AddHit(BM25Result result, BM25Hit hit, int limit)
    {
        Require(double.IsFinite(hit.Score));
        result.Items.Add(hit);
        result.Candidates++;
        if (result.Items.Count > 2L * limit) BM25.Trim(result.Items, limit);
    }

    /// <summary>Rank a single consistent version using BM25 or BM25F.</summary>
    public BM25Result TextBM25Search(string tableName, BM25Query query)
    {
        using var h = BMStore.Read(this, tableName);
        return LexicalBM25(tableName, h, query, query.Limit);
    }

    private static double TermContribution(BMStore.Head h, TermCursor cursor, long id, uint[] pairs, byte[] lens, List<object> explain)
    {
        var s = h.Schema;
        List<object> fields = explain == null ? null : new();
        double u = 0;
        for (int i = 0; i < s.Fields.Length; i++)
        {
            uint tf = pairs[i];
            if (tf == 0) continue;
            int pos = ((int)(id % 128) * s.Fields.Length + i) * 4;
            uint length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(lens.AsSpan(pos));
            Require(tf <= length, Corrupt);
            var field = s.Fields[i];
            double average = (double)h.Lengths[i] / h.Count;
            Require(average > 0, Corrupt);
            double normalized = field.Weight * tf / (1 - field.B + field.B * length / average);
            u += normalized;
            fields?.Add(new { field = field.Name, tf, length, average, field.Weight, field.B, normalized });
        }
        Require(u > 0 && double.IsFinite(u));
        double part = s.K1 == 0 ? cursor.Idf : cursor.Idf * ((s.K1 + 1) * u / (s.K1 + u));
        explain?.Add(new { term = cursor.Word, n = h.Count, df = cursor.Count, idf = cursor.Idf, profile = s.Idf, fields, contribution = part });
        return part;
    }

    private BM25Result LexicalBM25(string table, BMStore.Head h, BM25Query q, int limit)
    {
        var s = h.Schema;
        q.Cancellation.ThrowIfCancellationRequested();
        Require(limit >= 0 && q.Text != null && q.Tokens != null && q.Filter != null);
        q.Filter.Validate(s);
        bool raw = s.Analyzer == "Unicode1";
        Require(raw ? q.Tokens.Length == 0 : q.Text.Length == 0);
        string[] tokens = raw ? Tokenize(q.Text) : q.Tokens;
        Require(tokens.All(ValidTerm));
        var result = new BM25Result { Revision = h.Revision, Method = s.Fields.Length == 1 ? "BM25" : "BM25F" };
        if (limit == 0 || h.Count == 0) return result;
        var cursors = new List<TermCursor>();
        try
        {
            foreach (string word in tokens.Distinct(StringComparer.Ordinal))
            {
                q.Cancellation.ThrowIfCancellationRequested();
                ulong df = BMStore.Frequency(this, table, word, h);
                if (df == 0) { if (q.All) return result; continue; }
                Require(df <= h.Count, Corrupt);
                double ratio = (h.Count - df + 0.5) / (df + 0.5);
                double idf = s.Idf == "Positive" ? Math.Log(1 + ratio) : ratio > 1 ? Math.Log(ratio) : 1e-6;
                var rows = BMStore.Records(this, table, BMStore.Term(BMStore.Post, word), h).GetEnumerator();
                var cursor = new TermCursor(word, df, idf, rows);
                cursors.Add(cursor);
                cursor.Active = rows.MoveNext();
            }
            // Merge in ID order with at most one block per query term.
            while (true)
            {
                long bucket = long.MaxValue;
                q.Cancellation.ThrowIfCancellationRequested();
                foreach (var cursor in cursors)
                    if (cursor.Active) bucket = Math.Min(bucket, cursor.Rows.Current.Id);
                if (bucket == long.MaxValue) break;
                UInt128 eligible = BMStore.Allowed(this, table, h, q.Filter, bucket);
                var lens = BMStore.Lengths(this, table, h, bucket);
                var scores = new Dictionary<long, (double Score, int Count)>();
                foreach (var cursor in cursors)
                {
                    if (!cursor.Active || cursor.Rows.Current.Id != bucket) continue;
                    if (eligible == 0) { cursor.Active = cursor.Rows.MoveNext(); continue; }
                    foreach (var (id, pairs) in BMStore.Unpack(cursor.Rows.Current, s.Fields.Length))
                    {
                        if ((eligible & (UInt128.One << (int)(id % 128))) == 0) continue;
                        var hit = scores.GetValueOrDefault(id);
                        hit.Score += TermContribution(h, cursor, id, pairs, lens, null);
                        hit.Count++;
                        scores[id] = hit;
                    }
                    cursor.Active = cursor.Rows.MoveNext();
                }
                foreach (var (id, hit) in scores)
                {
                    if (q.All && hit.Count != cursors.Count) continue;
                    if (q.Filter.Ranges.Count != 0)
                    {
                        var row = BMStore.Latest(this, table, BMStore.Suffix([BMStore.Doc], (ulong)id), h);
                        Require(row != null, Corrupt);
                        if (!q.Filter.Matches(row.Document().Meta)) continue;
                    }
                    AddHit(result, new BM25Hit(id, hit.Score), limit);
                }
            }
        }
        finally { foreach (var cursor in cursors) cursor.Rows.Dispose(); }
        BM25.Trim(result.Items, limit);
        if (q.Explain)
        {
            for (int i = 0; i < result.Items.Count; i++)
            {
                q.Cancellation.ThrowIfCancellationRequested();
                var hit = result.Items[i];
                var row = BMStore.Latest(this, table, BMStore.Suffix([BMStore.Doc], (ulong)hit.Id), h);
                Require(row != null, Corrupt);
                var tf = BMStore.Frequencies(h, row.Document());
                var lens = BMStore.Lengths(this, table, h, hit.Id / BMStore.Width);
                var explanation = new List<object>();
                foreach (var cursor in cursors)
                    if (tf.TryGetValue(cursor.Word, out var pairs)) TermContribution(h, cursor, hit.Id, pairs, lens, explanation);
                result.Items[i] = hit with { Explanation = explanation };
            }
        }
        return result;
    }

    /// <summary>Rank the indexed vectors using cosine similarity, optionally using the prepared graph.</summary>
    public BM25Result TextVectorSearch(string tableName, BM25Query query)
    {
        using var h = BMStore.Read(this, tableName);
        return VectorBM25(tableName, h, query, query.Limit);
    }

    private BM25Result VectorBM25(string table, BMStore.Head h, BM25Query q, int limit)
    {
        Require(limit >= 0 && q.Filter != null);
        q.Cancellation.ThrowIfCancellationRequested();
        q.Filter.Validate(h.Schema);
        var input = Coordinates(h.Schema, q.Vector, q.Space);
        var result = new BM25Result { Revision = h.Revision, Method = "Exact" };
        if (limit == 0 || h.Vectors == 0) return result;
        double norm = Norm(input);
        var unit = Array.ConvertAll(input, x => x / norm);
        void Consider(BMStore.Entry row)
        {
            q.Cancellation.ThrowIfCancellationRequested();
            var d = row.Document();
            if (d.Vector == null || !q.Filter.Matches(d.Meta)) return;
            Require(d.Vector.Length == unit.Length && d.Space == h.Schema.Space, Corrupt);
            double n = Norm(d.Vector), score = 0;
            for (int i = 0; i < unit.Length; i++) score += (d.Vector[i] / n) * unit[i];
            AddHit(result, new BM25Hit(d.Id, Math.Clamp(score, -1, 1)), limit);
        }

        if (q.Hnsw && h.Graph != null && (h.Delta < h.Vectors || !q.ExactFallback))
        {
            Require(q.CandidateBudget > 0);
            int k = Math.Min(limit, q.CandidateBudget);
            var examined = new HashSet<long>();
            while (h.Delta < h.Vectors)
            {

                int found = 0;
                q.Cancellation.ThrowIfCancellationRequested();
                foreach (var (id, _) in VectorsSearchSimilar(h.Graph, (double[])input.Clone(), k))
                {
                    found++;
                    if (!examined.Add(id)) continue;
                    var row = BMStore.Latest(this, table, BMStore.Suffix([BMStore.Doc], (ulong)id), h);
                    if (row != null && row.Revision <= h.Indexed) Consider(row);
                }
                if (result.Items.Count >= limit || k >= q.CandidateBudget || found < k) break;
                k = (int)Math.Min(2L * k, q.CandidateBudget);
            }
            result.Approximate = true;
            result.Method = "Hnsw";
        }
        else Require(!q.Hnsw || q.ExactFallback, "IndexNotReady");

        if (result.Approximate && h.Delta > 0)
        {
            foreach (var entry in BMStore.Records(this, table, [BMStore.Delta], h))
            {
                var doc = BMStore.Latest(this, table, BMStore.Suffix([BMStore.Doc], (ulong)entry.Id), h);
                Require(doc != null && doc.Revision > h.Indexed, Corrupt);
                Consider(doc);
            }
        }
        else if (!result.Approximate)
            foreach (var row in BMStore.Records(this, table, [BMStore.Doc], h))
                Consider(row);
        if (result.Approximate && result.Items.Count < limit)
        {
            if (q.ExactFallback) return VectorBM25(table, h, q with { Hnsw = false }, limit);
            result.Partial = true;
            result.Reason = "InsufficientCandidates";
        }
        BM25.Trim(result.Items, limit);
        return result;
    }

    /// <summary>Fuse independent lexical and vector windows at the same revision.</summary>
    public BM25Result TextHybridRRFSearch(string tableName, BM25Query query)
    {
        using var h = BMStore.Read(this, tableName);
        var q = query;
        Require(q.C > 0 && q.Limit >= 0 && q.VectorWindow >= 0 && q.TextWindow >= 0 &&
            double.IsFinite(q.TextWeight) && double.IsFinite(q.VectorWeight) && q.TextWeight >= 0 && q.VectorWeight >= 0);
        var result = new BM25Result { Method = "RRF", Revision = h.Revision };
        if (q.Limit == 0) return result;
        if (q.TextWeight > 0 && q.TextWindow > 0)
            result.Lexical = LexicalBM25(tableName, h, q, q.TextWindow).Items;
        if (q.VectorWeight > 0 && q.VectorWindow > 0)
        {
            var v = VectorBM25(tableName, h, q, q.VectorWindow);
            result.Vector = v.Items;
            result.Approximate = v.Approximate;
            result.Partial = v.Partial;
            result.Reason = v.Reason;
        }
        var channels = new[]{new RRFChannel(result.Lexical.Select(x=>x.Id).ToArray(),q.TextWeight,q.TextWindow),
            new RRFChannel(result.Vector.Select(x=>x.Id).ToArray(),q.VectorWeight,q.VectorWindow)};
        result.Candidates = channels.SelectMany(x => x.Ids).Distinct().Count();
        result.Items = FuseRRF(channels, null, q.C, q.Limit);
        if (q.Explain)
        {
            for (int i = 0; i < result.Items.Count; i++)
            {
                var hit = result.Items[i];
                var explanation = new List<object>();
                for (int ch = 0; ch < 2; ch++)
                {
                    int at = Array.IndexOf(channels[ch].Ids, hit.Id);
                    if (at < 0) continue;
                    var original = (ch == 0 ? result.Lexical : result.Vector)[at];
                    explanation.Add(new
                    {
                        channel = ch == 0 ? "text" : "vector",
                        rank = at + 1,
                        score = original.Score,
                        contribution = channels[ch].Weight / ((double)q.C + at + 1)
                    });
                }
                result.Items[i] = hit with { Explanation = explanation };
            }
        }
        return result;
    }
}
