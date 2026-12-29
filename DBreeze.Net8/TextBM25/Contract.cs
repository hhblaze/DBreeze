using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace DBreeze.TextBM25;

/// <summary>A field's weight is applied before saturation.</summary>
public sealed record BM25Field(string Name = "body", double Weight = 1, double B = 0.75);

/// <summary>Persisted schema. Use the same profile when reopening an index.</summary>
public sealed class BM25Definition
{
    public BM25Field[] Fields { get; init; } = [new()];
    /// <summary>Unicode1 analyzes raw Text. PretokenizedV1 takes exact Fields and query Tokens.</summary>
    public string Analyzer { get; init; } = "Unicode1";
    public string Idf { get; init; } = "Positive";
    public double K1 { get; init; } = 1.2;
    public SortedDictionary<string, string> Metadata { get; init; } = new(StringComparer.Ordinal);
    public int Dimension { get; init; }
    public string Space { get; init; } = "";
    public bool SinglePrecision { get; init; }
}

/// <summary>Supply Text for Unicode1 or Fields for PretokenizedV1. Insert replaces the entire document.</summary>
public sealed class BM25Document
{
    public long Id { get; init; }
    public Dictionary<string, string> Text { get; init; } = new();
    public Dictionary<string, string[]> Fields { get; init; } = new();
    public JsonObject Meta { get; init; } = new();
    public double[] Vector { get; init; }
    public string Space { get; init; } = "";
    public string SourceVersion { get; init; }
}

public sealed record BM25Range(long? Min = null, long? Max = null, bool ExcludeMin = false, bool ExcludeMax = false);

public sealed class BM25Filter
{
    public JsonObject Eq { get; init; } = new();
    public Dictionary<string, JsonArray> OneOf { get; init; } = new();
    public Dictionary<string, BM25Range> Ranges { get; init; } = new();
    public string[] Exists { get; init; } = [];

    internal void Validate(BM25Definition s)
    {
        BM25.Require(Eq != null && OneOf != null && Ranges != null && Exists != null);
        foreach (var (k, v) in Eq) BM25.ValidateValue(s, k, v);
        foreach (var (k, list) in OneOf)
        {
            BM25.Require(s.Metadata.ContainsKey(k) && list != null);
            foreach (var v in list) BM25.ValidateValue(s, k, v);
        }
        foreach (var (k, r) in Ranges)
            BM25.Require(s.Metadata.GetValueOrDefault(k) == "Int64" && r != null && !(r.Min > r.Max));
        BM25.Require(Exists.All(s.Metadata.ContainsKey));
    }

    internal bool Matches(JsonObject values)
    {
        foreach (var (k, v) in Eq)
            if (!JsonNode.DeepEquals(values[k], v)) return false;
        foreach (var (k, list) in OneOf)
            if (values[k] == null || !list.Any(v => JsonNode.DeepEquals(v, values[k]))) return false;
        foreach (var (k, r) in Ranges)
        {
            if (values[k] == null) return false;
            long v = values[k].Deserialize<long>();
            if (v < r.Min || v > r.Max || r.ExcludeMin && v == r.Min || r.ExcludeMax && v == r.Max) return false;
        }
        return Exists.All(values.ContainsKey);
    }
}

/// <summary>Channel windows are independent of the final result limit.</summary>
public sealed record BM25Query
{
    [JsonIgnore]
    public System.Threading.CancellationToken Cancellation { get; init; }
    public string Text { get; init; } = "";
    public string[] Tokens { get; init; } = [];
    public bool All { get; init; }
    public BM25Filter Filter { get; init; } = new();
    public int Limit { get; init; } = 10;
    public bool Explain { get; init; }
    public double[] Vector { get; init; } = [];
    public string Space { get; init; } = "";
    public int TextWindow { get; init; } = 50;
    public int VectorWindow { get; init; } = 50;
    public double TextWeight { get; init; } = 1;
    public double VectorWeight { get; init; } = 1;
    public int C { get; init; } = 60;
    public bool Hnsw { get; init; }
    public int CandidateBudget { get; init; } = 1000;
    public bool ExactFallback { get; init; } = true;
}

