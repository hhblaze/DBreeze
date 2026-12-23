// Include this source in a .NET 8 application using existing DBreeze
// float, double or decimal indexes. Decimal requires the matching assembly.
// Existing rows, including equal numbers with different scales, stay intact.
#nullable enable
using System;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using DBreeze.DataTypes;
using DBreeze.Transactions;

namespace DBreeze.Deployment;

internal enum NumericInsertResult
{
    InexactKey,
    Exists,
    Inserted
}

internal static class LegacyNumericInsert
{
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InsertDecimalIfAbsent")]
    private static extern bool InsertDecimal(Transaction tx, string tableName, decimal key, byte[]? value);

    // Bind once. An earlier assembly can have the decimal writer without
    // the newer queue-aware writers. Still older DLLs handle binary keys only.
    private static class Writers
    {
        private const BindingFlags Methods = BindingFlags.Instance | BindingFlags.NonPublic;
        internal delegate bool Writer(Transaction tx, string tableName, byte[] key, byte[]? value);
        private static readonly Writer? Binary = typeof(Transaction)
            .GetMethod("InsertBinaryNumberIfAbsent", Methods)?.CreateDelegate<Writer>();
        internal static readonly bool FlushBeforeDecimal = Binary == null &&
            typeof(Transaction).GetMethod("InsertDecimalIfAbsent", Methods) != null;
        internal static readonly Writer Insert = Binary ?? Legacy;

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_t")]
        private static extern ref Transaction Owner(RandomKeySorter sorter);

        internal static void FlushLegacy(Transaction tx, string tableName)
        {
            var sorter = tx.RandomKeySorter;
            if (sorter == null || !ReferenceEquals(Owner(sorter), tx))
                throw new InvalidOperationException("Keep the transaction's original RandomKeySorter.");
            sorter.Flush(tableName);
        }

        private static bool Legacy(Transaction tx, string tableName, byte[] key, byte[]? value)
        {
            FlushLegacy(tx, tableName);
            tx.Insert(tableName, key, value, out _, out bool occupied, dontUpdateIfExists: true);
            return !occupied;
        }
    }

    // Keep TKey generic so the compiler cannot silently widen a float key
    // to double (or convert an integer into a floating-point key).
    internal static NumericInsertResult InsertNumericIfAbsent<TKey, TValue>(
        this Transaction tx, string tableName, TKey key, TValue value)
        where TKey : struct, IFloatingPoint<TKey>
    {
        ArgumentNullException.ThrowIfNull(tx);
        if (typeof(TKey) == typeof(decimal))
        {
            byte[]? payload = DataTypesConvertor.ConvertValue(value);
            if (Writers.FlushBeforeDecimal) Writers.FlushLegacy(tx, tableName);
            return InsertDecimal(tx, tableName, (decimal)(object)key, payload)
                ? NumericInsertResult.Inserted : NumericInsertResult.Exists;
        }
        if (typeof(TKey) != typeof(double) && typeof(TKey) != typeof(float))
            throw new NotSupportedException("Expected a float, double or decimal key.");

        // Test the actual bytes that will be inserted. Even if the current
        // decoder can recover a finite double endpoint, older readers cannot.
        byte[] bytes = DataTypesConvertor.ConvertKey(key);
        if (DataTypesConvertor.ConvertBack<TKey>(bytes) != key ||
            (typeof(TKey) == typeof(double) && Math.Abs((double)(object)key) == double.MaxValue))
            return NumericInsertResult.InexactKey;

        // An older writer may already have stored a rounded neighbour here.
        // The tree must check and insert in one operation on the write path.
        return Writers.Insert(tx, tableName, bytes, DataTypesConvertor.ConvertValue(value))
            ? NumericInsertResult.Inserted : NumericInsertResult.Exists;
    }
}
