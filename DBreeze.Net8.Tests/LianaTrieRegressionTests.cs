using DBreeze;
using DBreeze.DataTypes;
using DBreeze.LianaTrie;
using DBreeze.Storage;
using DBreeze.Transactions;
using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;

internal static class LianaTrieRegressionTests
{
    private const string RecreateTable = "liana-recreate";
    private const string ContractTable = "liana-contract";
    private static readonly string DatabaseTestRoot =
        Environment.GetEnvironmentVariable("DBREEZE_TEST_ROOT") ?? @"D:\Temp\DbreezeDbTest";
    private static readonly IComparer<byte[]> ByteComparer = new LexicographicByteComparer();

    internal static void RemoveAllWithFileRecreationKeepsTableReusable()
    {
        RunRemoveAllWithFileRecreation(storageOnDisk: false);
        RunRemoveAllWithFileRecreation(storageOnDisk: true);
    }

    internal static void EarlyDisposedNestedTablesFollowMasterTransaction()
    {
        RunEarlyDisposedNestedTables(storageOnDisk: false);
        RunEarlyDisposedNestedTables(storageOnDisk: true);
        RunDirectLTrieEarlyDispose();
    }

    internal static void OpenNestedTableSupportsRepeatedCommitCycles()
    {
        RunOpenNestedTableCommitCycles(storageOnDisk: false);
        RunOpenNestedTableCommitCycles(storageOnDisk: true);
        RunRecursiveNestedCommitCycles(storageOnDisk: false);
        RunRecursiveNestedCommitCycles(storageOnDisk: true);
        RunMultiTableNestedCommitCycles();
        RunDirectLTrieRepeatedCommitCycles();
    }

    internal static void ReadOnlyPointLookupsPreserveGenerationMapsAndFiles()
    {
        RunReadOnlyPointLookups(storageOnDisk: false);
        RunReadOnlyPointLookups(storageOnDisk: true);
    }

