---
type: report
title: DBreeze 1.149 candidate · memory budget, point reads and WABI
description: How the .NET candidate shares its mapping budget, admits concurrent readers and reuses a validated text index block, with measurements against 1.148 and Rust.
sources:
  - id: principles
    resource: "engine-principles.md"
  - id: local-file
    resource: "../../../DBreeze.Net8/Storage/FSR.cs"
  - id: quota
    resource: "../../../DBreeze.Net8/Storage/CommittedReadDiagnostics.cs"
  - id: record-probes
    resource: "../../../DBreeze.Net8/LianaTrie/LTrieWriteCache.cs"
  - id: queries
    resource: "../../../DBreeze/TextSearch/TextSearchTable.cs"
  - id: blocks
    resource: "../../../DBreeze.Net8/TextSearch/TextSearchHandler.cs"
  - id: writer-path
    resource: "../../../DBreeze.Net8/LianaTrie/LTrieRootNode.cs"
  - id: nested-maximum
    resource: "../../../DBreeze.Net8/LianaTrie/NestedTables/NestedTableInternal.Binding.cs"
  - id: document-id-tests
    resource: "../../../DBreeze.Net8.Tests/WabiDocumentIdTests.cs"
  - id: wabi-id-report
    resource: "../../Audit/DBreeze_1.149_wabi_ids.md"
  - id: lifetime
    resource: "../../../DBreeze.Net8/Transactions/Transaction.cs"
  - id: mapped-tests
    resource: "../../../DBreeze.Net8.Tests/ReadViewBudgetTests.cs"
  - id: consistency
    resource: "../../../DBreeze.Net8.Tests/LazyReadCommitTests.cs"
  - id: text-tests
    resource: "../../../DBreeze.Net8.Tests/WabiFrameTests.cs"
  - id: comparison
    resource: "../../Audit/DBreeze_1.149_vs_Rust.md"
  - id: large-files
    resource: "../../Audit/DBreeze_1.149_large_tables.md"
  - id: storage-tests
    resource: "../../../DBreeze.Net8.Tests/StorageRegressionTests.cs"
  - id: controls
    resource: "../../Audit/DBreeze_1.149_controls.csv"
---

# Read performance and WABI in the 1.149 candidate

The [comparison with DBreezeRust](../../Audit/DBreeze_1.149_vs_Rust.html) uses the unsigned .NET 8 build of 1.149.2026.1226 (version supplied at build time). The release control is the net8.0 DLL from DBreeze 1.148.2026.1225 on NuGet. The [control measurements](../../Audit/DBreeze_1.149_controls.csv) include the loaded assembly hashes. The public API, record format, recovery markers and order of durable flushes are unchanged.

## Mapping budget

The [revised 1.149 build](../../Audit/DBreeze_1.149_large_tables.md) removes the automatic fraction of system memory and the 64 GiB eligibility cutoff. On a supported 64-bit platform the default upper bound is **256 GiB of logical mapped coverage per DBreezeConfiguration**, shared by its open tables. Two independent configurations can each reach this limit. No process-wide or machine-wide cap is applied automatically.

A table receives the prefix that fits in the remaining budget. If other tables reserve 200 GiB, a 100 GiB table can receive the first 56 GiB. A read that crosses the end of the grant or starts beyond it uses the regular file path. The file and its contents are unaffected. A table denied all space can retry when a reservation is returned. A partial grant keeps its extent until invalidation or closure.

For local user tables larger than 1 GiB, the first 256 internal probes that would request a view use ordinary reads after opening or invalidation. One public lookup can trigger several probes. This avoids repeating expensive mapping setup for isolated reads between commits. A sustained workload can still map the full permitted prefix.

The first view covers at most 1 GiB. Further aligned views are opened on first access, including reads spanning a boundary. The prefix counts against the budget immediately, even when only some of its views have been created. The mapped-byte diagnostic counts the capacities of actual open views. View creation can fall back to ordinary reads. Closing an iterator does not release its table. Commit, rollback, invalidation and [table disposal](../../../DBreeze.Net8/Engine/Scheme.cs) release reservations through the existing storage lifecycle.

