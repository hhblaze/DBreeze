// Use only with ExactNumericKeys.cs in the same .NET 8 application.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DBreeze.SchemeInternal;
using DBreeze.Transactions;
using DBreeze.Utils;

namespace DBreeze.Deployment;

internal static class ExactNumericIndexes
{
    internal static readonly NumericIndex<decimal, byte[]> Decimal =
        new(13, ExactNumericKeys.DecimalKey, key => ExactNumericKeys.ReadDecimal(key));
    internal static readonly NumericIndex<double, long> Double =
        new(sizeof(long), ExactNumericKeys.DoubleKey, key => ExactNumericKeys.ReadDouble(key.To_Int64_BigEndian()));
    internal static readonly NumericIndex<float, int> Single =
        new(sizeof(int), ExactNumericKeys.SingleKey, key => ExactNumericKeys.ReadSingle(key.To_Int32_BigEndian()));
}

/// <summary>
/// Build a separate index from an authoritative, repeatable, strictly ascending
/// snapshot with an independent count. Use a fresh name and an exclusive
/// maintenance window. Never drop or switch the old index from this helper.
/// </summary>
internal sealed class NumericIndex<TNumber, TKey> where TNumber : struct, IComparable<TNumber>
{
    private readonly int keyLength;
    private readonly Func<TNumber, TKey> encode;
    private readonly Func<byte[], TNumber> decode;

    internal NumericIndex(int keyLength, Func<TNumber, TKey> encode, Func<byte[], TNumber> decode)
    {
        this.keyLength = keyLength;
        this.encode = encode;
        this.decode = decode;
    }

    // One transaction. DBreeze can retain an empty schema entry after rollback.
    internal void BuildNew(DBreezeEngine db, string name, ulong expected,
        IEnumerable<KeyValuePair<TNumber, byte[]?>> snapshot)
    {
        Validate(db, name, expected, snapshot);
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(name);
        if (db.Scheme.IfUserTableExists(name))
            throw new InvalidOperationException("The destination table already exists.");

        ulong count = 0;
        TNumber previous = default;
        foreach (var row in snapshot)
        {
            if (count == expected) throw new InvalidDataException("Too many source rows.");
            if (count != 0 && previous.CompareTo(row.Key) >= 0)
                throw new InvalidDataException($"Duplicate or unordered numeric key at row {count + 1}.");
            tx.Insert<TKey, byte[]?>(name, encode(row.Key), row.Value, out _, out bool duplicate, true);
            if (duplicate) throw new InvalidDataException($"Duplicate encoded key at row {count + 1}.");
            previous = row.Key;
            count++;
        }
        if (count != expected) throw new InvalidDataException("Incomplete source snapshot.");
        Compare(tx, name, expected, snapshot);
        tx.Commit();
    }

    // Repeat after reopening the database, before switching the application.
    internal void Verify(DBreezeEngine db, string name, ulong expected,
        IEnumerable<KeyValuePair<TNumber, byte[]?>> snapshot)
    {
        Validate(db, name, expected, snapshot);
        using var tx = db.GetTransaction();
        if (!db.Scheme.IfUserTableExists(name))
            throw new InvalidDataException("The destination table is missing.");
        Compare(tx, name, expected, snapshot);
    }

    private static void Validate(DBreezeEngine db, string name, ulong expected,
        IEnumerable<KeyValuePair<TNumber, byte[]?>> snapshot)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (expected == 0) throw new ArgumentOutOfRangeException(nameof(expected));
        DbUserTables.UserTableNameIsOk(name);
        // Older DBreeze versions did not reject malformed UTF-16 names.
        new UTF8Encoding(false, true).GetByteCount(name);
    }

    private void Compare(Transaction tx, string name, ulong expected,
        IEnumerable<KeyValuePair<TNumber, byte[]?>> snapshot)
    {
        if (tx.Count(name) != expected) throw new InvalidDataException("Unexpected index count.");
        using var source = snapshot.GetEnumerator();
        ulong count = 0;
        // The integer converters accept a prefix of a longer key. Check
        // physical width before decoding so a verified key can be looked up.
        foreach (var stored in tx.SelectForward<byte[], byte[]?>(name))
        {
            byte[] key = stored.Key;
            if (key.Length != keyLength)
                throw new InvalidDataException($"Invalid index key length at row {count + 1}.");
            if (!source.MoveNext()) throw new InvalidDataException("Missing source row.");
            var row = source.Current;
            byte[]? value = stored.Value;
            if (decode(key).CompareTo(row.Key) != 0 ||
                (value is null) != (row.Value is null) || !value.AsSpan().SequenceEqual(row.Value))
                throw new InvalidDataException($"Index differs from source at row {count + 1}.");
            count++;
        }
        if (count != expected || source.MoveNext())
            throw new InvalidDataException("Index and source lengths differ.");
    }
}