    internal static void DiskPointReadFastPathPreservesBoundariesAndEagerRows()
    {
        const string longTable = "point-fast-long";
        const string byteTable = "point-fast-bytes";
        const string stringTable = "point-fast-strings";
        string folder = Path.Combine(DatabaseTestRoot,
            nameof(DiskPointReadFastPathPreservesBoundariesAndEagerRows), Guid.NewGuid().ToString("N"));
        DBreezeEngine engine = null;
        try
        {
            engine = new DBreezeEngine(folder);
            long[] longKeys = { Int64.MinValue, -1, 0, 1, Int64.MaxValue };
            byte[][] longValues =
            {
                null,
                Array.Empty<byte>(),
                Enumerable.Repeat((byte)0x10, 16).ToArray(),
                Enumerable.Repeat((byte)0x20, 256).ToArray(),
                Enumerable.Repeat((byte)0x30, 4 * 1024).ToArray(),
            };
            byte[][] byteKeys =
            {
                Array.Empty<byte>(), new byte[] { 0 }, new byte[] { 0, 0 },
                new byte[] { 0, 1 }, new byte[] { 255 },
            };
            string[] stringKeys = { String.Empty, "a", "aa", "a/b", "\uFFFF" };

            using (var write = engine.GetTransaction())
            {
                write.SynchronizeTables(longTable, byteTable, stringTable);
                for (int index = 0; index < longKeys.Length; index++)
                {
                    write.Insert<long, byte[]>(longTable, longKeys[index], longValues[index]);
                    write.Insert<byte[], byte[]>(byteTable, byteKeys[index], longValues[index]);
                    write.Insert<string, byte[]>(stringTable, stringKeys[index], longValues[index]);
                }
                write.Commit();
            }

            Row<long, byte[]>[] eagerLong;
            Row<byte[], byte[]>[] eagerBytes;
            Row<string, byte[]>[] eagerStrings;
            using (var eager = engine.GetTransaction())
            {
                eager.ValuesLazyLoadingIsOn = false;
                eagerLong = longKeys.Select(key => eager.Select<long, byte[]>(longTable, key)).ToArray();
                eagerBytes = byteKeys.Select(key => eager.Select<byte[], byte[]>(byteTable, key)).ToArray();
                eagerStrings = stringKeys.Select(key => eager.Select<string, byte[]>(stringTable, key)).ToArray();
            }

            for (int index = 0; index < longKeys.Length; index++)
            {
                AssertNullableSequenceEqual(longValues[index], eagerLong[index].Value,
                    $"Eager long boundary {index} after transaction dispose.");
                AssertNullableSequenceEqual(longValues[index], eagerBytes[index].Value,
                    $"Eager byte prefix {index} after transaction dispose.");
                AssertNullableSequenceEqual(longValues[index], eagerStrings[index].Value,
                    $"Eager string prefix {index} after transaction dispose.");
            }

            using (var lazy = engine.GetTransaction())
            {
                lazy.ValuesLazyLoadingIsOn = true;
                for (int index = 0; index < longKeys.Length; index++)
                {
                    AssertNullableSequenceEqual(longValues[index],
                        lazy.Select<long, byte[]>(longTable, longKeys[index]).Value,
                        $"Lazy long boundary {index}.");
                    AssertNullableSequenceEqual(longValues[index],
                        lazy.Select<byte[], byte[]>(byteTable, byteKeys[index]).Value,
                        $"Lazy byte prefix {index}.");
                    AssertNullableSequenceEqual(longValues[index],
                        lazy.Select<string, byte[]>(stringTable, stringKeys[index]).Value,
                        $"Lazy string prefix {index}.");
                }
                Assert(!lazy.Select<long, byte[]>(longTable, 2).Exists, "Missing long key exists.");
                Assert(!lazy.Select<byte[], byte[]>(byteTable, new byte[] { 0, 0, 0 }).Exists,
                    "Missing prefix-collision key exists.");
                Assert(!lazy.Select<string, byte[]>(stringTable, "aaa").Exists,
                    "Missing string prefix-collision key exists.");
            }
        }
        finally
        {
            engine?.Dispose();
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    internal static void DiskLazyPointReadBoundsShortKeyProbes()
    {
        const string table = "point-short-keys";
        string folder = Path.Combine(DatabaseTestRoot,
            nameof(DiskLazyPointReadBoundsShortKeyProbes), Guid.NewGuid().ToString("N"));
        try
        {
            byte[][] keys =
            {
                new byte[] { 0x20, 1, 2, 3 }, new byte[] { 0x21, 1, 2, 3 },
                CreatePrefixKey(0x40, 99), CreatePrefixKey(0x41, 99),
                CreatePrefixKey(0x40, 100), CreatePrefixKey(0x41, 100),
                CreatePrefixKey(0x40, 101), CreatePrefixKey(0x41, 101),
            };
            byte[][] values = keys.Select((_, index) =>
                Enumerable.Repeat((byte)(index + 1), 256).ToArray()).ToArray();
            string path;
            using (var seedEngine = new DBreezeEngine(folder))
            {
                using (var seed = seedEngine.GetTransaction())
                {
                    for (int index = 0; index < keys.Length; index++)
                        seed.Insert(table, keys[index], values[index]);
                    seed.Commit();
                }

                // Shortening a value in place changes its record to protocol 1.
                using var shorten = seedEngine.GetTransaction();
                for (int index = 1; index < keys.Length; index += 2)
                {
                    values[index] = values[index][..192];
                    shorten.Insert(table, keys[index], values[index]);
                }
                shorten.Commit();
                path = seedEngine.Scheme.GetTablePathFromTableName(table);
            }

            byte[] file = File.ReadAllBytes(path);
            using var engine = new DBreezeEngine(folder);
            using var read = engine.GetTransaction();
            read.ValuesLazyLoadingIsOn = true;
            Row<byte[], byte[]> Select(byte[] key) => read.Select<byte[], byte[]>(table, key);
            for (int index = keys.Length - 1; index >= 0; index--)
            {
                var row = Select(keys[index]);
                Assert(row.Exists, $"Point key {index} is missing.");
                AssertSequenceEqual(keys[index], row.Key, $"Point key {index}.");
                AssertSequenceEqual(values[index], row.Value, $"Point value {index}.");
                int offset = checked((int)BinaryPrimitives.ReadUInt64BigEndian(row.LinkToValue));
                AssertEqual((byte)(index % 2), file[offset], $"Stored protocol for key {index}.");
            }

            foreach (byte[] absent in new[]
            {
                new byte[] { 0x20, 1, 2, 4 }, new byte[] { 0x21, 1, 2, 4 },
                keys[0][..3], keys[1][..3], keys[2][..98], keys[3][..98],
                Append(keys[6], 1), Append(keys[7], 1),
            })
                Assert(!Select(absent).Exists, $"Unexpected point key {Format(absent)}.");

            var pending = new[] { Select(keys[0]), Select(keys[1]) };
            byte[] replacement = Enumerable.Repeat((byte)0xA7, 128).ToArray();
            Task.Factory.StartNew(() =>
            {
                using var write = engine.GetTransaction();
                write.Insert(table, keys[0], replacement);
                write.Insert(table, keys[1], replacement);
                write.Commit();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                .WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

            for (int index = 0; index < pending.Length; index++)
            {
                AssertSequenceEqual(pending[index].LinkToValue, Select(keys[index]).LinkToValue,
                    $"Update must keep the original link for key {index}.");
                AssertSequenceEqual(replacement, pending[index].Value,
                    $"First value access after a committed in-place update for key {index}.");
            }

            AssertMappedShortKeyProbe(read, table, keys[0]);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }

        static byte[] CreatePrefixKey(byte first, int length)
        {
            var key = new byte[length];
            key[0] = first;
            return key;
        }
    }

    private static void AssertMappedShortKeyProbe(Transaction read, string table, byte[] key)
    {
        const int mappedReads = 8;
        const int mappedBytes = 9;
        const int mappedFallbacks = 10;
        const int longestRecordHeader = 11;
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        Type diagnostics = typeof(DBreezeEngine).Assembly.GetType(
            "DBreeze.Storage.CommittedReadDiagnostics", throwOnError: true);
        var isEnabled = (Func<bool>)diagnostics.GetMethod("IsEnabled", flags).CreateDelegate(typeof(Func<bool>));
        var setEnabled = (Action<bool>)diagnostics.GetMethod("SetEnabled", flags).CreateDelegate(typeof(Action<bool>));
        var getDiagnostics = (Func<long[]>)diagnostics.GetMethod("GetDiagnostics", flags).CreateDelegate(typeof(Func<long[]>));

        // Warm the generation path so the count covers the key probe alone.
        Assert(read.Select<byte[], byte[]>(table, key).Exists, "Short key is missing before measurement.");
        bool wasEnabled = isEnabled();
        setEnabled(true);
        try
        {
            long[] start = getDiagnostics();
            var row = read.Select<byte[], byte[]>(table, key);
            long[] end = getDiagnostics();
            Assert(row.Exists, "Short key is missing during measurement.");
            long reads = end[mappedReads] - start[mappedReads];
            // A committed read can use the buffered fallback when mapping is unavailable.
            if (reads == 0 && end[mappedFallbacks] > start[mappedFallbacks])
                return;
            AssertEqual(1L, reads, "Expected one mapped key probe.");
            long copied = end[mappedBytes] - start[mappedBytes];
            int limit = longestRecordHeader + key.Length;
            Assert(copied > 0 && copied <= limit,
                $"Mapped key probe copied {copied} bytes, expected at most {limit}.");
        }
        finally
        {
            setEnabled(wasEnabled);
        }
    }

    internal static void TraversalContractMatchesReferenceModel()
    {
        AssertEmptyTraversalContract();
        CheckFullScanNodeOrder();

        byte[][] keys =
        {
            Array.Empty<byte>(),
            new byte[] { 0 },
            new byte[] { 0, 0 },
            new byte[] { 0, 255 },
            new byte[] { 1 },
            new byte[] { 1, 0 },
            new byte[] { 1, 0, 0 },
            new byte[] { 1, 0, 255 },
            new byte[] { 1, 1 },
            new byte[] { 2 },
            new byte[] { 127 },
            new byte[] { 128 },
            new byte[] { 254, 255 },
            new byte[] { 255 },
            new byte[] { 255, 0 },
            Enumerable.Repeat((byte)42, 4_096).ToArray(),
        };

        byte[][] forward = keys.OrderBy(static key => key, ByteComparer).ToArray();
        byte[][] backward = forward.Reverse().ToArray();

        using var engine = CreateMemoryEngine();
        using (var transaction = engine.GetTransaction())
        {
            foreach (byte[] key in keys)
                transaction.Insert(ContractTable, key, ValueFor(key));
            transaction.Commit();
        }

        foreach (bool lazyLoading in new[] { true, false })
        {
            using var transaction = engine.GetTransaction();
            transaction.ValuesLazyLoadingIsOn = lazyLoading;

            AssertRows(forward,
                transaction.SelectForward<byte[], byte[]>(ContractTable),
                $"Forward, lazy={lazyLoading}");
            AssertRows(backward,
                transaction.SelectBackward<byte[], byte[]>(ContractTable),
                $"Backward, lazy={lazyLoading}");

            byte[] pivot = { 1, 0 };
            foreach (bool include in new[] { false, true })
            {
                AssertRows(forward.Where(key => Compare(key, pivot) > 0 || include && Compare(key, pivot) == 0),
                    transaction.SelectForwardStartFrom<byte[], byte[]>(ContractTable, pivot, include),
                    $"ForwardStartFrom include={include}, lazy={lazyLoading}");
                AssertRows(backward.Where(key => Compare(key, pivot) < 0 || include && Compare(key, pivot) == 0),
                    transaction.SelectBackwardStartFrom<byte[], byte[]>(ContractTable, pivot, include),
                    $"BackwardStartFrom include={include}, lazy={lazyLoading}");
            }

            byte[] rangeStart = { 0 };
            byte[] rangeStop = { 2 };
            foreach (bool includeStart in new[] { false, true })
            {
                foreach (bool includeStop in new[] { false, true })
                {
                    AssertRows(forward.Where(key => InForwardRange(key, rangeStart, includeStart, rangeStop, includeStop)),
                        transaction.SelectForwardFromTo<byte[], byte[]>(
                            ContractTable, rangeStart, includeStart, rangeStop, includeStop),
                        $"ForwardFromTo {includeStart}/{includeStop}, lazy={lazyLoading}");
                    AssertRows(backward.Where(key => InBackwardRange(key, rangeStop, includeStop, rangeStart, includeStart)),
                        transaction.SelectBackwardFromTo<byte[], byte[]>(
                            ContractTable, rangeStop, includeStop, rangeStart, includeStart),
                        $"BackwardFromTo {includeStop}/{includeStart}, lazy={lazyLoading}");
                }
            }

            foreach (ulong skip in new[] { 0UL, 1UL, 5UL, (ulong)keys.Length, ulong.MaxValue })
            {
                int count = skip >= (ulong)keys.Length ? keys.Length : (int)skip;
                AssertRows(forward.Skip(count),
                    transaction.SelectForwardSkip<byte[], byte[]>(ContractTable, skip),
                    $"ForwardSkip {skip}, lazy={lazyLoading}");
                AssertRows(backward.Skip(count),
                    transaction.SelectBackwardSkip<byte[], byte[]>(ContractTable, skip),
                    $"BackwardSkip {skip}, lazy={lazyLoading}");
            }

            foreach (byte[] skipPivot in new[] { pivot, new byte[] { 1, 0, 1 } })
            {
                foreach (ulong skip in new[] { 0UL, 1UL, ulong.MaxValue })
                {
                    byte[][] forwardCandidates = forward.Where(key => Compare(key, skipPivot) > 0).ToArray();
                    byte[][] backwardCandidates = backward.Where(key => Compare(key, skipPivot) < 0).ToArray();
                    int forwardSkip = skip >= (ulong)forwardCandidates.Length ? forwardCandidates.Length : (int)skip;
                    int backwardSkip = skip >= (ulong)backwardCandidates.Length ? backwardCandidates.Length : (int)skip;

                    AssertRows(forwardCandidates.Skip(forwardSkip),
                        transaction.SelectForwardSkipFrom<byte[], byte[]>(ContractTable, skipPivot, skip),
                        $"ForwardSkipFrom {Format(skipPivot)}/{skip}, lazy={lazyLoading}");
                    AssertRows(backwardCandidates.Skip(backwardSkip),
                        transaction.SelectBackwardSkipFrom<byte[], byte[]>(ContractTable, skipPivot, skip),
                        $"BackwardSkipFrom {Format(skipPivot)}/{skip}, lazy={lazyLoading}");
                }
            }

            byte[] prefix = { 1, 0 };
            byte[][] prefixForward = forward.Where(key => StartsWith(key, prefix)).ToArray();
            AssertRows(prefixForward,
                transaction.SelectForwardStartsWith<byte[], byte[]>(ContractTable, prefix),
                $"ForwardStartsWith, lazy={lazyLoading}");
            AssertRows(prefixForward.Reverse(),
                transaction.SelectBackwardStartsWith<byte[], byte[]>(ContractTable, prefix),
                $"BackwardStartsWith, lazy={lazyLoading}");

            byte[] closest = { 1, 0, 128, 77 };
            byte[] closestPrefix = LongestExistingPrefix(forward, closest);
            byte[][] closestForward = forward.Where(key => StartsWith(key, closestPrefix)).ToArray();
            AssertRows(closestForward,
                transaction.SelectForwardStartsWithClosestToPrefix<byte[], byte[]>(ContractTable, closest),
                $"ForwardClosestPrefix, lazy={lazyLoading}");
            AssertRows(closestForward.Reverse(),
                transaction.SelectBackwardStartsWithClosestToPrefix<byte[], byte[]>(ContractTable, closest),
                $"BackwardClosestPrefix, lazy={lazyLoading}");

            AssertRow(forward[0], transaction.Min<byte[], byte[]>(ContractTable), $"Min, lazy={lazyLoading}");
            AssertRow(backward[0], transaction.Max<byte[], byte[]>(ContractTable), $"Max, lazy={lazyLoading}");
        }
    }

    internal static void AlternativeTraversalsAreIterativeAndIsolated()
    {
        const int depth = 8_192;
        byte[] prefix = Enumerable.Repeat((byte)0x42, depth).ToArray();
        byte[][] keys = CreateDeepTraversalKeys(prefix);
        byte[][] forward = keys.OrderBy(static key => key, ByteComparer).ToArray();
        byte[][] backward = forward.Reverse().ToArray();

        using var engine = CreateMemoryEngine();
        using (var transaction = engine.GetTransaction())
        {
            foreach (byte[] key in keys)
                transaction.Insert(ContractTable, key, CompactValueFor(key));
            transaction.Commit();
        }

        foreach (bool lazyLoading in new[] { true, false })
        {
            using var transaction = engine.GetTransaction();
            transaction.ValuesLazyLoadingIsOn = lazyLoading;
            AssertDeepTraversalMatrix(transaction, ContractTable, prefix, forward, backward, lazyLoading);
        }

        AssertEmptyAlternativeTraversalContract();
        AssertReadVisibilityForAlternativeTraversals(engine, prefix);
        AssertEagerRowsSurviveRecreation();
    }

    internal static void RecursiveNestedTraversalsAreIterative()
    {
        foreach (bool storageOnDisk in new[] { false, true })
        {
            byte[] prefix = Enumerable.Repeat((byte)0x63, 8_192).ToArray();
            byte[][] keys = CreateDeepTraversalKeys(prefix);
            byte[][] forward = keys.OrderBy(static key => key, ByteComparer).ToArray();
            byte[][] backward = forward.Reverse().ToArray();
            byte[] rootKey = { 0x10 };
            byte[] secondKey = { 0x20 };
            byte[] thirdKey = { 0x30 };
            byte[] fourthKey = { 0x40 };

            RunStorageScenario(
                $"deep-nested-traversal-{storageOnDisk}",
                storageOnDisk,
                engine =>
                {
                    using var transaction = engine.GetTransaction();
                    transaction.Insert(ContractTable, rootKey, new byte[] { 1 });

                    NestedTable level1 = null;
                    NestedTable level2 = null;
                    NestedTable level3 = null;
                    NestedTable level4 = null;
                    try
                    {
                        level1 = transaction.InsertTable(ContractTable, rootKey, 0);
                        level1.Insert(secondKey, new byte[] { 2 });
                        level2 = level1.GetTable(secondKey, 1);
                        level2.Insert(thirdKey, new byte[] { 3 });
                        level3 = level2.GetTable(thirdKey, 2);
                        level3.Insert(fourthKey, new byte[] { 4 });
                        level4 = level3.GetTable(fourthKey, 3);
                        foreach (byte[] key in keys)
                            level4.Insert(key, CompactValueFor(key));

                        // All nested owners deliberately remain open until the master transaction commits.
                        transaction.Commit();
                    }
                    finally
                    {
                        level4?.Dispose();
                        level3?.Dispose();
                        level2?.Dispose();
                        level1?.Dispose();
                    }
                },
                engine =>
                {
                    foreach (bool lazyLoading in new[] { true, false })
                    {
                        using var transaction = engine.GetTransaction();
                        using NestedTable level1 = transaction.SelectTable(ContractTable, rootKey, 0);
                        using NestedTable level2 = level1.GetTable(secondKey, 1);
                        using NestedTable level3 = level2.GetTable(thirdKey, 2);
                        using NestedTable level4 = level3.GetTable(fourthKey, 3);
                        level4.ValuesLazyLoadingIsOn = lazyLoading;
                        AssertDeepNestedTraversalMatrix(level4, prefix, forward, backward, lazyLoading);
                    }
                });
        }
    }

    private static void AssertDeepTraversalMatrix(
        Transaction transaction,
        string table,
        byte[] prefix,
        byte[][] forward,
        byte[][] backward,
        bool lazyLoading)
    {
        byte[] existingPivot = Append(prefix, 0x00);
        byte[] missingPivot = Append(prefix, 0x00, 0x80);
        byte[] rangeStop = Append(prefix, 0x01);
        byte[] closestCandidate = Append(prefix, 0x02, 0x77);

        foreach (byte[] pivot in new[] { existingPivot, missingPivot, new byte[] { 0x40 }, new byte[] { 0x44 } })
        {
            foreach (bool include in new[] { false, true })
            {
                AssertCompactRows(
                    forward.Where(key => Compare(key, pivot) > 0 || include && Compare(key, pivot) == 0),
                    transaction.SelectForwardStartFrom<byte[], byte[]>(table, pivot, include),
                    $"Deep ForwardStartFrom {Format(pivot)}/{include}, lazy={lazyLoading}.");
                AssertCompactRows(
                    backward.Where(key => Compare(key, pivot) < 0 || include && Compare(key, pivot) == 0),
                    transaction.SelectBackwardStartFrom<byte[], byte[]>(table, pivot, include),
                    $"Deep BackwardStartFrom {Format(pivot)}/{include}, lazy={lazyLoading}.");
            }
        }

        foreach (bool includeStart in new[] { false, true })
        {
            foreach (bool includeStop in new[] { false, true })
            {
                AssertCompactRows(
                    forward.Where(key => InForwardRange(key, existingPivot, includeStart, rangeStop, includeStop)),
                    transaction.SelectForwardFromTo<byte[], byte[]>(
                        table, existingPivot, includeStart, rangeStop, includeStop),
                    $"Deep ForwardFromTo {includeStart}/{includeStop}, lazy={lazyLoading}.");
                AssertCompactRows(
                    backward.Where(key => InBackwardRange(key, rangeStop, includeStop, existingPivot, includeStart)),
                    transaction.SelectBackwardFromTo<byte[], byte[]>(
                        table, rangeStop, includeStop, existingPivot, includeStart),
                    $"Deep BackwardFromTo {includeStop}/{includeStart}, lazy={lazyLoading}.");
            }
        }

        foreach (ulong skip in new[] { 0UL, 1UL, 3UL, (ulong)forward.Length, ulong.MaxValue })
        {
            byte[][] forwardCandidates = forward.Where(key => Compare(key, missingPivot) > 0).ToArray();
            byte[][] backwardCandidates = backward.Where(key => Compare(key, missingPivot) < 0).ToArray();
            int forwardSkip = skip >= (ulong)forwardCandidates.Length ? forwardCandidates.Length : (int)skip;
            int backwardSkip = skip >= (ulong)backwardCandidates.Length ? backwardCandidates.Length : (int)skip;
            AssertCompactRows(forwardCandidates.Skip(forwardSkip),
                transaction.SelectForwardSkipFrom<byte[], byte[]>(table, missingPivot, skip),
                $"Deep ForwardSkipFrom {skip}, lazy={lazyLoading}.");
            AssertCompactRows(backwardCandidates.Skip(backwardSkip),
                transaction.SelectBackwardSkipFrom<byte[], byte[]>(table, missingPivot, skip),
                $"Deep BackwardSkipFrom {skip}, lazy={lazyLoading}.");
        }

        byte[][] prefixForward = forward.Where(key => StartsWith(key, prefix)).ToArray();
        AssertCompactRows(prefixForward,
            transaction.SelectForwardStartsWith<byte[], byte[]>(table, prefix),
            $"Deep ForwardStartsWith, lazy={lazyLoading}.");
        AssertCompactRows(prefixForward.Reverse(),
            transaction.SelectBackwardStartsWith<byte[], byte[]>(table, prefix),
            $"Deep BackwardStartsWith, lazy={lazyLoading}.");
        AssertCompactRows(prefixForward,
            transaction.SelectForwardStartsWithClosestToPrefix<byte[], byte[]>(table, closestCandidate),
            $"Deep ForwardClosestPrefix, lazy={lazyLoading}.");
        AssertCompactRows(prefixForward.Reverse(),
            transaction.SelectBackwardStartsWithClosestToPrefix<byte[], byte[]>(table, closestCandidate),
            $"Deep BackwardClosestPrefix, lazy={lazyLoading}.");

        AssertCompactRow(forward[0], transaction.Min<byte[], byte[]>(table), $"Deep Min, lazy={lazyLoading}.");
        AssertCompactRow(backward[0], transaction.Max<byte[], byte[]>(table), $"Deep Max, lazy={lazyLoading}.");

        int leadingCount = 2;
        byte[][] leadingForward = forward.Where(key => Compare(key, existingPivot) < 0).ToArray();
        leadingForward = leadingForward.Skip(Math.Max(0, leadingForward.Length - leadingCount)).ToArray();
        byte[][] forwardRange = forward
            .Where(key => InForwardRange(key, existingPivot, true, rangeStop, true)).ToArray();
        AssertCompactRows(leadingForward.Concat(forwardRange),
            transaction.SelectForwardFromTo<byte[], byte[]>(
                table, existingPivot, true, rangeStop, true, leadingCount),
            $"Deep ForwardFromTo leading, lazy={lazyLoading}.");

        byte[][] leadingBackward = forward.Where(key => Compare(key, rangeStop) > 0).Take(leadingCount).Reverse().ToArray();
        byte[][] backwardRange = backward
            .Where(key => InBackwardRange(key, rangeStop, true, existingPivot, true)).ToArray();
        AssertCompactRows(leadingBackward.Concat(backwardRange),
            transaction.SelectBackwardFromTo<byte[], byte[]>(
                table, rangeStop, true, existingPivot, true, leadingCount),
            $"Deep BackwardFromTo leading, lazy={lazyLoading}.");

        IEnumerable<Row<byte[], byte[]>> repeatable =
            transaction.SelectForwardStartFrom<byte[], byte[]>(table, missingPivot, true);
        byte[][] repeatableExpected = forward.Where(key => Compare(key, missingPivot) >= 0).ToArray();
        AssertCompactRows(repeatableExpected, repeatable, $"Deep repeatable first pass, lazy={lazyLoading}.");
        AssertCompactRows(repeatableExpected, repeatable, $"Deep repeatable second pass, lazy={lazyLoading}.");

        AssertEarlyDispose(transaction.SelectForwardStartFrom<byte[], byte[]>(table, existingPivot, true),
            $"Deep ForwardStartFrom early dispose, lazy={lazyLoading}.");
        AssertEarlyDispose(transaction.SelectBackwardSkipFrom<byte[], byte[]>(table, rangeStop, 0),
            $"Deep BackwardSkipFrom early dispose, lazy={lazyLoading}.");
        AssertEarlyDispose(transaction.SelectForwardStartsWith<byte[], byte[]>(table, prefix),
            $"Deep StartsWith early dispose, lazy={lazyLoading}.");
        AssertEarlyDispose(
            transaction.SelectBackwardStartsWithClosestToPrefix<byte[], byte[]>(table, closestCandidate),
            $"Deep ClosestPrefix early dispose, lazy={lazyLoading}.");
    }

    private static void AssertDeepNestedTraversalMatrix(
        NestedTable table,
        byte[] prefix,
        byte[][] forward,
        byte[][] backward,
        bool lazyLoading)
    {
        byte[] existingPivot = Append(prefix, 0x00);
        byte[] missingPivot = Append(prefix, 0x00, 0x80);
        byte[] rangeStop = Append(prefix, 0x01);
        byte[] closestCandidate = Append(prefix, 0x02, 0x77);

        AssertCompactRows(forward.Where(key => Compare(key, existingPivot) >= 0),
            table.SelectForwardStartFrom<byte[], byte[]>(existingPivot, true),
            $"Nested ForwardStartFrom, lazy={lazyLoading}.");
        AssertCompactRows(backward.Where(key => Compare(key, rangeStop) <= 0),
            table.SelectBackwardStartFrom<byte[], byte[]>(rangeStop, true),
            $"Nested BackwardStartFrom, lazy={lazyLoading}.");
        AssertCompactRows(forward.Where(key => InForwardRange(key, existingPivot, true, rangeStop, false)),
            table.SelectForwardFromTo<byte[], byte[]>(existingPivot, true, rangeStop, false),
            $"Nested ForwardFromTo, lazy={lazyLoading}.");
        AssertCompactRows(backward.Where(key => InBackwardRange(key, rangeStop, true, existingPivot, false)),
            table.SelectBackwardFromTo<byte[], byte[]>(rangeStop, true, existingPivot, false),
            $"Nested BackwardFromTo, lazy={lazyLoading}.");

        byte[][] forwardCandidates = forward.Where(key => Compare(key, missingPivot) > 0).ToArray();
        byte[][] backwardCandidates = backward.Where(key => Compare(key, missingPivot) < 0).ToArray();
        foreach (ulong skip in new[] { 0UL, 1UL, ulong.MaxValue })
        {
            int forwardSkip = skip >= (ulong)forwardCandidates.Length ? forwardCandidates.Length : (int)skip;
            int backwardSkip = skip >= (ulong)backwardCandidates.Length ? backwardCandidates.Length : (int)skip;
            AssertCompactRows(forwardCandidates.Skip(forwardSkip),
                table.SelectForwardSkipFrom<byte[], byte[]>(missingPivot, skip),
                $"Nested ForwardSkipFrom {skip}, lazy={lazyLoading}.");
            AssertCompactRows(backwardCandidates.Skip(backwardSkip),
                table.SelectBackwardSkipFrom<byte[], byte[]>(missingPivot, skip),
                $"Nested BackwardSkipFrom {skip}, lazy={lazyLoading}.");
        }

        byte[][] prefixForward = forward.Where(key => StartsWith(key, prefix)).ToArray();
        AssertCompactRows(prefixForward, table.SelectForwardStartsWith<byte[], byte[]>(prefix),
            $"Nested ForwardStartsWith, lazy={lazyLoading}.");
        AssertCompactRows(prefixForward.Reverse(), table.SelectBackwardStartsWith<byte[], byte[]>(prefix),
            $"Nested BackwardStartsWith, lazy={lazyLoading}.");
        AssertCompactRows(prefixForward,
            table.SelectForwardStartsWithClosestToPrefix<byte[], byte[]>(closestCandidate),
            $"Nested ForwardClosestPrefix, lazy={lazyLoading}.");
        AssertCompactRows(prefixForward.Reverse(),
            table.SelectBackwardStartsWithClosestToPrefix<byte[], byte[]>(closestCandidate),
            $"Nested BackwardClosestPrefix, lazy={lazyLoading}.");
        AssertCompactRow(forward[0], table.Min<byte[], byte[]>(), $"Nested Min, lazy={lazyLoading}.");
        AssertCompactRow(backward[0], table.Max<byte[], byte[]>(), $"Nested Max, lazy={lazyLoading}.");

        IEnumerable<Row<byte[], byte[]>> repeatable = table.SelectForwardStartsWith<byte[], byte[]>(prefix);
        AssertCompactRows(prefixForward, repeatable, $"Nested repeatable first pass, lazy={lazyLoading}.");
        AssertCompactRows(prefixForward, repeatable, $"Nested repeatable second pass, lazy={lazyLoading}.");
        AssertEarlyDispose(table.SelectForwardStartFrom<byte[], byte[]>(existingPivot, true),
            $"Nested StartFrom early dispose, lazy={lazyLoading}.");
        AssertEarlyDispose(table.SelectBackwardStartsWith<byte[], byte[]>(prefix),
            $"Nested StartsWith early dispose, lazy={lazyLoading}.");
    }

    private static void AssertEmptyAlternativeTraversalContract()
    {
        const string table = "liana-empty-key-contract";
        using var engine = CreateMemoryEngine();
        using (var transaction = engine.GetTransaction())
        {
            transaction.Insert(table, Array.Empty<byte>(), new byte[] { 0xEE });
            transaction.Insert(table, new byte[] { 1 }, new byte[] { 1 });
            transaction.Commit();
        }

        foreach (bool lazyLoading in new[] { true, false })
        {
            using var transaction = engine.GetTransaction();
            transaction.ValuesLazyLoadingIsOn = lazyLoading;
            byte[] empty = Array.Empty<byte>();
            AssertEqual("[],[01]", Keys(transaction.SelectForwardStartFrom<byte[], byte[]>(table, empty, true)),
                "ForwardStartFrom(empty, inclusive).");
            AssertEqual("[01]", Keys(transaction.SelectForwardStartFrom<byte[], byte[]>(table, empty, false)),
                "ForwardStartFrom(empty, exclusive).");
            AssertEqual("[]", Keys(transaction.SelectBackwardStartFrom<byte[], byte[]>(table, empty, true)),
                "BackwardStartFrom(empty, inclusive).");
            AssertEqual("", Keys(transaction.SelectBackwardStartFrom<byte[], byte[]>(table, empty, false)),
                "BackwardStartFrom(empty, exclusive).");
            AssertEqual("[01]", Keys(transaction.SelectForwardSkipFrom<byte[], byte[]>(table, empty, 0)),
                "ForwardSkipFrom(empty, 0).");
            AssertEqual("", Keys(transaction.SelectForwardSkipFrom<byte[], byte[]>(table, empty, 1)),
                "ForwardSkipFrom(empty, 1).");
            AssertEqual("", Keys(transaction.SelectBackwardSkipFrom<byte[], byte[]>(table, empty, 0)),
                "BackwardSkipFrom(empty, 0).");
            AssertEqual("", Keys(transaction.SelectBackwardSkipFrom<byte[], byte[]>(table, empty, 1)),
                "BackwardSkipFrom(empty, 1).");
            AssertEqual(0,
                transaction.SelectForwardStartsWith<byte[], byte[]>(table, Array.Empty<byte>()).Count(),
                "ForwardStartsWith(empty) must remain empty.");
            AssertEqual(0,
                transaction.SelectBackwardStartsWith<byte[], byte[]>(table, Array.Empty<byte>()).Count(),
                "BackwardStartsWith(empty) must remain empty.");
            AssertEqual(0,
                transaction.SelectForwardStartsWithClosestToPrefix<byte[], byte[]>(table, Array.Empty<byte>()).Count(),
                "ForwardClosestPrefix(empty) must remain empty.");
            AssertEqual(0,
                transaction.SelectBackwardStartsWithClosestToPrefix<byte[], byte[]>(table, Array.Empty<byte>()).Count(),
                "BackwardClosestPrefix(empty) must remain empty.");
        }

        static string Keys(IEnumerable<Row<byte[], byte[]>> rows) =>
            String.Join(",", rows.Select(row => "[" + Convert.ToHexString(row.Key) + "]"));
    }

    private static void AssertReadVisibilityForAlternativeTraversals(DBreezeEngine engine, byte[] prefix)
    {
        byte[] newKey = Append(prefix, 0x00, 0x80);
        using var transaction = engine.GetTransaction();
        transaction.Insert(ContractTable, newKey, CompactValueFor(newKey));

        Assert(transaction.SelectForwardStartFrom<byte[], byte[]>(ContractTable, newKey, true)
                .Any(row => row.Key.AsSpan().SequenceEqual(newKey)),
            "Write-root StartFrom did not see the uncommitted row.");
        Assert(!transaction.SelectForwardStartFrom<byte[], byte[]>(ContractTable, newKey, true, true)
                .Any(row => row.Key.AsSpan().SequenceEqual(newKey)),
            "Read-visibility StartFrom saw the uncommitted row.");
        Assert(transaction.SelectBackwardStartsWith<byte[], byte[]>(ContractTable, newKey)
                .Any(row => row.Key.AsSpan().SequenceEqual(newKey)),
            "Write-root StartsWith did not see the uncommitted row.");
        Assert(!transaction.SelectBackwardStartsWith<byte[], byte[]>(ContractTable, newKey, true)
                .Any(row => row.Key.AsSpan().SequenceEqual(newKey)),
            "Read-visibility StartsWith saw the uncommitted row.");
        transaction.Rollback();
    }

    private static void AssertEagerRowsSurviveRecreation()
    {
        const string table = "liana-eager-recreate";
        byte[][] keys =
        {
            new byte[] { 1, 0 }, new byte[] { 1, 1 }, new byte[] { 1, 2 }, new byte[] { 2 },
        };

        using var engine = CreateMemoryEngine();
        using (var transaction = engine.GetTransaction())
        {
            foreach (byte[] key in keys)
                transaction.Insert(table, key, CompactValueFor(key));
            transaction.Commit();
        }

        using var eager = engine.GetTransaction();
        eager.ValuesLazyLoadingIsOn = false;
        var retained = new List<(Row<byte[], byte[]> Row, byte[] Expected)>();
        AddRetained(retained, eager.SelectForwardStartFrom<byte[], byte[]>(table, new byte[] { 1, 0 }, true).First());
        AddRetained(retained, eager.SelectBackwardStartFrom<byte[], byte[]>(table, new byte[] { 1, 2 }, true).First());
        AddRetained(retained, eager.SelectForwardSkipFrom<byte[], byte[]>(table, new byte[] { 1, 0 }, 0).First());
        AddRetained(retained, eager.SelectBackwardSkipFrom<byte[], byte[]>(table, new byte[] { 2 }, 0).First());
        AddRetained(retained, eager.SelectForwardStartsWith<byte[], byte[]>(table, new byte[] { 1 }).First());
        AddRetained(retained, eager.SelectBackwardStartsWith<byte[], byte[]>(table, new byte[] { 1 }).First());
        AddRetained(retained,
            eager.SelectForwardStartsWithClosestToPrefix<byte[], byte[]>(table, new byte[] { 1, 9 }).First());
        AddRetained(retained,
            eager.SelectBackwardStartsWithClosestToPrefix<byte[], byte[]>(table, new byte[] { 1, 9 }).First());
        AddRetained(retained, eager.Min<byte[], byte[]>(table));
        AddRetained(retained, eager.Max<byte[], byte[]>(table));

        IEnumerable<Row<byte[], byte[]>> repeatable =
            eager.SelectForwardStartFrom<byte[], byte[]>(table, new byte[] { 1 }, true);
        AssertCompactRows(keys.OrderBy(static key => key, ByteComparer), repeatable, "Eager repeatable first pass.");
        AssertCompactRows(keys.OrderBy(static key => key, ByteComparer), repeatable, "Eager repeatable second pass.");

        eager.RemoveAllKeys(table, true);
        foreach ((Row<byte[], byte[]> row, byte[] expected) in retained)
            AssertSequenceEqual(expected, row.Value, "Eager traversal row was not materialized before recreation.");
    }

    private static void AddRetained(
        ICollection<(Row<byte[], byte[]> Row, byte[] Expected)> retained,
        Row<byte[], byte[]> row)
    {
        retained.Add((row, CompactValueFor(row.Key)));
    }

    private static void AssertEarlyDispose(IEnumerable<Row<byte[], byte[]>> rows, string message)
    {
        using IEnumerator<Row<byte[], byte[]>> iterator = rows.GetEnumerator();
        Assert(iterator.MoveNext(), message + " No first row.");
        Assert(iterator.Current.Exists, message + " First row does not exist.");
    }

    private static byte[][] CreateDeepTraversalKeys(byte[] prefix)
    {
        return new[]
        {
            new byte[] { 0x41, 0xFF },
            prefix,
            Append(prefix, 0x00),
            Append(prefix, 0x00, 0x00),
            Append(prefix, 0x00, 0xFF),
            Append(prefix, 0x01),
            Append(prefix, 0x01, 0x00),
            Append(prefix, 0xFF),
            new byte[] { 0x43 },
            new byte[] { 0xFF },
            new byte[] { 0xFF, 0x00 },
            new byte[] { 0xFF, 0xFF },
        };
    }

    private static byte[] Append(byte[] prefix, params byte[] suffix)
    {
        byte[] result = new byte[prefix.Length + suffix.Length];
        Buffer.BlockCopy(prefix, 0, result, 0, prefix.Length);
        Buffer.BlockCopy(suffix, 0, result, prefix.Length, suffix.Length);
        return result;
    }

    private static byte[] CompactValueFor(byte[] key)
    {
        return new[]
        {
            (byte)(key.Length >> 8),
            (byte)key.Length,
            key.Length == 0 ? (byte)0 : key[0],
            key.Length == 0 ? (byte)0 : key[key.Length - 1],
        };
    }

    private static void AssertCompactRows(
        IEnumerable<byte[]> expectedKeys,
        IEnumerable<Row<byte[], byte[]>> actualRows,
        string message)
    {
        byte[][] expected = expectedKeys.ToArray();
        Row<byte[], byte[]>[] actual = actualRows.ToArray();
        AssertEqual(expected.Length, actual.Length, message + " count.");
        for (int i = 0; i < expected.Length; i++)
        {
            AssertSequenceEqual(expected[i], actual[i].Key, $"{message} key {i}.");
            AssertSequenceEqual(CompactValueFor(expected[i]), actual[i].Value, $"{message} value {i}.");
        }
    }

    private static void AssertCompactRow(byte[] expectedKey, Row<byte[], byte[]> actual, string message)
    {
        Assert(actual.Exists, message + " row does not exist.");
        AssertSequenceEqual(expectedKey, actual.Key, message + " key.");
        AssertSequenceEqual(CompactValueFor(expectedKey), actual.Value, message + " value.");
    }

    internal static void ChangeKeyPreservesDirtySiblingBranches()
    {
        foreach (bool storageOnDisk in new[] { false, true })
        {
            RunDirtySiblingChangeKey(storageOnDisk, insertedLeafCount: 1, sourceExists: true);
            RunDirtySiblingChangeKey(storageOnDisk, insertedLeafCount: 2, sourceExists: true);
            RunDirtySiblingChangeKey(storageOnDisk, insertedLeafCount: 2, sourceExists: false);
            RunMultipleBranchChangeKeys(storageOnDisk);
            RunDirtySiblingRollback(storageOnDisk);
            RunNestedParentRenameWithDirtySibling(storageOnDisk);
        }
    }

    internal static void MixedWriteEpochPreservesAllMutations()
    {
        string[] operationOrders = { "BCN", "BNC", "CBN", "CNB", "NBC", "NCB" };
        foreach (bool storageOnDisk in new[] { false, true })
        {
            foreach (string operationOrder in operationOrders)
                RunMixedWriteEpoch(storageOnDisk, operationOrder);
        }
    }

    private static void RunDirtySiblingChangeKey(bool storageOnDisk, int insertedLeafCount, bool sourceExists)
    {
        RunStorageScenario(
            $"dirty-sibling-{insertedLeafCount}-{sourceExists}",
            storageOnDisk,
            engine =>
            {
                using (var transaction = engine.GetTransaction())
                {
                    transaction.Insert(ContractTable, GeneratedKey(0), GeneratedValue(0));
                    transaction.Insert(ContractTable, GeneratedKey(1), GeneratedValue(1));
                    transaction.Commit();
                }

                using (var transaction = engine.GetTransaction())
                {
                    transaction.Insert(ContractTable, GeneratedKey(256), GeneratedValue(256));
                    if (insertedLeafCount == 2)
                        transaction.Insert(ContractTable, GeneratedKey(257), GeneratedValue(257));

                    byte[] sourceKey = GeneratedKey(sourceExists ? 1 : 100);
                    byte[] renamedKey = { 0x41, 0xFE, 0xED };
                    transaction.ChangeKey(ContractTable, sourceKey, renamedKey,
                        out byte[] pointer, out bool wasChanged);

                    AssertEqual(sourceExists, wasChanged, "ChangeKey result for a dirty sibling branch.");
                    Assert(sourceExists ? pointer is { Length: 8 } : pointer == null,
                        "ChangeKey returned an invalid value pointer.");
                    transaction.Commit();
                }
            },
            engine =>
            {
                byte[] renamedKey = { 0x41, 0xFE, 0xED };
                using var transaction = engine.GetTransaction();
                AssertSequenceEqual(GeneratedValue(256),
                    transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(256)).Value,
                    "First newly inserted sibling after ChangeKey.");
                if (insertedLeafCount == 2)
                {
                    AssertSequenceEqual(GeneratedValue(257),
                        transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(257)).Value,
                        "Second newly inserted sibling after ChangeKey.");
                }

                if (sourceExists)
                {
                    Assert(!transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(1)).Exists,
                        "Old key remained after ChangeKey.");
                    AssertSequenceEqual(GeneratedValue(1),
                        transaction.Select<byte[], byte[]>(ContractTable, renamedKey).Value,
                        "Renamed value after dirty-sibling ChangeKey.");
                }
                else
                {
                    AssertSequenceEqual(GeneratedValue(1),
                        transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(1)).Value,
                        "No-op ChangeKey changed an existing row.");
                    Assert(!transaction.Select<byte[], byte[]>(ContractTable, renamedKey).Exists,
                        "No-op ChangeKey created its destination key.");
                }

                AssertEqual((ulong)(2 + insertedLeafCount), transaction.Count(ContractTable),
                    "Row count after dirty-sibling ChangeKey.");
            });
    }