For a tighter limit across all configurations using one loaded DBreeze assembly, set the following **before creating the first engine**. This example allows 256 MiB.

```csharp
AppContext.SetData("DBreeze.MappedReadBudgetBytes", 256L * 1024 * 1024);
```

This optional limit is read once. Non-negative Int32 and Int64 values and invariant integer strings are accepted. A non-negative limit below one whole page, including zero, disables mapped reads. Omitted, negative or unrecognized values leave only the configuration cap. The shared budget charges whole pages at reservation time. It cannot raise an individual configuration above 256 GiB. A separate assembly load context has its own static budget.

These limits apply to file views. Total working set also includes managed buffers and other resident pages. The OS can reclaim clean file-backed pages. Reading a large portion of a file may still increase the working set considerably. Multiple tables and processes can put pressure on physical memory.

### Earlier benchmark build

The timing sections below and the [Rust comparison](../../Audit/DBreeze_1.149_vs_Rust.md) refer to the earlier candidate with the automatic one-eighth limit and the 64 GiB cutoff. See the [large-table measurements](../../Audit/DBreeze_1.149_large_tables.md) for the new build and exact binary hashes.

A release-created file of 278,056,050 bytes held one million shuffled Int64 keys and 256-byte values. Each fresh candidate process read and checked every key and value twice. The file hash remained unchanged. Times below are for the first scan. The default has two observations and each explicit cap has one. These are exploratory measurements.

| Mapping budget | Seconds | Working set after scan, MiB | Private bytes, MiB |
|---|---:|---:|---:|
| Default | 0.75 | 303.35 | 17.23 |
| 256 MiB | 0.86 | 294.16 | 17.23 |
| 128 MiB | 3.34 | 166.67 | 17.48 |
| 0 MiB | 5.83 | 38.10 | 16.73 |

A separate run held three 100,000-row tables open in three engines in the same process. With a shared 32 MiB cap, the first table received a full view, the second a partial view and the third no view. After the first table expired from the idle cache, the third acquired a full view. All returned rows matched. The test also ran with a zero cap.

## Scans and point reads

The shared read buffer serves adjacent records with directional read-ahead. For a sustained run in the same direction on a 64-bit user table of at least 64 KiB, a full 8 KiB window can grow to 32 KiB. Short scans retain the small initial buffer. A nested committed read can use the owning disk layer to fill its span after resolving the link through the nested root. For a 64-bit user table, misses that repeatedly reverse direction across distant windows build a score. A reversal adds two points, another jump in the same direction subtracts one and a nearby refill subtracts four. The score is capped at 28. At 16, a disjoint refill may use the mapped file. Short requests can bring in up to 320 bytes in one copy. Larger requests still respect the caller's span, the visible end of the file and the actual view length. Read cache invalidation resets this hint. The normal read path handles rollback overlays, prepared commits, missing views and unsupported mappings.

For short mapped point reads, the file publishes 16 independent gates. A reader takes one gate and checks publication again before copying. A writer withdraws the gates under the normal storage locks and drains active copies before modifying storage. A failed drain restores publication before releasing those locks. Keep storage lock acquisition and application callbacks out of the reader critical section. A deferred value takes the fast path only for a complete read of at most 4,096 bytes with a current epoch and valid storage identity. Otherwise it uses the original admission and header refresh path.

A thread-local hint selects a first probe of 111 or 288 bytes for eager point reads based on the last record size. It holds no bytes or table references. Short lazy key probes still request just the maximum header size plus the expected key length. Eager nested point queries can use the owning disk layer after the nested root resolves the address. Writer drafts still use writer visibility.

### Scans after reopening

Six alternating pairs of fresh processes read the same two databases with one warmup, a fresh engine for each measured pass and tiered compilation disabled. Sequential and shuffled describe physical insertion order. Values use 256 bytes with Int64 keys. The nested control uses 25,000 Int32 pairs. Each measured traversal checks the keys and all returned bytes. The OS file cache was not cleared.

