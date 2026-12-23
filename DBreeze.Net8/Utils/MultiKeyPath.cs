using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DBreeze.Utils;

// Tuple reconstruction depends only on the key type. The compiled delegate
// must not be part of a cloned object graph, which intentionally drops delegates.
internal static class MultiKeyPath<TKey> where TKey : ITuple
{
    internal static readonly Lazy<Func<List<object>, TKey>> Reader = new(() =>
    {
        // A tuple with eight or more components nests a ValueTuple in Rest.
        // Validate that shape before inspecting the default key or using reflection.
        Type type = typeof(TKey);
        for (int offset = 0; ; offset += 7)
        {
            Type form = type.IsGenericType ? type.GetGenericTypeDefinition() : null;
            if (offset < 14 && form == typeof(ValueTuple<,,,,,,,>))
            {
                type = type.GetGenericArguments()[7];
                continue;
            }

            if ((offset != 0 && form == typeof(ValueTuple<>)) || form == typeof(ValueTuple<,>) ||
                (offset < 14 && (form == typeof(ValueTuple<,,>) || form == typeof(ValueTuple<,,,>) ||
                    form == typeof(ValueTuple<,,,,>) || form == typeof(ValueTuple<,,,,,>) ||
                    form == typeof(ValueTuple<,,,,,,>))))
                break;

            throw new NotSupportedException("A MultiKey key must be a ValueTuple with 2 to 16 components.");
        }

        TKey key = default;
        Func<List<object>, TKey> read = null;
        MultiKeyDictionary.CreateDeconstructDelegate(key.Length, typeof(TKey), ref read);
        return read;
    });

    internal static IEnumerable<(TKey, TValue)> Decode<TValue>(byte[] data)
    {
        var decode = MultiKeyDictionary.ByteArrayDeSerializator;
        if (decode == null) return null;
        return (IEnumerable<(TKey, TValue)>)decode(data, typeof(IEnumerable<(TKey, TValue)>))
            ?? throw new System.IO.InvalidDataException("MultiKey decoder returned no sequence.");
    }

    internal static void ValidateRemoval(object[] keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        int length = default(TKey).Length;
        if (keys.Length > length)
            throw new ArgumentException($"Key dimension is {length}.", nameof(keys));
    }

    // Build the missing suffix off the live tree. Publish it only after every
    // component is valid. Existing prefixes are read once and need no rollback.
    internal static object Branch(TKey keys, int start, int length, object value,
        bool sorted, bool concurrent = false)
    {
        for (int i = length - 1; i >= start; --i)
        {
            object component = keys[i];
            if (component == null)
            {
                if (concurrent)
                    throw new ArgumentNullException(nameof(keys), "Unsupported key type NULL");
                throw new Exception("Unsupported key type NULL");
            }

            value = sorted
                ? new SortedDictionary<object, object> { [component] = value }
                : new Dictionary<object, object> { [component] = value };
        }
        return value;
    }
}