public sealed record RRFChannel(long[] Ids, double Weight = 1, int Window = 50);
public sealed record BM25Hit(long Id, double Score, List<object> Explanation = null);
public sealed class BM25Result
{
    public List<BM25Hit> Items { get; internal set; } = new();
    public ulong Revision { get; internal set; }
    public int Candidates { get; internal set; }
    public bool Approximate { get; internal set; }
    public bool Partial { get; internal set; }
    public string Method { get; internal set; }
    public string Reason { get; internal set; }
    public List<BM25Hit> Lexical { get; internal set; } = new();
    public List<BM25Hit> Vector { get; internal set; } = new();
}
public sealed record BM25Stats(ulong Revision, ulong Count, ulong[] Lengths, SortedDictionary<string, ulong> Df);

/// <summary>Verified index totals without a materialized vocabulary.</summary>
public sealed record BM25Verification(ulong Revision, ulong Count, ulong[] Lengths, ulong Terms);

/// <summary>Portable analyzer and rank fusion, also usable on independent candidate lists.</summary>
public static partial class BM25
{
    internal const string Corrupt = "CorruptIndex";
    internal static readonly JsonSerializerOptions Wire = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    internal static void Require(bool condition, string error = "InvalidParameter")
    {
        if (!condition) throw new InvalidDataException(error);
    }

    internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    internal static bool ValidTerm(string s) => !string.IsNullOrEmpty(s) && Utf8.GetByteCount(s) <= 65516;

    internal static void Validate(BM25Definition s)
    {
        Require(s?.Fields is { Length: > 0 and <= 256 } && s.Metadata != null && s.Space != null &&
            s.Analyzer is "Unicode1" or "PretokenizedV1" && s.Idf is "Positive" or "Fts5Compat" &&
            double.IsFinite(s.K1) && s.K1 >= 0 && s.Dimension >= 0 && (s.Dimension == 0) == (s.Space.Length == 0));
        var names = new HashSet<string>();
        foreach (var f in s.Fields)
            Require(f != null && !string.IsNullOrEmpty(f.Name) && names.Add(f.Name) &&
                f.B is >= 0 and <= 1 && double.IsFinite(f.Weight) && f.Weight > 0);
        foreach (var (k, kind) in s.Metadata)
            Require(k.Length > 0 && kind is "Keyword" or "Boolean" or "Int64");
    }

    internal static void ValidateValue(BM25Definition s, string key, JsonNode value)
    {
        Require(value != null && (s.Metadata.GetValueOrDefault(key) switch
        {
            "Keyword" => value.GetValueKind() == JsonValueKind.String,
            "Boolean" => value.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
            "Int64" => value.GetValueKind() == JsonValueKind.Number &&
                long.TryParse(value.ToJsonString(), System.Globalization.NumberStyles.AllowLeadingSign,
                    System.Globalization.CultureInfo.InvariantCulture, out _),
            _ => false
        }));
    }

    internal static double Norm(double[] v)
    {
        double n = 0;
        foreach (double x in v) n = double.Hypot(n, x);
        Require(double.IsFinite(n) && n >= 1e-10);
        return n;
    }

    internal static double[] Coordinates(BM25Definition s, double[] vector, string space)
    {
        Require(s.Dimension > 0 && vector?.Length == s.Dimension && space == s.Space);
        var v = s.SinglePrecision ? Array.ConvertAll(vector, x => (double)(float)x) : (double[])vector.Clone();
        Norm(v);
        return v;
    }

    internal static BM25Document Prepare(BM25Definition s, BM25Document doc, bool stored = false)
    {
        Require(doc != null && doc.Id >= 0 && doc.Text != null && doc.Fields != null && doc.Meta != null && doc.Space != null);
        bool raw = !stored && s.Analyzer == "Unicode1";
        Require(raw ? doc.Fields.Count == 0 : doc.Text.Count == 0);
        var fields = raw ? doc.Text.ToDictionary(p => p.Key, p => Tokenize(p.Value)) : doc.Fields;
        foreach (var (name, ts) in fields)
            Require(s.Fields.Any(f => f.Name == name) && ts != null && ts.All(ValidTerm));
        foreach (var (key, value) in doc.Meta) ValidateValue(s, key, value);
        return new BM25Document
        {
            Id = doc.Id,
            Fields = raw || stored ? fields : fields.ToDictionary(x => x.Key, x => (string[])x.Value.Clone()),
            Meta = stored ? doc.Meta : (JsonObject)doc.Meta.DeepClone(),
            Space = doc.Space,
            SourceVersion = doc.SourceVersion,
            Vector = doc.Vector == null ? null : Coordinates(s, doc.Vector, doc.Space)
        };
    }
}