| Insertion order and traversal | 1.148 ms | 1.149 ms | 1.149 / 1.148 throughput |
|---|---:|---:|---:|
| Ordered · forward | 42.51 | 37.24 | 1.14× |
| Ordered · backward | 50.32 | 41.41 | 1.22× |
| Ordered · nested | 6.53 | 6.12 | 1.07× |
| Ordered · lazy | 45.97 | 41.29 | 1.11× |
| Shuffled · forward | 529.84 | 69.67 | 7.61× |
| Shuffled · backward | 542.02 | 71.69 | 7.56× |
| Shuffled · nested | 62.06 | 10.88 | 5.70× |
| Shuffled · lazy | 539.94 | 75.68 | 7.13× |

### Random point reads

The release and candidate were measured in six pairs of fresh processes. Each worker held a separate transaction on one ordered table of 100,000 records, with a randomized permutation of keys and 256-byte values. Each pass split 100,000 requests evenly across the workers. The timing includes checking every returned value, except in the existence-only workload. Rates use the median elapsed time over three measured passes per process. Pass zero in the controls CSV denotes warmup. Allocation figures sum the worker threads.

| Workload | 1.148 queries/s | 1.149 queries/s | 1.149 / 1.148 | Bytes/query before / after |
|---|---:|---:|---:|---:|
| Select then Value · 1T | 466,335 | 471,104 | 1.01× | 512.0 / 512.0 |
| Select then Value · 4T | 1,135,734 | 1,681,230 | 1.48× | 512.0 / 512.0 |
| Select then Value · 8T | 1,305,069 | 2,359,080 | 1.81× | 512.0 / 512.0 |
| Eager Select · 1T | 484,708 | 517,170 | 1.07× | 544.0 / 544.0 |
| Eager Select · 4T | 1,121,276 | 1,998,817 | 1.78× | 544.0 / 544.0 |
| Eager Select · 8T | 1,316,015 | 3,213,342 | 2.44× | 544.0 / 544.0 |
| Exists · 1T | 1,017,567 | 965,379 | 0.95× | 232.0 / 232.0 |
| Exists · 4T | 2,258,445 | 3,489,878 | 1.55× | 232.0 / 232.0 |
| Exists · 8T | 2,471,852 | 4,522,943 | 1.83× | 232.0 / 232.0 |
| Select, 90% hits · 1T | 498,058 | 548,060 | 1.10× | 478.4 / 478.4 |
| Select, 90% hits · 4T | 1,218,609 | 2,015,457 | 1.65× | 478.4 / 478.4 |
| Select, 90% hits · 8T | 1,664,235 | 2,576,851 | 1.55× | 478.4 / 478.4 |

### Short transactions

The table below reports the median of six process medians in microseconds. The final column is the median relative change across paired processes. Each measurement includes the full transaction lifetime. Take reads the first rows of a shuffled table. Write updates existing rows and commits. Mixed reads and updates different keys in that table, then commits. Each process runs 1,000 repetitions for Take and 12 for each writing case. Disk flush time varies substantially, so small changes in the write cases are inconclusive.

| Operation | Rows | 1.148 µs | 1.149 µs | Paired time change |
|---|---:|---:|---:|---:|
| Take | 1 | 14.40 | 14.20 | -1.39% |
| Take | 10 | 44.05 | 13.20 | -70.14% |
| Take | 100 | 428.15 | 57.70 | -86.51% |
| Mixed | 1 | 12,722.38 | 12,793.30 | -0.41% |
| Mixed | 10 | 13,289.38 | 13,310.75 | +0.14% |
| Mixed | 100 | 18,315.60 | 18,269.45 | +0.45% |
| Write | 1 | 12,759.95 | 12,883.17 | +0.84% |
| Write | 10 | 13,240.25 | 13,042.62 | -1.17% |
| Write | 100 | 17,559.57 | 17,524.80 | -0.06% |

### Point read variability

The first series had substantial variation between processes, including in the release control. To check the result, the full six-pair experiment was repeated on the same fixtures, starting with the opposite engine. Both series are retained in the controls CSV. The table below reports the repeat only.