    private static void RunMultipleBranchChangeKeys(bool storageOnDisk)
    {
        byte[] firstRenamedKey = { 0x51, 0x01 };
        byte[] secondRenamedKey = { 0x61, 0x01 };
        RunStorageScenario(
            "multiple-branch-change-keys",
            storageOnDisk,
            engine =>
            {
                using (var transaction = engine.GetTransaction())
                {
                    transaction.Insert(ContractTable, GeneratedKey(0), GeneratedValue(0));
                    transaction.Insert(ContractTable, GeneratedKey(1), GeneratedValue(1));
                    transaction.Insert(ContractTable, GeneratedKey(256), GeneratedValue(256));
                    transaction.Insert(ContractTable, GeneratedKey(257), GeneratedValue(257));
                    transaction.Commit();
                }

                using (var transaction = engine.GetTransaction())
                {
                    transaction.Insert(ContractTable, GeneratedKey(512), GeneratedValue(512));
                    transaction.Insert(ContractTable, GeneratedKey(513), GeneratedValue(513));
                    transaction.ChangeKey(ContractTable, GeneratedKey(1), firstRenamedKey);
                    transaction.ChangeKey(ContractTable, GeneratedKey(257), secondRenamedKey);
                    transaction.Commit();
                }
            },
            engine =>
            {
                using var transaction = engine.GetTransaction();
                AssertSequenceEqual(GeneratedValue(512),
                    transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(512)).Value,
                    "First dirty leaf after multiple branch ChangeKey calls.");
                AssertSequenceEqual(GeneratedValue(513),
                    transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(513)).Value,
                    "Second dirty leaf after multiple branch ChangeKey calls.");
                Assert(!transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(1)).Exists,
                    "First old key remained after multiple branch ChangeKey calls.");
                Assert(!transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(257)).Exists,
                    "Second old key remained after multiple branch ChangeKey calls.");
                AssertSequenceEqual(GeneratedValue(1),
                    transaction.Select<byte[], byte[]>(ContractTable, firstRenamedKey).Value,
                    "First renamed value after multiple branch ChangeKey calls.");
                AssertSequenceEqual(GeneratedValue(257),
                    transaction.Select<byte[], byte[]>(ContractTable, secondRenamedKey).Value,
                    "Second renamed value after multiple branch ChangeKey calls.");
                AssertEqual(6UL, transaction.Count(ContractTable),
                    "Row count after multiple branch ChangeKey calls.");
            });
    }

    private static void RunDirtySiblingRollback(bool storageOnDisk)
    {
        RunStorageScenario(
            "dirty-sibling-rollback",
            storageOnDisk,
            engine =>
            {
                using (var transaction = engine.GetTransaction())
                {
                    transaction.Insert(ContractTable, GeneratedKey(0), GeneratedValue(0));
                    transaction.Insert(ContractTable, GeneratedKey(1), GeneratedValue(1));
                    transaction.Commit();
                }

                using (var transaction = engine.GetTransaction())
                {
                    transaction.Insert(ContractTable, GeneratedKey(256), GeneratedValue(256));
                    transaction.Insert(ContractTable, GeneratedKey(257), GeneratedValue(257));
                    transaction.ChangeKey(ContractTable, GeneratedKey(1), new byte[] { 0x41, 1 });
                    transaction.Rollback();
                }
            },
            engine =>
            {
                using var transaction = engine.GetTransaction();
                AssertSequenceEqual(GeneratedValue(0),
                    transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(0)).Value,
                    "First base row after rollback.");
                AssertSequenceEqual(GeneratedValue(1),
                    transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(1)).Value,
                    "Changed row after rollback.");
                Assert(!transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(256)).Exists,
                    "Rollback retained the first dirty sibling.");
                Assert(!transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(257)).Exists,
                    "Rollback retained the second dirty sibling.");
                Assert(!transaction.Select<byte[], byte[]>(ContractTable, new byte[] { 0x41, 1 }).Exists,
                    "Rollback retained the renamed key.");
                AssertEqual(2UL, transaction.Count(ContractTable), "Row count after dirty-sibling rollback.");
            });
    }

    private static void RunNestedParentRenameWithDirtySibling(bool storageOnDisk)
    {
        byte[] parentKey = GeneratedKey(1);
        byte[] renamedParentKey = { 0x41, 0xFA, 0xCE };
        RunStorageScenario(
            "dirty-sibling-nested-parent",
            storageOnDisk,
            engine =>
            {
                using (var transaction = engine.GetTransaction())
                {
                    transaction.Insert(ContractTable, GeneratedKey(0), GeneratedValue(0));
                    transaction.Insert(ContractTable, parentKey, GeneratedValue(1));
                    using NestedTable nested = transaction.InsertTable(ContractTable, parentKey, 0);
                    nested.Insert(new byte[] { 5 }, new byte[] { 55 });
                    using NestedTable deep = nested.GetTable(new byte[] { 5 }, 7);
                    deep.Insert(new byte[] { 6 }, new byte[] { 66 });
                    transaction.Commit();
                }

                using (var transaction = engine.GetTransaction())
                {
                    transaction.Insert(ContractTable, GeneratedKey(256), GeneratedValue(256));
                    transaction.Insert(ContractTable, GeneratedKey(257), GeneratedValue(257));
                    transaction.ChangeKey(ContractTable, parentKey, renamedParentKey);
                    transaction.Commit();
                }
            },
            engine =>
            {
                using var transaction = engine.GetTransaction();
                Assert(!transaction.Select<byte[], byte[]>(ContractTable, parentKey).Exists,
                    "Old nested parent remained after ChangeKey.");
                Assert(transaction.Select<byte[], byte[]>(ContractTable, renamedParentKey).Exists,
                    "Renamed nested parent is missing.");
                Assert(transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(256)).Exists,
                    "First dirty sibling was lost while renaming a nested parent.");
                Assert(transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(257)).Exists,
                    "Second dirty sibling was lost while renaming a nested parent.");
                using NestedTable nested = transaction.SelectTable(ContractTable, renamedParentKey, 0);
                Row<byte[], byte[]> nestedParent = nested.Select<byte[], byte[]>(new byte[] { 5 });
                Assert(nestedParent.Exists && nestedParent.Value is { Length: > 0 } && nestedParent.Value[0] == 55,
                    "Nested row after parent ChangeKey is missing its original payload.");
                using NestedTable deep = nested.GetTable(new byte[] { 5 }, 7);
                AssertSequenceEqual(new byte[] { 66 }, deep.Select<byte[], byte[]>(new byte[] { 6 }).Value,
                    "Recursive nested row after parent ChangeKey.");
            });
    }

    private static void RunMixedWriteEpoch(bool storageOnDisk, string operationOrder)
    {
        byte[] parentKey = { 0xF0, 0x01 };
        byte[] renamedKey = { 0x41, 0xFE, 0xED };
        RunStorageScenario(
            $"mixed-{operationOrder}",
            storageOnDisk,
            engine =>
            {
                using (var transaction = engine.GetTransaction())
                {
                    for (int i = 0; i < 256; i++)
                        transaction.Insert(ContractTable, GeneratedKey(i), GeneratedValue(i));
                    transaction.Insert(ContractTable, parentKey, new byte[] { 9 });
                    using NestedTable nested = transaction.InsertTable(ContractTable, parentKey, 0);
                    nested.Insert(new byte[] { 1 }, new byte[] { 11 });
                    nested.Insert<byte[], byte[]>(new byte[] { 2 }, null);
                    nested.Insert(new byte[] { 3 }, Array.Empty<byte>());
                    nested.Insert(new byte[] { 4 }, new byte[] { 44 });
                    using NestedTable deep = nested.GetTable(new byte[] { 4 }, 7);
                    deep.Insert(new byte[] { 5 }, new byte[] { 55 });
                    transaction.Commit();
                }

                using (var transaction = engine.GetTransaction())
                {
                    NestedTable nested = null;
                    NestedTable deep = null;
                    try
                    {
                        foreach (char operation in operationOrder)
                        {
                            switch (operation)
                            {
                                case 'B':
                                    for (int i = 0; i < 32; i++)
                                        transaction.Insert(ContractTable, GeneratedKey(i), UpdatedGeneratedValue(i));
                                    for (int i = 32; i < 64; i++)
                                        transaction.RemoveKey(ContractTable, GeneratedKey(i));
                                    for (int i = 256; i < 320; i++)
                                        transaction.Insert(ContractTable, GeneratedKey(i), GeneratedValue(i));
                                    break;
                                case 'C':
                                    transaction.ChangeKey(ContractTable, GeneratedKey(100), renamedKey);
                                    break;
                                case 'N':
                                    nested = transaction.InsertTable(ContractTable, parentKey, 0);
                                    nested.RemoveKey(new byte[] { 1 });
                                    nested.ChangeKey(new byte[] { 2 }, new byte[] { 0x12 });
                                    nested.Insert(new byte[] { 6 }, new byte[] { 66 });
                                    deep = nested.GetTable(new byte[] { 4 }, 7);
                                    deep.Insert(new byte[] { 7 }, new byte[] { 77 });
                                    break;
                                default:
                                    throw new InvalidOperationException($"Unknown mixed-epoch operation: {operation}.");
                            }
                        }

                        transaction.Commit();
                    }
                    finally
                    {
                        deep?.Dispose();
                        nested?.Dispose();
                    }
                }
            },
            engine => VerifyMixedWriteEpoch(engine, parentKey, renamedKey, operationOrder));
    }

    private static void VerifyMixedWriteEpoch(
        DBreezeEngine engine, byte[] parentKey, byte[] renamedKey, string operationOrder)
    {
        using var transaction = engine.GetTransaction();
        for (int i = 0; i < 32; i++)
        {
            AssertSequenceEqual(UpdatedGeneratedValue(i),
                transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(i)).Value,
                $"Updated row {i}, order {operationOrder}.");
        }
        for (int i = 32; i < 64; i++)
        {
            Assert(!transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(i)).Exists,
                $"Removed row {i}, order {operationOrder}.");
        }
        for (int i = 64; i < 256; i++)
        {
            if (i == 100)
                continue;
            AssertSequenceEqual(GeneratedValue(i),
                transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(i)).Value,
                $"Base row {i}, order {operationOrder}.");
        }
        for (int i = 256; i < 320; i++)
        {
            AssertSequenceEqual(GeneratedValue(i),
                transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(i)).Value,
                $"New row {i}, order {operationOrder}.");
        }

        Assert(!transaction.Select<byte[], byte[]>(ContractTable, GeneratedKey(100)).Exists,
            $"Old renamed key, order {operationOrder}.");
        AssertSequenceEqual(GeneratedValue(100),
            transaction.Select<byte[], byte[]>(ContractTable, renamedKey).Value,
            $"Renamed value, order {operationOrder}.");
        AssertEqual(289UL, transaction.Count(ContractTable), $"Mixed row count, order {operationOrder}.");

        using NestedTable nested = transaction.SelectTable(ContractTable, parentKey, 0);
        byte[][] expectedNestedKeys =
        {
            new byte[] { 3 }, new byte[] { 4 }, new byte[] { 6 }, new byte[] { 0x12 },
        };
        Row<byte[], byte[]>[] nestedRows = nested.SelectForward<byte[], byte[]>().ToArray();
        AssertEqual(expectedNestedKeys.Length, nestedRows.Length,
            $"Nested row count, order {operationOrder}.");
        for (int i = 0; i < expectedNestedKeys.Length; i++)
        {
            AssertSequenceEqual(expectedNestedKeys[i], nestedRows[i].Key,
                $"Nested key {i}, order {operationOrder}.");
        }
        Assert(nested.Select<byte[], byte[]>(new byte[] { 0x12 }).Exists,
            $"Renamed null nested row, order {operationOrder}.");
        Assert(nested.Select<byte[], byte[]>(new byte[] { 0x12 }).Value == null,
            $"Renamed null nested value, order {operationOrder}.");
        AssertSequenceEqual(new byte[] { 66 }, nested.Select<byte[], byte[]>(new byte[] { 6 }).Value,
            $"Inserted nested value, order {operationOrder}.");
        using NestedTable deep = nested.GetTable(new byte[] { 4 }, 7);
        AssertSequenceEqual(new byte[] { 55 }, deep.Select<byte[], byte[]>(new byte[] { 5 }).Value,
            $"Original recursive nested value, order {operationOrder}.");
        AssertSequenceEqual(new byte[] { 77 }, deep.Select<byte[], byte[]>(new byte[] { 7 }).Value,
            $"Inserted recursive nested value, order {operationOrder}.");
    }

    private static void RunOpenNestedTableCommitCycles(bool storageOnDisk)
    {
        const string table = "nested-repeated-commit";
        byte[] parent = { 0x10 };
        byte[] key1 = { 0x01 };
        byte[] key2 = { 0x02 };
        byte[] renamedKey = { 0x03 };
        byte[] finalKey = { 0x04 };
        byte[] removableKey = { 0x05 };
        byte[] secondHandleKey = { 0x06 };
        byte[] missingKey = { 0x7F };
        byte[] crossThreadKey = { 0x7E };
        byte[] dataBlockPointer = null;

        RunStorageScenario(
            nameof(OpenNestedTableSupportsRepeatedCommitCycles) + (storageOnDisk ? "-disk" : "-memory"),
            storageOnDisk,
            engine =>
            {
                DBreeze.Transactions.Transaction transaction = engine.GetTransaction();
                NestedTable nested = null;
                try
                {
                    nested = transaction.InsertTable(table, parent, 0);
                    nested.Insert(key1, new byte[] { 1, 2, 3 });
                    nested.Insert(removableKey, new byte[] { 50 });
                    transaction.Commit();

                    nested.Insert(key1, new byte[] { 1, 8, 3 });
                    nested.Insert(key2, new byte[] { 20 });
                    Task.Run(() =>
                    {
                        using var readerTransaction = engine.GetTransaction();
                        using NestedTable reader = readerTransaction.SelectTable(table, parent, 0);
                        AssertSequenceEqual(new byte[] { 1, 2, 3 }, reader.Select<byte[], byte[]>(key1).Value,
                            "Committed reader lost the first commit cycle.");
                        Assert(!reader.Select<byte[], byte[]>(key2).Exists,
                            "Committed reader observed the second dirty commit cycle.");
                    }).GetAwaiter().GetResult();

                    nested.InsertPart(key1, new byte[] { 9 }, 1);
                    nested.ChangeKey(key2, renamedKey);
                    nested.RemoveKey(removableKey);
                    NestedTable secondHandle = transaction.InsertTable(table, parent, 0);
                    secondHandle.Insert(secondHandleKey, new byte[] { 60 });
                    secondHandle.Dispose();
                    AssertThrows<ObjectDisposedException>(
                        () => secondHandle.Insert(new byte[] { 0x6A }, new byte[] { 1 }));
                    dataBlockPointer = nested.InsertDataBlock(null, new byte[] { 7, 8, 9 });
                    transaction.Commit();

                    AssertSequenceEqual(new byte[] { 1, 9, 3 }, nested.Select<byte[], byte[]>(key1).Value,
                        "Same handle did not advance after its second commit.");
                    AssertSequenceEqual(new byte[] { 20 }, nested.Select<byte[], byte[]>(renamedKey).Value,
                        "Same-handle ChangeKey was not committed.");
                    Assert(!nested.Select<byte[], byte[]>(removableKey).Exists,
                        "Same-handle RemoveKey was not committed.");
                    AssertSequenceEqual(new byte[] { 60 }, nested.Select<byte[], byte[]>(secondHandleKey).Value,
                        "An early-disposed sibling handle lost its mutation.");

                    nested.RemoveKey(key1);
                    nested.Insert(finalKey, new byte[] { 40 });
                    transaction.Rollback();

                    AssertSequenceEqual(new byte[] { 1, 9, 3 }, nested.Select<byte[], byte[]>(key1).Value,
                        "Rollback did not restore the previous commit cycle.");
                    Assert(!nested.Select<byte[], byte[]>(finalKey).Exists,
                        "Rollback retained a same-handle insert.");

                    nested.RemoveKey(missingKey, out bool wasRemoved);
                    nested.ChangeKey(missingKey, new byte[] { 0x70 }, out _, out bool wasChanged);
                    nested.Insert(renamedKey, new byte[] { 99 }, out _, out bool wasUpdated, true);
                    Assert(!wasRemoved, "Missing RemoveKey reported a mutation.");
                    Assert(!wasChanged, "Missing ChangeKey reported a mutation.");
                    Assert(wasUpdated, "Insert-if-absent did not report the existing key.");
                    transaction.Commit();

                    Exception wrongThread = Task.Run(() =>
                    {
                        try
                        {
                            nested.Insert(crossThreadKey, new byte[] { 1 });
                            return null;
                        }
                        catch (Exception ex)
                        {
                            return ex;
                        }
                    }).GetAwaiter().GetResult();
                    Assert(wrongThread is DBreeze.Exceptions.DBreezeException &&
                        wrongThread.Message.Contains("one thread", StringComparison.OrdinalIgnoreCase),
                        "A writable NestedTable accepted a mutation from another thread.");

                    nested.Insert(finalKey, new byte[] { 41 });
                    transaction.Commit();
                }
                finally
                {
                    transaction.Dispose();
                }

                AssertThrows<DBreeze.Exceptions.DBreezeException>(
                    () => nested.Insert(new byte[] { 0x6F }, new byte[] { 1 }));
                nested.Dispose();
            },
            engine =>
            {
                using var transaction = engine.GetTransaction();
                using NestedTable nested = transaction.SelectTable(table, parent, 0);
                AssertSequenceEqual(new byte[] { 1, 9, 3 }, nested.Select<byte[], byte[]>(key1).Value,
                    "Repeated commit value.");
                Assert(!nested.Select<byte[], byte[]>(key2).Exists, "Old ChangeKey source remained visible.");
                AssertSequenceEqual(new byte[] { 20 }, nested.Select<byte[], byte[]>(renamedKey).Value,
                    "Repeated commit renamed value.");
                AssertSequenceEqual(new byte[] { 41 }, nested.Select<byte[], byte[]>(finalKey).Value,
                    "Mutation after rollback was not committed.");
                Assert(!nested.Select<byte[], byte[]>(removableKey).Exists,
                    "Committed same-handle removal was lost after reopen.");
                AssertSequenceEqual(new byte[] { 60 }, nested.Select<byte[], byte[]>(secondHandleKey).Value,
                    "Early-disposed sibling-handle mutation was lost after reopen.");
                Assert(!nested.Select<byte[], byte[]>(crossThreadKey).Exists,
                    "Rejected cross-thread mutation became visible.");
                AssertSequenceEqual(new byte[] { 7, 8, 9 }, nested.SelectDataBlock(dataBlockPointer),
                    "Repeated commit data block.");
            });
    }

    private static void RunRecursiveNestedCommitCycles(bool storageOnDisk)
    {
        const string table = "nested-repeated-recursive";
        byte[] parent = { 0x20 };
        byte[] level1Key = { 0x21 };
        byte[] level2Key = { 0x22 };
        byte[] level3Key = { 0x23 };
        byte[] firstLeaf = { 0x31 };
        byte[] secondLeaf = { 0x32 };

        RunStorageScenario(
            nameof(RunRecursiveNestedCommitCycles) + (storageOnDisk ? "-disk" : "-memory"),
            storageOnDisk,
            engine =>
            {
                using var transaction = engine.GetTransaction();
                using NestedTable level0 = transaction.InsertTable(table, parent, 0);
                using NestedTable level1 = level0.GetTable(level1Key, 0);
                using NestedTable level2 = level1.GetTable(level2Key, 0);
                using NestedTable level3 = level2.GetTable(level3Key, 0);

                level3.Insert(firstLeaf, new byte[] { 51 });
                transaction.Commit();
                level3.Insert(secondLeaf, new byte[] { 52 });
                transaction.Commit();
            },
            engine =>
            {
                using var transaction = engine.GetTransaction();
                using NestedTable level0 = transaction.SelectTable(table, parent, 0);
                using NestedTable level1 = level0.GetTable(level1Key, 0);
                using NestedTable level2 = level1.GetTable(level2Key, 0);
                using NestedTable level3 = level2.GetTable(level3Key, 0);
                AssertSequenceEqual(new byte[] { 51 }, level3.Select<byte[], byte[]>(firstLeaf).Value,
                    "Recursive first commit cycle.");
                AssertSequenceEqual(new byte[] { 52 }, level3.Select<byte[], byte[]>(secondLeaf).Value,
                    "Recursive same-handle second commit cycle.");
            });
    }

    private static void RunMultiTableNestedCommitCycles()
    {
        const string nestedTableName = "nested-repeated-transactional";
        const string secondTableName = "nested-repeated-transactional-peer";
        byte[] parent = { 0x40 };

        RunStorageScenario(
            nameof(RunMultiTableNestedCommitCycles),
            storageOnDisk: true,
            engine =>
            {
                using var transaction = engine.GetTransaction();
                transaction.SynchronizeTables(nestedTableName, secondTableName);
                using NestedTable nested = transaction.InsertTable(nestedTableName, parent, 0);
                nested.Insert(new byte[] { 1 }, new byte[] { 11 });
                transaction.Insert(secondTableName, 1, 101);
                transaction.Commit();

                nested.Insert(new byte[] { 2 }, new byte[] { 22 });
                transaction.Insert(secondTableName, 2, 202);
                transaction.Commit();
            },
            engine =>
            {
                using var transaction = engine.GetTransaction();
                using NestedTable nested = transaction.SelectTable(nestedTableName, parent, 0);
                AssertSequenceEqual(new byte[] { 11 }, nested.Select<byte[], byte[]>(new byte[] { 1 }).Value,
                    "Transactional first nested commit cycle.");
                AssertSequenceEqual(new byte[] { 22 }, nested.Select<byte[], byte[]>(new byte[] { 2 }).Value,
                    "Transactional second nested commit cycle.");
                AssertEqual(101, transaction.Select<int, int>(secondTableName, 1).Value,
                    "Transactional peer first commit cycle.");
                AssertEqual(202, transaction.Select<int, int>(secondTableName, 2).Value,
                    "Transactional peer second commit cycle.");
            });
    }

    private static void RunDirectLTrieRepeatedCommitCycles()
    {
        string folder = Path.Combine(
            DatabaseTestRoot, nameof(RunDirectLTrieRepeatedCommitCycles), Guid.NewGuid().ToString("N"));
        string tablePath = Path.Combine(folder, "1");
        byte[] parent = { 0x61 };
        byte[] firstKey = { 0x62 };
        byte[] secondKey = { 0x63 };
        byte[] rolledBackKey = { 0x64 };

        DBreezeConfiguration configuration = null;
        LTrie trie = null;
        try
        {
            Directory.CreateDirectory(folder);
            configuration = new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.DISK };
            trie = new LTrie(new StorageLayer(tablePath, new TrieSettings(), configuration));

            LTrieRow row = trie.GetKey(parent, false, true);
            using NestedTable nested = trie.GetTable(row, ref parent, 0, trie, true, false);
            nested.Insert(firstKey, new byte[] { 71 });
            trie.Commit();
            nested.Insert(rolledBackKey, new byte[] { 73 });
            trie.RollBack();
            Assert(!nested.Select<byte[], byte[]>(rolledBackKey).Exists,
                "Direct LTrie rollback retained a same-handle mutation.");
            nested.Insert(secondKey, new byte[] { 72 });
            trie.Commit();
            nested.Dispose();

            trie.Dispose();
            configuration.Dispose();
            trie = null;
            configuration = null;

            configuration = new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.DISK };
            trie = new LTrie(new StorageLayer(tablePath, new TrieSettings(), configuration));
            row = trie.GetKey(parent, false, true);
            using NestedTable reopened = trie.GetTable(row, ref parent, 0, trie, false, true);
            AssertSequenceEqual(new byte[] { 71 }, reopened.Select<byte[], byte[]>(firstKey).Value,
                "Direct LTrie first commit cycle.");
            AssertSequenceEqual(new byte[] { 72 }, reopened.Select<byte[], byte[]>(secondKey).Value,
                "Direct LTrie same-handle second commit cycle.");
            Assert(!reopened.Select<byte[], byte[]>(rolledBackKey).Exists,
                "Direct LTrie rollback became visible after reopen.");
        }
        finally
        {
            if (trie != null)
                trie.Dispose();
            if (configuration != null)
                configuration.Dispose();
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    private static void RunStorageScenario(
        string name,
        bool storageOnDisk,
        Action<DBreezeEngine> arrangeAndAct,
        Action<DBreezeEngine> verify)
    {
        string folder = storageOnDisk
            ? Path.Combine(DatabaseTestRoot, name, Guid.NewGuid().ToString("N"))
            : null;
        DBreezeEngine engine = storageOnDisk ? new DBreezeEngine(folder) : CreateMemoryEngine();
        try
        {
            arrangeAndAct(engine);
            verify(engine);

            if (storageOnDisk)
            {
                engine.Dispose();
                engine = new DBreezeEngine(folder);
                verify(engine);
            }
        }
        finally
        {
            engine?.Dispose();
            if (folder != null && Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    private static void RunReadOnlyPointLookups(bool storageOnDisk)
    {
        const string table = "readonly-point-lookups";
        string folder = storageOnDisk
            ? Path.Combine(DatabaseTestRoot, nameof(ReadOnlyPointLookupsPreserveGenerationMapsAndFiles),
                Guid.NewGuid().ToString("N"))
            : null;
        byte[][] existingKeys =
        {
            new byte[] { 0x10, 0x10, 0x01 },
            new byte[] { 0x10, 0xF0, 0x02 },
            new byte[] { 0x40, 0x10, 0x03 },
            new byte[] { 0x80, 0x80, 0x04 },
            new byte[] { 0xF0, 0x10, 0x05 },
        };
        byte[][] missingKeys =
        {
            new byte[] { 0x00 },
            new byte[] { 0x10, 0x80 },
            new byte[] { 0x60, 0x01 },
            new byte[] { 0xC0, 0x01 },
            new byte[] { 0xFF, 0xFF },
        };
        byte[] nestedParent = { 0x70, 0x70, 0x70 };
        byte[][] nestedKeys =
        {
            new byte[] { 0x11, 0x01 },
            new byte[] { 0x55, 0x02 },
            new byte[] { 0x99, 0x03 },
            new byte[] { 0xDD, 0x04 },
        };
        byte[][] nestedMissingKeys =
        {
            new byte[] { 0x01 },
            new byte[] { 0x33, 0x01 },
            new byte[] { 0x77, 0x01 },
            new byte[] { 0xBB, 0x01 },
            new byte[] { 0xFF },
        };

        DBreezeEngine engine = storageOnDisk ? new DBreezeEngine(folder) : CreateMemoryEngine();
        try
        {
            using (var transaction = engine.GetTransaction())
            {
                foreach (byte[] key in existingKeys)
                    transaction.Insert(table, key, ValueFor(key));
                transaction.Insert(table, nestedParent, ValueFor(nestedParent));

                using NestedTable nested = transaction.InsertTable(table, nestedParent, 0);
                foreach (byte[] key in nestedKeys)
                    nested.Insert(key, ValueFor(key));
                transaction.Commit();
            }

            Dictionary<string, string> inventoryBefore = null;
            if (storageOnDisk)
            {
                engine.Dispose();
                engine = null;
                inventoryBefore = CaptureFileInventory(folder);
                engine = new DBreezeEngine(folder);
            }

            VerifyReadOnlyPointLookups(
                engine, table, existingKeys, missingKeys, nestedParent, nestedKeys, nestedMissingKeys);
            if (storageOnDisk)
            {
                engine.Dispose();
                engine = null;
                AssertFileInventoryEqual(inventoryBefore, CaptureFileInventory(folder));
                engine = new DBreezeEngine(folder);
                VerifyReadOnlyPointLookups(
                    engine, table, existingKeys, missingKeys, nestedParent, nestedKeys, nestedMissingKeys);
            }
        }
        finally
        {
            engine?.Dispose();
            if (folder != null && Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    private static void VerifyReadOnlyPointLookups(
        DBreezeEngine engine,
        string table,
        byte[][] existingKeys,
        byte[][] missingKeys,
        byte[] nestedParent,
        byte[][] nestedKeys,
        byte[][] nestedMissingKeys)
    {
        const int repetitions = 32;
        long expectedPerRepetition = existingKeys.Sum(static key => ValueFor(key).Length)
            + missingKeys.Length
            + nestedKeys.Sum(static key => ValueFor(key).Length)
            + nestedMissingKeys.Length;

        foreach (bool lazyLoading in new[] { true, false })
        {
            using var transaction = engine.GetTransaction();
            transaction.ValuesLazyLoadingIsOn = lazyLoading;
            using NestedTable nested = transaction.SelectTable(table, nestedParent, 0);
            nested.ValuesLazyLoadingIsOn = lazyLoading;
            long checksum = 0;

            for (int repetition = 0; repetition < repetitions; repetition++)
            {
                for (int index = 0; index < existingKeys.Length; index++)
                {
                    byte[] existingKey = existingKeys[(index + repetition) % existingKeys.Length];
                    Row<byte[], byte[]> existing = transaction.Select<byte[], byte[]>(table, existingKey);
                    AssertSequenceEqual(ValueFor(existingKey), existing.Value,
                        $"Read-only existing row, lazy={lazyLoading}.");
                    checksum += existing.Value.Length;

                    byte[] missingKey = missingKeys[(missingKeys.Length - 1 - index + repetition)
                        % missingKeys.Length];
                    Row<byte[], byte[]> missing = transaction.Select<byte[], byte[]>(table, missingKey);
                    Assert(!missing.Exists, $"Read-only missing row exists, lazy={lazyLoading}.");
                    checksum++;
                }

                for (int index = 0; index < nestedKeys.Length; index++)
                {
                    byte[] existingKey = nestedKeys[(index + repetition) % nestedKeys.Length];
                    Row<byte[], byte[]> existing = nested.Select<byte[], byte[]>(existingKey);
                    AssertSequenceEqual(ValueFor(existingKey), existing.Value,
                        $"Nested read-only existing row, lazy={lazyLoading}.");
                    checksum += existing.Value.Length;
                }

                for (int index = 0; index < nestedMissingKeys.Length; index++)
                {
                    byte[] missingKey = nestedMissingKeys[(index + repetition) % nestedMissingKeys.Length];
                    Assert(!nested.Select<byte[], byte[]>(missingKey).Exists,
                        $"Nested read-only missing row exists, lazy={lazyLoading}.");
                    checksum++;
                }
            }

            AssertEqual(expectedPerRepetition * repetitions, checksum,
                $"Read-only point lookup checksum, lazy={lazyLoading}.");
            AssertEqual((ulong)(existingKeys.Length + 1), transaction.Count(table),
                $"Read-only point lookup row count, lazy={lazyLoading}.");
        }
    }

    private static Dictionary<string, string> CaptureFileInventory(string folder)
    {
        var inventory = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            string relativePath = Path.GetRelativePath(folder, path);
            inventory.Add(relativePath,
                stream.Length + ":" + Convert.ToHexString(SHA256.HashData(stream)));
        }
        return inventory;
    }

    private static void AssertFileInventoryEqual(
        Dictionary<string, string> expected, Dictionary<string, string> actual)
    {
        AssertEqual(expected.Count, actual.Count, "Read-only file inventory count.");
        foreach (KeyValuePair<string, string> file in expected)
        {
            Assert(actual.TryGetValue(file.Key, out string actualSignature),
                "Read-only lookup removed file: " + file.Key);
            AssertEqual(file.Value, actualSignature,
                "Read-only lookup changed file: " + file.Key);
        }
    }

    private static void RunEarlyDisposedNestedTables(bool storageOnDisk)
    {
        const string table = "nested-early-dispose";
        byte[] parent = { 0x10 };
        byte[] renamedParent = { 0x11 };
        byte[] recursiveParent = { 0x20 };
        byte[] removedParent = { 0x30 };
        byte[] replacementParent = { 0x40 };
        byte[] key1 = { 1 };
        byte[] key2 = { 2 };
        byte[] key3 = { 3 };
        byte[] key4 = { 4 };

        RunStorageScenario(
            nameof(EarlyDisposedNestedTablesFollowMasterTransaction) + (storageOnDisk ? "-disk" : "-memory"),
            storageOnDisk,
            engine =>
            {
                using (var transaction = engine.GetTransaction())
                {
                    NestedTable nested = transaction.InsertTable(table, parent, 0);
                    nested.Insert(key1, new byte[] { 11 });
                    nested.Insert(key2, new byte[] { 22 });
                    nested.Dispose();
                    nested.Dispose();
                    nested.CloseTable();
                    transaction.Commit();
                }

                AssertNestedValue(engine, table, parent, key1, new byte[] { 11 },
                    "Initial early-disposed insert.");

                using (var transaction = engine.GetTransaction())
                {
                    NestedTable first = transaction.InsertTable(table, parent, 0);
                    NestedTable second = transaction.InsertTable(table, parent, 0);
                    first.Insert(key1, new byte[] { 12 });
                    first.RemoveKey(key2);
                    first.Dispose();
                    second.Insert(key3, new byte[] { 33 });
                    second.Dispose();

                    NestedTable reopened = transaction.InsertTable(table, parent, 0);
                    AssertSequenceEqual(new byte[] { 12 }, reopened.Select<byte[], byte[]>(key1).Value,
                        "Reopened nested table lost the dirty value.");
                    reopened.Insert(key4, new byte[] { 44 });
                    reopened.Dispose();
                    transaction.Commit();
                }

                using (var transaction = engine.GetTransaction())
                {
                    using NestedTable nested = transaction.SelectTable(table, parent, 0);
                    AssertSequenceEqual(new byte[] { 12 }, nested.Select<byte[], byte[]>(key1).Value,
                        "Updated nested value.");
                    Assert(!nested.Select<byte[], byte[]>(key2).Exists, "Removed nested value is visible.");
                    AssertSequenceEqual(new byte[] { 33 }, nested.Select<byte[], byte[]>(key3).Value,
                        "Second handle insert.");
                    AssertSequenceEqual(new byte[] { 44 }, nested.Select<byte[], byte[]>(key4).Value,
                        "Reopened handle insert.");
                }

                using (var readerTransaction = engine.GetTransaction())
                using (NestedTable reader = readerTransaction.SelectTable(table, parent, 0))
                {
                    AssertSequenceEqual(new byte[] { 12 }, reader.Select<byte[], byte[]>(key1).Value,
                        "Committed reader initial value.");

                    // Independent transactions belong to different threads, including read/write tests.
                    using var writeReady = new ManualResetEventSlim();
                    using var allowCommit = new ManualResetEventSlim();
                    Task write = Task.Factory.StartNew(() =>
                    {
                        using var writerTransaction = engine.GetTransaction();
                        NestedTable writer = writerTransaction.InsertTable(table, parent, 0);
                        writer.Insert(key1, new byte[] { 13 });
                        writer.Dispose();
                        writeReady.Set();
                        Assert(allowCommit.Wait(TimeSpan.FromSeconds(10)), "Reader did not release the writer.");
                        writerTransaction.Commit();
                    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    try
                    {
                        Assert(writeReady.Wait(TimeSpan.FromSeconds(5)), "Writer did not prepare its uncommitted view.");
                        AssertSequenceEqual(new byte[] { 12 },
                            reader.Select<byte[], byte[]>(key1, true).Value,
                            "Committed reader observed the uncommitted writer view.");
                    }
                    finally { allowCommit.Set(); }
                    Assert(write.Wait(TimeSpan.FromSeconds(10)), "Writer did not complete.");

                    AssertSequenceEqual(new byte[] { 13 },
                        reader.Select<byte[], byte[]>(key1, true).Value,
                        "Reader handle did not advance after writer commit.");
                }

                AssertNestedValue(engine, table, parent, key1, new byte[] { 13 },
                    "Writer value after committed reader release.");

                using (var transaction = engine.GetTransaction())
                {
                    NestedTable nested = transaction.InsertTable(table, parent, 0);
                    nested.Insert(new byte[] { 5 }, new byte[] { 55 });
                    nested.Dispose();
                    transaction.ChangeKey(table, parent, renamedParent);
                    transaction.Commit();
                }

                using (var transaction = engine.GetTransaction())
                {
                    Assert(!transaction.Select<byte[], byte[]>(table, parent).Exists,
                        "Old parent key remained after ChangeKey.");
                    using NestedTable nested = transaction.SelectTable(table, renamedParent, 0);
                    AssertSequenceEqual(new byte[] { 55 }, nested.Select<byte[], byte[]>(new byte[] { 5 }).Value,
                        "Deferred nested state was lost across ChangeKey.");
                }

                using (var transaction = engine.GetTransaction())
                {
                    NestedTable nested = transaction.InsertTable(table, renamedParent, 0);
                    nested.Insert(key1, new byte[] { 99 });
                    nested.Insert(new byte[] { 6 }, new byte[] { 66 });
                    nested.Dispose();
                    transaction.Rollback();
                }

                AssertNestedValue(engine, table, renamedParent, key1, new byte[] { 13 },
                    "Explicit rollback of an early-disposed table.");

                using (var transaction = engine.GetTransaction())
                {
                    NestedTable nested = transaction.InsertTable(table, renamedParent, 0);
                    nested.Insert(key1, new byte[] { 98 });
                    nested.Insert(new byte[] { 7 }, new byte[] { 77 });
                    nested.Dispose();
                }

                AssertNestedValue(engine, table, renamedParent, key1, new byte[] { 13 },
                    "Implicit rollback of an early-disposed table.");

                using (var transaction = engine.GetTransaction())
                {
                    NestedTable parentTable = transaction.InsertTable(table, recursiveParent, 0);
                    parentTable.Insert(key1, new byte[] { 1 });
                    NestedTable childTable = parentTable.GetTable(key1, 3);
                    childTable.Insert(key2, new byte[] { 2 });

                    // Deliberately close the parent handle first. The internal trie remains owned
                    // by the master coordinator until the recursive child has been committed.
                    parentTable.Dispose();
                    childTable.Dispose();
                    transaction.Commit();
                }

                using (var transaction = engine.GetTransaction())
                {
                    using NestedTable parentTable = transaction.SelectTable(table, recursiveParent, 0);
                    using NestedTable childTable = parentTable.GetTable(key1, 3);
                    AssertSequenceEqual(new byte[] { 2 }, childTable.Select<byte[], byte[]>(key2).Value,
                        "Recursive early-disposed nested value.");
                }

                using (var transaction = engine.GetTransaction())
                {
                    NestedTable nested = transaction.InsertTable(table, removedParent, 0);
                    nested.Insert(key1, new byte[] { 1 });
                    nested.Dispose();
                    transaction.RemoveKey(table, removedParent);
                    transaction.Commit();
                }

                using (var transaction = engine.GetTransaction())
                {
                    Assert(!transaction.Select<byte[], byte[]>(table, removedParent).Exists,
                        "Removed parent was resurrected by deferred nested cleanup.");
                }

                using (var transaction = engine.GetTransaction())
                {
                    NestedTable discarded = transaction.InsertTable(table, renamedParent, 0);
                    discarded.Insert(new byte[] { 8 }, new byte[] { 88 });

                    transaction.RemoveAllKeys(table, true);
                    discarded.Dispose();
                    discarded.Dispose();

                    NestedTable replacement = transaction.InsertTable(table, replacementParent, 0);
                    replacement.Insert(key1, new byte[] { 101 });
                    replacement.Dispose();
                    transaction.Commit();
                }
            },
            engine =>
            {
                using var transaction = engine.GetTransaction();
                AssertEqual(1UL, transaction.Count(table), "Row count after recreate with deferred tables.");
                using NestedTable nested = transaction.SelectTable(table, replacementParent, 0);
                AssertSequenceEqual(new byte[] { 101 }, nested.Select<byte[], byte[]>(key1).Value,
                    "Replacement nested table after recreate.");
            });
    }

    private static void RunDirectLTrieEarlyDispose()
    {
        string folder = Path.Combine(
            DatabaseTestRoot, nameof(RunDirectLTrieEarlyDispose), Guid.NewGuid().ToString("N"));
        string tablePath = Path.Combine(folder, "1");
        byte[] parent = { 0x51 };
        byte[] child = { 0x52 };
        byte[] committedValue = { 0x53 };

        DBreezeConfiguration configuration = null;
        LTrie trie = null;
        try
        {
            Directory.CreateDirectory(folder);
            configuration = new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.DISK };
            trie = new LTrie(new StorageLayer(tablePath, new TrieSettings(), configuration));

            LTrieRow row = trie.GetKey(parent, false, true);
            NestedTable nested = trie.GetTable(row, ref parent, 0, trie, true, false);
            nested.Insert(child, committedValue);
            nested.Dispose();
            trie.SingleCommit();

            trie.Dispose();
            configuration.Dispose();
            trie = null;
            configuration = null;

            configuration = new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.DISK };
            trie = new LTrie(new StorageLayer(tablePath, new TrieSettings(), configuration));
            row = trie.GetKey(parent, false, true);
            using (NestedTable reopened = trie.GetTable(row, ref parent, 0, trie, false, true))
            {
                AssertSequenceEqual(committedValue, reopened.Select<byte[], byte[]>(child).Value,
                    "Direct LTrie commit lost an early-disposed nested value.");
            }

            row = trie.GetKey(parent, false, true);
            nested = trie.GetTable(row, ref parent, 0, trie, true, false);
            nested.Insert(child, new byte[] { 0x99 });
            nested.Dispose();
            trie.SingleRollback();

            row = trie.GetKey(parent, false, true);
            using NestedTable rolledBack = trie.GetTable(row, ref parent, 0, trie, false, true);
            AssertSequenceEqual(committedValue, rolledBack.Select<byte[], byte[]>(child).Value,
                "Direct LTrie rollback retained an early-disposed mutation.");
        }
        finally
        {
            if (trie != null)
                trie.Dispose();
            if (configuration != null)
                configuration.Dispose();
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    private static void AssertNestedValue(
        DBreezeEngine engine, string table, byte[] parent, byte[] key, byte[] expected, string message)
    {
        using var transaction = engine.GetTransaction();
        using NestedTable nested = transaction.SelectTable(table, parent, 0);
        AssertSequenceEqual(expected, nested.Select<byte[], byte[]>(key).Value, message);
    }

    private static byte[] GeneratedKey(int value) =>
        new[] { (byte)0x40, (byte)(value >> 8), (byte)value, (byte)(value * 17), (byte)(255 - value) };

    private static byte[] GeneratedValue(int value) =>
        new[] { (byte)0xA5, (byte)(value >> 8), (byte)value };

    private static byte[] UpdatedGeneratedValue(int value) =>
        new[] { (byte)0xCC, (byte)(value >> 8), (byte)value, (byte)(value * 31) };

    private static void AssertEmptyTraversalContract()
    {
        const string table = "liana-contract-empty";
        byte[] pivot = { 1 };

        using var engine = CreateMemoryEngine();
        foreach (bool lazyLoading in new[] { true, false })
        {
            using var transaction = engine.GetTransaction();
            transaction.ValuesLazyLoadingIsOn = lazyLoading;

            AssertRows(Array.Empty<byte[]>(), transaction.SelectForward<byte[], byte[]>(table), "Empty Forward.");
            AssertRows(Array.Empty<byte[]>(), transaction.SelectBackward<byte[], byte[]>(table), "Empty Backward.");
            AssertRows(Array.Empty<byte[]>(),
                transaction.SelectForwardStartFrom<byte[], byte[]>(table, pivot, true), "Empty ForwardStartFrom.");
            AssertRows(Array.Empty<byte[]>(),
                transaction.SelectBackwardStartFrom<byte[], byte[]>(table, pivot, true), "Empty BackwardStartFrom.");
            AssertRows(Array.Empty<byte[]>(),
                transaction.SelectForwardFromTo<byte[], byte[]>(table, pivot, true, pivot, true),
                "Empty ForwardFromTo.");
            AssertRows(Array.Empty<byte[]>(),
                transaction.SelectBackwardFromTo<byte[], byte[]>(table, pivot, true, pivot, true),
                "Empty BackwardFromTo.");
            AssertRows(Array.Empty<byte[]>(),
                transaction.SelectForwardSkip<byte[], byte[]>(table, 1), "Empty ForwardSkip.");
            AssertRows(Array.Empty<byte[]>(),
                transaction.SelectBackwardSkip<byte[], byte[]>(table, 1), "Empty BackwardSkip.");
            AssertRows(Array.Empty<byte[]>(),
                transaction.SelectForwardSkipFrom<byte[], byte[]>(table, pivot, 1), "Empty ForwardSkipFrom.");
            AssertRows(Array.Empty<byte[]>(),
                transaction.SelectBackwardSkipFrom<byte[], byte[]>(table, pivot, 1), "Empty BackwardSkipFrom.");
            AssertRows(Array.Empty<byte[]>(),
                transaction.SelectForwardStartsWith<byte[], byte[]>(table, pivot), "Empty ForwardStartsWith.");
            AssertRows(Array.Empty<byte[]>(),
                transaction.SelectBackwardStartsWith<byte[], byte[]>(table, pivot), "Empty BackwardStartsWith.");
            AssertRows(Array.Empty<byte[]>(),
                transaction.SelectForwardStartsWithClosestToPrefix<byte[], byte[]>(table, pivot),
                "Empty ForwardClosestPrefix.");
            AssertRows(Array.Empty<byte[]>(),
                transaction.SelectBackwardStartsWithClosestToPrefix<byte[], byte[]>(table, pivot),
                "Empty BackwardClosestPrefix.");
            Assert(!transaction.Min<byte[], byte[]>(table).Exists, "Empty Min exists.");
            Assert(!transaction.Max<byte[], byte[]>(table).Exists, "Empty Max exists.");
        }
    }

    private static void RunRemoveAllWithFileRecreation(bool storageOnDisk)
    {
        string folder = storageOnDisk
            ? Path.Combine(DatabaseTestRoot, nameof(RemoveAllWithFileRecreationKeepsTableReusable), Guid.NewGuid().ToString("N"))
            : null;

        DBreezeEngine engine = storageOnDisk
            ? new DBreezeEngine(folder)
            : CreateMemoryEngine();

        try
        {
            byte[] oldParent = { 1 };
            byte[] newValueKey = { 2 };
            byte[] newParent = { 3 };
            byte[] childKey = { 4 };
            byte[] childValue = { 5 };

            using (var transaction = engine.GetTransaction())
            {
                transaction.Insert(RecreateTable, oldParent, new byte[] { 10 });
                using var nested = transaction.InsertTable(RecreateTable, oldParent, 0);
                nested.Insert(new byte[] { 11 }, new byte[] { 12 });
                transaction.Commit();
            }

            using (var transaction = engine.GetTransaction())
            {
                transaction.RemoveAllKeys(RecreateTable, true);
                transaction.Insert(RecreateTable, newValueKey, new byte[] { 20 });
                transaction.Insert(RecreateTable, newParent, new byte[] { 30 });
                using var nested = transaction.InsertTable(RecreateTable, newParent, 0);
                nested.Insert(childKey, childValue);
                transaction.Commit();
            }

            using (var transaction = engine.GetTransaction())
            {
                Assert(!transaction.Select<byte[], byte[]>(RecreateTable, oldParent).Exists,
                    "RemoveAll(true) left the old parent row visible.");
                AssertSequenceEqual(new byte[] { 20 },
                    transaction.Select<byte[], byte[]>(RecreateTable, newValueKey).Value,
                    "Value inserted after RemoveAll(true).");
                using var nested = transaction.SelectTable(RecreateTable, newParent, 0);
                AssertSequenceEqual(childValue, nested.Select<byte[], byte[]>(childKey).Value,
                    "Nested value inserted after RemoveAll(true).");
            }

            for (int cycle = 0; cycle < 3; cycle++)
            {
                using (var transaction = engine.GetTransaction())
                {
                    transaction.RemoveAllKeys(RecreateTable, true);
                    transaction.Commit();
                }

                using (var transaction = engine.GetTransaction())
                {
                    AssertEqual(0UL, transaction.Count(RecreateTable),
                        $"Count after RemoveAll(true), cycle {cycle}.");
                    transaction.Insert(RecreateTable, cycle, cycle * 10);
                    transaction.Commit();
                }
            }

            using (var transaction = engine.GetTransaction())
            {
                AssertEqual(1UL, transaction.Count(RecreateTable), "Count after repeated recreation.");
                AssertEqual(20, transaction.Select<int, int>(RecreateTable, 2).Value,
                    "Value after repeated recreation.");
            }

            engine.Dispose();
            engine.Dispose();
        }
        finally
        {
            engine.Dispose();
            if (folder != null && Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    private static DBreezeEngine CreateMemoryEngine() => new(new DBreezeConfiguration
    {
        Storage = DBreezeConfiguration.eStorage.MEMORY,
        NotifyAhead_WhenWriteTablePossibleDeadlock = false,
    });

    private static bool InForwardRange(
        byte[] key, byte[] start, bool includeStart, byte[] stop, bool includeStop)
    {
        int startComparison = Compare(key, start);
        int stopComparison = Compare(key, stop);
        return (startComparison > 0 || includeStart && startComparison == 0)
            && (stopComparison < 0 || includeStop && stopComparison == 0);
    }

    private static bool InBackwardRange(
        byte[] key, byte[] start, bool includeStart, byte[] stop, bool includeStop)
    {
        int startComparison = Compare(key, start);
        int stopComparison = Compare(key, stop);
        return (startComparison < 0 || includeStart && startComparison == 0)
            && (stopComparison > 0 || includeStop && stopComparison == 0);
    }

    private static byte[] LongestExistingPrefix(IEnumerable<byte[]> keys, byte[] candidate)
    {
        for (int length = candidate.Length; length > 0; length--)
        {
            byte[] prefix = candidate.AsSpan(0, length).ToArray();
            if (keys.Any(key => StartsWith(key, prefix)))
                return prefix;
        }

        return Array.Empty<byte>();
    }

    private static bool StartsWith(byte[] value, byte[] prefix) =>
        value.Length >= prefix.Length && value.AsSpan(0, prefix.Length).SequenceEqual(prefix);

    private static int Compare(byte[] left, byte[] right) => left.AsSpan().SequenceCompareTo(right);

    private static byte[] ValueFor(byte[] key)
    {
        byte[] value = new byte[key.Length + 2];
        value[0] = (byte)key.Length;
        value[1] = 0xA5;
        for (int i = 0; i < key.Length; i++)
            value[i + 2] = key[key.Length - i - 1];
        return value;
    }

    private static void AssertRows(
        IEnumerable<byte[]> expectedKeys,
        IEnumerable<Row<byte[], byte[]>> actualRows,
        string message)
    {
        byte[][] expected = expectedKeys.ToArray();
        Row<byte[], byte[]>[] actual = actualRows.ToArray();
        AssertEqual(expected.Length, actual.Length, message + " count.");
        for (int i = 0; i < expected.Length; i++)
        {
            AssertSequenceEqual(expected[i], actual[i].Key, $"{message} key {i}.");
            AssertSequenceEqual(ValueFor(expected[i]), actual[i].Value, $"{message} value {i}.");
        }
    }

    private static void AssertRow(byte[] expectedKey, Row<byte[], byte[]> actual, string message)
    {
        Assert(actual.Exists, message + " row does not exist.");
        AssertSequenceEqual(expectedKey, actual.Key, message + " key.");
        AssertSequenceEqual(ValueFor(expectedKey), actual.Value, message + " value.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void AssertThrows<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{message} Expected: {expected}; actual: {actual}.");
    }

    private static void AssertSequenceEqual(byte[] expected, byte[] actual, string message)
    {
        if (expected == null || actual == null || !expected.AsSpan().SequenceEqual(actual))
            throw new InvalidOperationException($"{message} Expected: {Format(expected)}; actual: {Format(actual)}.");
    }

    private static void AssertNullableSequenceEqual(byte[] expected, byte[] actual, string message)
    {
        if (expected == null && actual == null)
            return;
        AssertSequenceEqual(expected, actual, message);
    }

    private static string Format(byte[] value) => value == null ? "<null>" : Convert.ToHexString(value);

    private static void CheckFullScanNodeOrder()
    {
        foreach (ushort width in new ushort[] { 4, 5, 6, 7, 8 })
        {
            using var config = new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY };
            var storage = new StorageLayer("1001", new TrieSettings { POINTER_LENGTH = width }, config);
            using var trie = new LTrie(storage);
            byte[][] keys = { Array.Empty<byte>(), new byte[] { 0 }, new byte[] { 128 }, new byte[] { 255 } };
            var links = new byte[keys.Length][];
            for (int i = keys.Length - 1; i >= 0; --i)
                links[i] = trie.Add(keys[i], new byte[] { (byte)(10 + i) });
            trie.Commit();

            void Check()
            {
                foreach (bool cached in new[] { true, false })
                foreach (bool lazy in new[] { true, false })
                {
                    // Advance past every link before reading any values.
                    var rows = trie.IterateForward(cached, lazy).ToArray();
                    Assert(rows.Length == keys.Length, "Full scan lost a prefix or returned a reserved slot.");
                    for (int i = 0; i < keys.Length; i++)
                    {
                        AssertSequenceEqual(keys[i], rows[i].Key, "Full scan changed key order.");
                        AssertSequenceEqual(links[i], rows[i].LinkToValue, "Full scan reused a pointer.");
                        AssertSequenceEqual(new byte[] { (byte)(10 + i) }, rows[i].GetFullValue(cached),
                            "Full scan lost a value after advancing.");
                    }
                }
            }

            Check();
            // The on-disk order is not a precondition. Swap two complete links
            // in the isolated MEMORY image, without changing their destinations.
            byte[] root = new LTrieRootNode(trie).LinkToZeroNode;
            int start = 2 + width, stride = width + 2;
            byte[] data = storage.Table_Read(false, root, start + 3 * stride);
            Assert(data.Length == start + 3 * stride && data[start] == 0 &&
                data[start + stride] == 128 && data[start + 2 * stride] == 255, "Unexpected test node.");
            for (int j = 0; j < stride; j++)
                (data[start + j], data[start + 2 * stride + j]) = (data[start + 2 * stride + j], data[start + j]);
            storage.Table_WriteByOffset(root, data);
            storage.Commit();
            Check();
        }
    }

    private sealed class LexicographicByteComparer : IComparer<byte[]>
    {
        public int Compare(byte[] x, byte[] y)
        {
            if (ReferenceEquals(x, y))
                return 0;
            if (x == null)
                return -1;
            if (y == null)
                return 1;
            return x.AsSpan().SequenceCompareTo(y);
        }
    }
}
