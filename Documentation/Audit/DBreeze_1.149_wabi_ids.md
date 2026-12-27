# DBreeze 1.149 · WABI document IDs

Windows x64 · 26 December 2026 · Release candidates for .NET 8 and .NET 11

[Raw measurements](DBreeze_1.149_wabi_ids.csv) · [Implementation and fallback](../LLM/okf/performance-1.149.md#wabi-document-ids)

When a new document needs an internal ID, the writer can read the maximum Int32 key from its loaded rightmost path. The path must pass all checks, otherwise the existing Max lookup runs. The allocator keeps the checked increment and reads through the writer's storage layer. Existing document IDs are reused for replacements. No persistent field, public signature or queue marker changed.

## New documents in one transaction

Each row includes all synchronous work through Commit. Before and after use the same runtime and workload. The released 1.148 control predates several other changes. Use the two 1.149 builds on the same runtime to measure the effect of this change.

### 10,000 documents with 100 repeated word and tag pairs

This reproduces the word distribution used by the earlier comparison with Rust. Each word occurs with one tag.

| Build | Insert, ms | Commit, ms | Total, ms | Docs/s | Allocated, MB | Peak working set, MiB | Private after Commit, MiB | Database, bytes |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 1.148 release · .NET 8 | 316.28 | 205.40 | 521.41 | 19,179 | 453.24 | 57.4 | 34.8 | 2,063,580 |
| Before · .NET 8 | 329.25 | 210.66 | 541.38 | 18,471 | 453.24 | 57.5 | 34.8 | 2,063,580 |
| After · .NET 8 | 201.58 | 207.58 | 403.19 | 24,802 | 251.63 | 53.8 | 31.1 | 1,994,780 |
| Before · .NET 11 | 289.36 | 216.26 | 517.50 | 19,323 | 453.07 | 59.0 | 36.1 | 2,123,115 |
| After · .NET 11 | 200.96 | 211.74 | 413.79 | 24,167 | 251.44 | 57.1 | 34.2 | 2,052,058 |

### 10,000 documents with 10,000 distinct pairs

The vocabulary is unchanged. Each of the 100 words appears once with each of the 100 tags.

| Build | Insert, ms | Commit, ms | Total, ms | Docs/s | Allocated, MB | Peak working set, MiB | Private after Commit, MiB | Database, bytes |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 1.148 release · .NET 8 | 321.22 | 220.04 | 541.27 | 18,475 | 453.06 | 57.5 | 34.8 | 2,088,190 |
| Before · .NET 8 | 318.45 | 219.38 | 538.96 | 18,554 | 453.07 | 57.6 | 34.8 | 2,088,190 |
| After · .NET 8 | 218.15 | 233.30 | 449.05 | 22,269 | 251.45 | 53.7 | 31.1 | 2,022,577 |
| Before · .NET 11 | 284.41 | 196.98 | 488.54 | 20,469 | 452.89 | 59.0 | 36.2 | 2,123,115 |
| After · .NET 11 | 198.80 | 211.15 | 416.75 | 23,995 | 251.25 | 57.0 | 34.2 | 2,052,058 |

### 65,540 documents on a new index

This run uses the repeated pairs and crosses the carry from internal ID 65,535 to 65,536. The verification reads every ID and search result after reopening. In 12 additional cross-reads of the first two rounds, 1.148 and the other revised target checked the new files, and each revised target also checked the preceding candidate's files.

| Build | Insert, ms | Commit, ms | Total, ms | Docs/s | Allocated, MB | Peak working set, MiB | Private after Commit, MiB | Database, bytes |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Before · .NET 8 | 3095.25 | 1494.81 | 4590.06 | 14,279 | 3178.07 | 70.9 | 47.8 | 12,899,710 |
| After · .NET 8 | 1322.57 | 1582.50 | 3001.08 | 21,839 | 1661.67 | 75.0 | 50.5 | 12,422,394 |
| Before · .NET 11 | 3142.36 | 1290.26 | 4531.75 | 14,462 | 3177.13 | 72.9 | 49.9 | 13,291,752 |
| After · .NET 11 | 1139.01 | 1172.01 | 2392.85 | 27,390 | 1660.59 | 73.6 | 50.4 | 12,816,995 |

### Comparison within each target

A win means that the revised build took less time than the previous candidate in the same round. Percentages use the ratio of the two medians. Negative allocation percentages mean fewer bytes allocated.

| Runtime | Input | Throughput change | Allocation change | Faster rounds |
|---|---|---:|---:|---:|
| .NET 8 | repeat | +34.3% | -44.5% | 6/6 |
| .NET 8 | varied | +20.0% | -44.5% | 5/6 |
| .NET 8 | large | +52.9% | -47.7% | 4/4 |
| .NET 11 | repeat | +25.1% | -44.5% | 5/6 |
| .NET 11 | varied | +17.2% | -44.5% | 5/6 |
| .NET 11 | large | +89.4% | -47.7% | 4/4 |

## Short transactions on an existing index

Each process seeds 2,048 documents and runs twelve cycles of 1, 10 and 100 additional documents on the same open engine. Each batch has its own transaction and synchronous Commit. Results use the median within each process, then the median over six processes. Small timing differences include disk flush variability. The one-document case is a control for a batch that cannot reuse a path from a preceding insert in the same batch.

| Runtime | Documents | Before, ms | After, ms | Before, B/doc | After, B/doc | Faster rounds |
|---|---:|---:|---:|---:|---:|---:|
| .NET 8 | 1 | 15.765 | 15.870 | 1,563,808 | 1,542,448 | 3/6 |
| .NET 8 | 10 | 16.859 | 16.350 | 197,474 | 178,318 | 6/6 |
| .NET 8 | 100 | 24.041 | 20.945 | 71,167 | 50,833 | 6/6 |
| .NET 11 | 1 | 15.150 | 15.491 | 1,563,262 | 1,543,370 | 1/6 |
| .NET 11 | 10 | 15.644 | 15.766 | 197,707 | 178,176 | 2/6 |
| .NET 11 | 100 | 23.134 | 20.283 | 71,019 | 50,680 | 6/6 |

### Independent repeat of the short transactions

Rounds 7–12 repeat the same short workload with alternating order of the two targets and builds. They are reported separately because the time to commit one document dominated the original measurement. The last two columns use all twelve rounds. The first compares the medians of both builds. The second takes the median of the relative time changes in each pair. A positive change means a slower transaction.

| Runtime | Docs | Repeat before, ms | Repeat after, ms | Repeat faster rounds | All rounds, time change | Median paired change |
|---|---:|---:|---:|---:|---:|---:|
| .NET 8 | 1 | 15.081 | 15.237 | 2/6 | +1.8% | +1.6% |
| .NET 8 | 10 | 15.767 | 15.645 | 5/6 | -0.9% | -2.1% |
| .NET 8 | 100 | 20.991 | 18.712 | 6/6 | -9.1% | -10.8% |
| .NET 11 | 1 | 14.496 | 14.664 | 3/6 | -0.2% | +1.7% |
| .NET 11 | 10 | 15.265 | 14.888 | 5/6 | +0.4% | -1.8% |
| .NET 11 | 100 | 20.041 | 18.290 | 6/6 | -13.7% | -11.0% |


## Interpretation

The new path reduced managed allocations on both targets by about 44.5% for 10,000 documents and 47.7% for 65,540. The peak working set moved in different directions. With 10,000 repeated pairs it fell from 57.5 to 53.8 MiB on .NET 8 and from 59.0 to 57.1 MiB on .NET 11. At 65,540 documents it rose from 70.9 to 75.0 MiB and from 72.9 to 73.6 MiB respectively. All three bulk inputs produced smaller database directories on both targets. The optimization adds no retained ID cache.

The largest workload has four rounds, all faster on both targets. Absolute times varied across rounds, particularly on .NET 11. Treat the observed throughput ratios as results for this machine and input. For small transactions, the synchronous Commit accounts for most of the time. The median paired time rose by 1.6% on .NET 8 and 1.7% on .NET 11 for one document. At 100 documents the revised build finished sooner in all twelve pairs on each target.

## Reading the numbers

- The Windows measurements use local disk storage, .NET 8.0.34 and .NET 11.0.1. Tiered compilation was disabled. The OS file cache was left in place. Processes ran sequentially after the full suites. The two 10,000-document workloads and the main short series used six rounds. The CSV includes 2,020 measured transactions in 130 processes, including the independent short repeat. The three .NET 8 binaries ran in all six permutations. The .NET 11 builds alternated. The large run used four alternating rounds per pair.
- Each process warms up on separate indexes of 1,000 and eight documents. External IDs are four-byte big-endian integers beginning at zero. The test inserts a contains word such as `code017end` and an exact tag such as `tag017`. In the varied workload the tag changes after each group of 100 documents. Inputs are prepared before timing. The measured interval starts just before the first TextInsert and ends after Commit. Neither opening the transaction nor verification contributes to the time.
- The total is the median of whole transactions. Insert and Commit are medians of their respective intervals, so adding them need not reproduce the total. Allocation is the managed allocation counter on the writing thread over the timed interval. MB uses 1,000,000 bytes. Peak working set is the process high-water mark including warmup through the measurement. Private bytes are a separate process snapshot after Commit. MiB uses 1,048,576 bytes. Allocation volume and resident memory have different meanings. Database size sums logical lengths of the files in the measured directory.
- Every process reopens its database after timing. It checks every external-to-internal and internal-to-external mapping and both exact and substring queries for all 100 terms. The checks require strict descending ID order, no duplicates, and complete coverage in each query family.

## Compatibility and recovery

- 34 create, extend and reread chains used the final Release DLLs, historical .NET 8 builds 1.144 to 1.148, the .NET 11 build of 1.148 and the preceding .NET 8 and .NET 11 candidates. Both directions were exercised, including between the new targets. The starting engine wrote 509 documents. The other verified them, rolled back nine trial documents, added 517, replaced a document twice and committed. Both engines verified the final 1,026 documents.
- Eight exchanges of the deferred queue between the revised candidates and either 1.148 or the previous .NET 8 candidate stopped the producer after Commit with 519 documents still queued. A different engine drained the queue. Both engines checked the finished index.
- Eight incremental backup chains crossed between 1.148 and the revised targets in both directions. Plain and encrypted WABI indexes were restored with 521 documents, extended by 300 and checked again by the first version.
- Ten controlled process exits used separate instrumented .NET 8 and .NET 11 builds. The checkpoints were rollback log flush, active marker flush, data write, data flush and zero marker flush. The revised engine and 1.148 opened independent copies. Both recovered 509 original documents before the last checkpoint and 1,026 at the last checkpoint. The revised version then extended the recovered index and 1.148 verified it. These tests cover process termination, without simulating device power loss.
- On both targets four parallel readers checked existing mappings while a writer committed or rolled back 20 batches. Both final 1,253-document indexes were read by 1.148. The existing Rust exchange harness also created, extended and reopened indexes in each direction, including 2,000 initial and 100 added documents.
- Both full Windows suites reported 303 PASS lines including groups. The Linux x64 run in Ubuntu 24.04 under WSL used the locally available .NET 8.0.30 runtime and passed 15 selected groups. The [permanent ID tests](../../DBreeze.Net8.Tests/WabiDocumentIdTests.cs) cover MEMORY, DISK, loopback RemoteInstance, interleaved tables, replacement, rollback, branch changes, byte carries and checked overflow.
- The release audit matched 1,357 general and 96 focused API entries against 1.148. Both normal release builds had 703 compiler warnings and zero errors. Full Windows tests used separate builds with durability hooks. The timing runs used the unsigned Release binaries without hooks.

## Binary identity

All 1.149 assemblies were built with version 1.149.2026.1226 supplied to the build. The project version and package signing remain with the release workflow. The CSV records each assembly hash.

| Build | CSV name | SHA-256 |
|---|---|---|
| 1.148 release · .NET 8 | `148` | `7FA760AD4C9290DE068EA7ECA26D48BF61A24A170C5908224147578BBC86F456` |
| Before · .NET 8 | `old8` | `A1465834C29FFB76527C9C88F33F9576BB7E3EC74320AA11F7E51F57307A26D4` |
| After · .NET 8 | `release8` | `4E5331864FBA16061A04B3665ADA94E876986EDAD5FD72D87F74693B32210852` |
| Before · .NET 11 | `old11` | `C543137C32FD2294A673A03B22183ECBFFD54B6A4F0327078B1AB1C0039B6D22` |
| After · .NET 11 | `release11` | `D0AB2ACF6A2DB6EA51FB27D07AEB004F75A1F728DD3E983DB8BCF2103F04EE80` |