| Workload | 1.148 queries/s | 1.149 queries/s | 1.149 / 1.148 | Bytes/query before / after |
|---|---:|---:|---:|---:|
| Select then Value · 1T | 1,461,979 | 1,546,178 | 1.06× | 512.0 / 512.0 |
| Select then Value · 4T | 1,958,779 | 3,315,523 | 1.69× | 512.0 / 512.0 |
| Select then Value · 8T | 1,979,822 | 3,236,387 | 1.63× | 512.0 / 512.0 |
| Eager Select · 1T | 1,379,518 | 1,602,979 | 1.16× | 544.0 / 544.0 |
| Eager Select · 4T | 1,976,468 | 4,452,310 | 2.25× | 544.0 / 544.0 |
| Eager Select · 8T | 1,985,358 | 5,692,103 | 2.87× | 544.0 / 544.0 |
| Exists · 1T | 2,724,981 | 2,849,486 | 1.05× | 232.0 / 232.0 |
| Exists · 4T | 3,762,631 | 6,692,029 | 1.78× | 232.0 / 232.0 |
| Exists · 8T | 3,835,981 | 6,332,681 | 1.65× | 232.0 / 232.0 |
| Select, 90% hits · 1T | 1,535,584 | 1,693,575 | 1.10× | 478.4 / 478.4 |
| Select, 90% hits · 4T | 2,122,372 | 3,650,768 | 1.72× | 478.4 / 478.4 |
| Select, 90% hits · 8T | 2,203,505 | 3,561,653 | 1.62× | 478.4 / 478.4 |

### Diagnostic checks

In separate counter runs the 100,000-row ordered forward traversal used 4,309 process read operations in 1.148 and 1,966 in the candidate. With shuffled insertion the counts were 100,413 and 102 respectively. The candidate also made 100,323 mapped reads covering 32,681,345 bytes in the shuffled case. Process I/O counters include file-cache traffic and do not count mapped loads as ordinary reads. They do not measure physical device traffic.

The main comparisons disable tiered compilation for consistent warmup. With tiered compilation enabled, in two mixed-layout processes per build the first measured ordered forward scan took a median of 37.50 ms in 1.148 and 86.69 ms in the candidate. At passes five and six the medians were 37.07 and 33.25 ms. In an independent ordered-only run the first pass took 74.24 and 64.70 ms. The warm nested control varied by workload order as well. Short-lived processes can see different trade-offs. The warmup effect has not been isolated with a JIT trace.

## WABI document IDs

When adding a document, WABI looks up the external ID first. A new document needs the largest key in the internal-to-external ID table (nested slot 0 under byte key 2). The allocator keeps the existing checked increment. A replacement keeps its original ID.

For a writable handle on the modifying thread, [MaxDocumentId](../../../DBreeze.Net8/LianaTrie/NestedTables/NestedTableInternal.Binding.cs) validates the handle lifetime and write state. [TryGetRightmostInt32Key](../../../DBreeze.Net8/LianaTrie/LTrieRootNode.cs) requires a four-level active path and no detached branch cache. Each of the first three highest child labels must lead to the next active node. The last maximum must point to a leaf. The writer reads the stored key through its own storage view and accepts it only at the expected width. Otherwise the normal nested Max performs the lookup. The standard key converter decodes the Int32.

This avoids saving the generation map and walking down from the root for every successive new ID. There is no separate ID counter to restore after a rollback. A row count or the ID of the last inserted document cannot determine the maximum after changes to the nested table. Public Max, storage formats, commit ordering and the deferred queue protocol remain unchanged.

Run the [document ID tests](../../../DBreeze.Net8.Tests/WabiDocumentIdTests.cs) with `--wabi-document-ids` or the full test suite. See the [WABI measurements and file exchange tests](../../Audit/DBreeze_1.149_wabi_ids.md) for the updated binaries. The earlier comparison with Rust and large-table results retain their original binary identities.

## WABI queries

One transaction can retain the most recently admitted decoded bitmap block. The lookup checks the table, block number, encryption mode, encoded length and all compressed payload bytes read through the current nested table. For a previously padded block, the reader requests the header and expected payload together. If the bytes or length differ, it performs the normal full lookup and validates the new frame. Padding does not identify a version.

