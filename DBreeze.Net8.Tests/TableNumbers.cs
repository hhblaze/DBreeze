// Include this file in a .NET 8 application using the matching DBreeze.Net8 build.
using System;
using System.Runtime.CompilerServices;

namespace DBreeze.Deployment;

internal static class TableNumbers
{
    /// <summary>
    /// Returns the number of a registered user table in this schema, regardless of storage.
    /// Only an absent name returns false (number = 0). Invalid names and read errors throw.
    /// A registration does not guarantee that the table has physical files or data.
    /// </summary>
    internal static bool TryGetTableNumber(this Scheme scheme, string tableName, out ulong number)
    {
        ArgumentNullException.ThrowIfNull(scheme);
        return ReadNumber(scheme, tableName, out number);
    }

    // Keep the DLL's public surface unchanged. Requires the paired Scheme implementation.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TryGetTableNumber")]
    private static extern bool ReadNumber(Scheme scheme, string tableName, out ulong number);
}
