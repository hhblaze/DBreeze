// Include this .NET 8 source with the matching DBreeze assembly.
// Reads homogeneous tables written with the built-in numeric key encoders.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DBreeze.DataTypes;
using DBreeze.Transactions;

namespace DBreeze.Deployment;

internal static class NumericRanges
{
    // Match SelectForwardFromTo / SelectBackwardFromTo endpoint order.
    // Compare the values decoded from storage, even when the bounds round.
    internal static IEnumerable<Row<TKey, TValue>> SelectNumericForwardFromTo<TKey, TValue>(
        this Transaction tx, string tableName, TKey start, bool includeStart,
        TKey stop, bool includeStop, bool asReadVisibilityScope = false)
        where TKey : struct, IComparable<TKey> =>
        Query<TKey, TValue>.Read(tx, tableName, start, includeStart, stop, includeStop, false, asReadVisibilityScope);

    internal static IEnumerable<Row<TKey, TValue>> SelectNumericBackwardFromTo<TKey, TValue>(
        this Transaction tx, string tableName, TKey start, bool includeStart,
        TKey stop, bool includeStop, bool asReadVisibilityScope = false)
        where TKey : struct, IComparable<TKey> =>
        Query<TKey, TValue>.Read(tx, tableName, start, includeStart, stop, includeStop, true, asReadVisibilityScope);

    // .NET 8 UnsafeAccessor cannot bind a generic method. Resolve it once
    // per closed pair without changing the public surface of DBreeze.dll.
    private static class Query<TKey, TValue> where TKey : struct, IComparable<TKey>
    {
        internal delegate IEnumerable<Row<TKey, TValue>> Reader(Transaction tx, string tableName,
            TKey start, bool includeStart, TKey stop, bool includeStop, bool reverse, bool scope);

        internal static readonly Reader Read = typeof(Transaction)
            .GetMethod("ReadNumericRange", BindingFlags.Instance | BindingFlags.NonPublic)?
            .MakeGenericMethod(typeof(TKey), typeof(TValue)).CreateDelegate<Reader>() ?? Missing;

        private static IEnumerable<Row<TKey, TValue>> Missing(Transaction tx, string tableName,
            TKey start, bool includeStart, TKey stop, bool includeStop, bool reverse, bool scope) =>
            throw new MissingMethodException("NumericRanges requires the matching DBreeze.Net8 assembly.");
    }

    // Use this key for a point lookup, update or removal of the selected
    // entry. Re-encoding row.Key can select another representation of the
    // same number. Only copy on request, never give out the row's array.
    internal static byte[] CopyStoredNumericKey<TKey, TValue>(this Row<TKey, TValue> row)
        where TKey : struct, IComparable<TKey>
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!row.Exists) throw new InvalidOperationException("The row has no stored key.");
        int width = typeof(TKey) == typeof(decimal) ? 15 :
            typeof(TKey) == typeof(double) ? 9 : typeof(TKey) == typeof(float) ? 4 :
            throw new NotSupportedException("Expected a decimal, float or double key.");
        byte[] key = Stored<TKey, TValue>.Read(row);
        if (key.Length != width) throw new InvalidDataException("Unexpected numeric key length.");
        return key.AsSpan().ToArray();
    }

    // Bind once per closed row type, independently of range enumeration.
    private static class Stored<TKey, TValue>
    {
        internal static readonly Func<Row<TKey, TValue>, byte[]> Read = typeof(Row<TKey, TValue>)
            .GetProperty("StoredKey", BindingFlags.Instance | BindingFlags.NonPublic)?
            .GetMethod?.CreateDelegate<Func<Row<TKey, TValue>, byte[]>>() ?? Missing;

        private static byte[] Missing(Row<TKey, TValue> row) =>
            throw new MissingMethodException("CopyStoredNumericKey requires the matching DBreeze.Net8 assembly.");
    }
}