The decoder retains entries only within an estimated 2 MiB budget for the compressed payload, dictionary storage and slot arrays. Large blocks remain readable for the current query. Query dictionaries are read-only after publication. The writer has separate mutable state, and each WABI object copies its bitmap. Commit, rollback, table invalidation and transaction disposal clear the cached entry. No list of matching document IDs is cached.

The text control uses 10,000 documents. Each measured series runs 200 queries returning 100 document IDs each. Every ID and its position are checked. The first three cases use a single block. The last three use a separate fixture with 100 blocks. Six alternating process pairs each perform a warmup and two measured passes. A new transaction for each lookup prevents reuse between requests.

| Workload | 1.148 queries/s | 1.149 queries/s | 1.149 / 1.148 | Bytes/query before / after |
|---|---:|---:|---:|---:|
| Exact, one block | 1,275 | 14,516 | 11.39× | 2,005,953.8 / 56,859.8 |
| Substring, one block | 1,238 | 12,267 | 9.91× | 2,025,731.1 / 76,536.4 |
| Exact, new transaction | 1,231 | 1,656 | 1.34× | 2,007,926.8 / 1,993,967.5 |
| Same block of 100 | 3,317 | 18,388 | 5.54× | 55,948.0 / 38,953.9 |
| Alternate two blocks | 3,355 | 16,653 | 4.96× | 55,934.2 / 42,142.3 |
| Cycle through 100 blocks | 3,325 | 16,475 | 4.95× | 55,957.0 / 42,165.1 |

## Verification and limits

Both modern targets use the [shared build rules](../../../DBreeze.Net8/DBreeze.Modern.props). The modern WABI call in the shared query file is guarded by `DBREEZE_WABI_QUERY`. Other targets keep their existing branch. Release and instrumented test builds used the deployment compatibility symbols. The two Release builds produced 703 compiler warnings each and no errors. Both complete test runs finished with 302 PASS lines including groups. The separate budget processes covered zero and a two-page cap. The concurrency test ran eight readers through 2,235 passes during 40 commits and 40 rollbacks, then verified all 1,024 rows after reopening.

The 1.148 and candidate manifests matched on 1,357 public entries and 96 focused entries. The release audit covered eight correctness groups per .NET 8 build and 16 file, backup and journal steps. Each engine version read and updated the other's database. In five process interruption cases the instrumented 1.148 writer stopped at different persistence boundaries. The 1.149 candidate recovered the database, verified its contents and committed an edit. The original release verified the result. These tests do not simulate device-level power failure.

A separate file exchange used the same Rust library as the benchmark. Each engine created a database, the other verified and edited it, and the original engine verified the changes. Both directions covered 32,768 ordinary rows, 4,096 nested entries, rollback, and ordered WABI hits before and after extending the index from 2,000 to 2,100 documents.

Both full suites and all timing measurements ran on Windows x64. A self-contained Linux x64 build of the test host with the same instrumented .NET 8 engine passed 13 selected groups in Ubuntu 24.04 under WSL. These included zero and limited mapping budgets, reader gates, sequential read-ahead, direct reads, visibility, WABI and lazy reads across commits. macOS, Android and iOS were not exercised in this iteration. The benchmark uses a warm OS file cache and disables tiered compilation. Cold starts, memory pressure and application-specific table placement can change the results. The [engine principles](engine-principles.md) still apply to future changes.



## Earlier benchmark build identity

| Assembly | SHA-256 |
|---|---|
| Release control, net8.0 | `7FA760AD4C9290DE068EA7ECA26D48BF61A24A170C5908224147578BBC86F456` |
| 1.149 candidate, net8.0 | `682C31307CC9E93AE42A37320EBC1D85575EF949F2886658B82570334A0342FC` |
| 1.149 candidate, net11.0 | `34A365AA88D539E542E13BB7EC26B7A34E0513CFDF94D55495D35796155E32C4` |

The table identifies the binaries used for the earlier Rust comparison. The revised mapping build has the same version number and different hashes. No package was signed or published during the test.
