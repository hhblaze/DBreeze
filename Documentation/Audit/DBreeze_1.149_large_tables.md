# DBreeze 1.149 · large mapped tables

Windows x64 · 26 December 2026 · .NET 8.0.34 · local NTFS · unsigned candidate

[Large file measurements](DBreeze_1.149_large_tables.csv) · [Control measurements](DBreeze_1.149_mapping_controls.csv) · [Mapping settings](../LLM/okf/performance-1.149.md#mapping-budget)

**The 64 GiB cutoff and the automatic one-eighth memory limit have been removed.** The default limit is 256 GiB of logical mapped coverage per DBreezeConfiguration. An optional shared limit can further reduce it. The revised engine maps the granted prefix in aligned views of up to 1 GiB. Large user tables defer setup through 256 internal mapping probes after opening or invalidation. This avoids paying for a new view on every short read between commits. Further views are created on first access. Unmapped data remains readable through the ordinary file path. Crossing a view boundary does not change the stored bytes.

## Results at the boundary

On the 100 GiB fixture, a complete pass over 32,768 records took 154.34 ms in the earlier candidate and 24.02 ms in the revised candidate (6.42×). At 500 GiB, the high records lie beyond the configuration cap. The result there includes the cost of switching between mapped and ordinary reads.

**These are sparse files.** Only about 9 MiB was physically allocated per table. This experiment exercises real large offsets and the change in access policy. It does not measure the time to read 100 GiB of populated data or predict how much memory a fully populated table will occupy.

| Logical size | Scan before, ms | Scan after, ms | Scan speedup | Select before, ms | Select after, ms | 4 readers before, ms | 4 readers after, ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| 64 GiB − 1 B | 89.73 | 24.57 | 3.65× | 286.78 | 71.89 | 306.36 | 13.05 |
| 64 GiB | 90.83 | 24.27 | 3.74× | 278.36 | 71.58 | 308.76 | 12.91 |
| 64 GiB + 1 B | 155.74 | 24.59 | 6.33× | 188.68 | 70.00 | 321.00 | 12.99 |
| 100 GiB | 154.34 | 24.02 | 6.42× | 187.53 | 71.57 | 330.68 | 13.28 |
| 256 GiB | 154.17 | 23.97 | 6.43× | 185.99 | 73.60 | 325.24 | 13.09 |
| 500 GiB | 156.71 | 88.35 | 1.77× | 187.52 | 304.17 | 320.93 | 303.04 |

Each cell is the median of six processes. Each process opened the same table, checked a high record and warmed up with 256 random lookups. The grants below were verified after warmup. The timed scan and random access loops exclude the warmup and the cost of initial view setup. Select fetched all 32,768 values in a fixed random order. SelectForward checked every row in key order. Four readers then shared 32,768 random lookups with separate transactions and deferred values, including thread startup and completion. The single-reader passes used eager values. The checks compared every key and all 256 bytes of each value. The OS file cache was not cleared. Tiered compilation was disabled. Process startup is outside the timings. The CSV separates engine opening, the first lookup and closing from scan and query time.

### First pass and repeat reads

**The first long series of random point reads on the 500 GiB fixture was slower in the revised candidate.** Half of the keys were outside the grant. In a separate six-pair check, the first series took 303.42 ms versus 188.46 ms. A second series on the same open engine took 102.97 ms versus 180.96 ms. On the 100 GiB file the revised build was faster from the first series. The measurements do not identify a single cause for the initial penalty.

The following times are medians in milliseconds. Each process runs three passes over the same permutation of 32,768 keys, then one pass over the 16,384 low keys and one over the 16,384 high keys, followed by one final full pass. The table stays open. These are first passes after the short warmup, not cold-device measurements.

| Logical size | Build | First | Second | Third | Low only | High only | Final |
|---|---:|---:|---:|---:|---:|---:|---:|
| 100 GiB | Earlier | 185.90 | 176.20 | 175.88 | 85.42 | 87.92 | 177.50 |
| 100 GiB | Revised | 68.74 | 23.81 | 23.35 | 11.28 | 11.43 | 23.00 |
| 500 GiB | Earlier | 188.46 | 180.96 | 181.37 | 86.54 | 90.06 | 178.12 |
| 500 GiB | Revised | 303.42 | 102.97 | 103.32 | 11.83 | 89.15 | 103.01 |

## Cost of a large view

The intermediate build removes the same two limits but creates the entire granted view at once. The revised build creates additional views only where data is read. The three builds ran in all six permutations per fixture. Working set and private bytes are process snapshots taken after the scan, before the four-reader phase. They represent different measures of memory and must not be added together.

| Logical size | Before grant, GiB | Revised grant, GiB | Revised working set, MiB | Single view private, MiB | Revised private, MiB | Single view scan, ms | Revised scan, ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| 64 GiB − 1 B | 3.99 | 64.00 | 67.1 | 164.8 | 42.1 | 23.78 | 24.57 |
| 64 GiB | 3.99 | 64.00 | 67.2 | 164.9 | 42.1 | 24.02 | 24.27 |
| 64 GiB + 1 B | 0.00 | 64.00 | 67.2 | 164.8 | 42.0 | 24.48 | 24.59 |
| 100 GiB | 0.00 | 100.00 | 67.0 | 237.0 | 41.7 | 24.09 | 24.02 |
| 256 GiB | 0.00 | 256.00 | 67.1 | 549.6 | 41.7 | 24.02 | 23.97 |
| 500 GiB | 0.00 | 256.00 | 62.6 | 549.6 | 39.8 | 89.16 | 88.35 |

At 256 GiB the process reported 549.6 MiB of private memory with a single view and 41.7 MiB with on-demand views for this two-region workload. The working set and private memory counters measure different quantities. The grant covers a logical prefix. A 1 GiB view neither allocates a 1 GiB managed array nor pins that much physical RAM. For a second test on one 256 GiB sparse file we read 128 bytes in each successive 1 GiB region. Each row reports the current process immediately after the indicated number of regions. A workload touching every region can still incur the overhead of mapping every view.

| Regions touched | Open view capacity, GiB | Working set, MiB | Private bytes, MiB |
|---|---:|---:|---:|
| 0 | 0 | 34.9 | 15.6 |
| 1 | 1 | 34.7 | 17.1 |
| 2 | 2 | 34.7 | 19.1 |
| 4 | 4 | 34.7 | 23.2 |
| 8 | 8 | 34.7 | 31.2 |
| 16 | 16 | 34.8 | 47.2 |
| 32 | 32 | 34.9 | 79.3 |
| 64 | 64 | 35.1 | 143.6 |
| 128 | 128 | 35.6 | 272.0 |
| 256 | 256 | 36.4 | 528.8 |
| Closed | 0 | 35.5 | 15.9 |

## Frequent commits

Each fresh engine performed two warmup cycles and twelve measured cycles. Each cycle read a high key in one transaction, replaced a same-size value in a new transaction and committed. Six processes per build and file size give 72 cycles per cell. The read includes opening the reader transaction and any view setup needed after invalidation. The update excludes Commit. The final value, file length and allocated data ranges were checked after the runs. In the revised build the short high-key read did not create a mapping in any of the 360 measured cycles. Synchronous disk flushes can dominate the timing.

| Logical size | Read before, µs | Read after, µs | Update before, µs | Update after, µs | Commit before, ms | Commit after, ms |
|---|---:|---:|---:|---:|---:|---:|
| 64 GiB | 2,967.2 | 57.8 | 14.3 | 11.8 | 12.84 | 12.75 |
| 64 GiB + 1 B | 61.3 | 56.4 | 11.7 | 11.8 | 12.74 | 12.60 |
| 100 GiB | 60.0 | 60.0 | 11.8 | 12.0 | 12.74 | 12.76 |
| 256 GiB | 61.1 | 60.0 | 12.0 | 11.9 | 12.79 | 12.77 |
| 500 GiB | 58.0 | 59.2 | 11.7 | 11.9 | 12.72 | 12.63 |

## Fully populated control

The ordinary file has 1,000,000 shuffled Int64 keys and 256-byte values, totalling 278,056,050 bytes. Each process checks all keys and values twice in ascending key order. Default comparisons use six alternating pairs. Each explicit cap has one process, so its numbers are illustrative. Point reads call Select for known keys. The file hash remained unchanged. The shared limit bounds view coverage, not the process working set.

| Workload | Build | Shared limit | Pass 1, s | Pass 2, s | Working set, MiB | Private, MiB |
|---|---:|---:|---:|---:|---:|---:|
| SelectForward | Earlier | Default | 0.774 | 0.618 | 303.4 | 17.2 |
| SelectForward | Revised | Default | 0.777 | 0.603 | 303.4 | 17.2 |
| SelectForward | Revised | 256 MiB | 0.853 | 0.706 | 294.2 | 17.2 |
| SelectForward | Revised | 128 MiB | 3.409 | 3.326 | 166.2 | 17.0 |
| SelectForward | Revised | 0 MiB | 5.992 | 5.909 | 38.2 | 16.7 |
| Point reads | Earlier | Default | 0.757 | 0.598 | 303.4 | 17.3 |
| Point reads | Revised | Default | 0.731 | 0.600 | 303.5 | 17.3 |

Short transactions on the shuffled 100,000-row fixture run in six alternating pairs. Take reads the first rows, Write updates existing rows and commits, and Mixed reads the first rows and updates other rows in the same transaction. Each process measures 1,000 Take transactions and 12 transactions for each writing case after warmup. The table shows medians of process medians and the paired median change in elapsed time.

| Operation | Rows | Before, µs | After, µs | Paired change |
|---|---:|---:|---:|---:|
| Take | 1 | 14.35 | 14.38 | -0.35% |
| Take | 10 | 13.20 | 13.25 | +0.00% |
| Take | 100 | 57.75 | 58.20 | +0.60% |
| Mixed | 1 | 13,006.52 | 12,860.95 | -0.66% |
| Mixed | 10 | 13,322.12 | 13,306.58 | -0.35% |
| Mixed | 100 | 18,775.38 | 18,746.75 | +0.16% |
| Write | 1 | 12,937.20 | 12,892.52 | +0.67% |
| Write | 10 | 13,245.80 | 13,402.23 | +0.60% |
| Write | 100 | 17,941.00 | 18,089.95 | +0.15% |

## Test data and limits

Each sparse table contains 32,768 Int64 keys and 256-byte values. Even keys occupy the beginning and odd keys occupy a second area starting 6 MiB before the logical end. Inside each group the insertion index is multiplied by 7,919 modulo 16,384. The table grows between groups through a sparse gap. No links point into unused space. NTFS reported two allocated ranges per file. A system table already reserved 154 bytes from the configuration, which explains the small difference between the maximum possible and actual user table grants.

| Fixture | Logical bytes | Allocated range bytes | Revised grant, bytes |
|---|---:|---:|---:|
| 64 GiB − 1 B | 68,719,476,735 | 9,371,648 | 68,719,476,735 |
| 64 GiB | 68,719,476,736 | 9,306,112 | 68,719,476,736 |
| 64 GiB + 1 B | 68,719,476,737 | 9,306,112 | 68,719,476,737 |
| 100 GiB | 107,374,182,400 | 9,306,112 | 107,374,182,400 |
| 256 GiB | 274,877,906,944 | 9,306,112 | 274,877,906,790 |
| 500 GiB | 536,870,912,000 | 9,306,112 | 274,877,906,790 |

The revised user-table probes also checked that a single lookup after opening does not create a large view in the revised build, while sustained lookups do. The explicit large-view test exercises a 300 GiB sparse file and concurrent reads crossing 1, 64, 100 and 256 GiB boundaries. Run the DBreeze.Net8.Tests executable with `--large-mapped-reads` in a fresh process with default settings on a 64-bit Windows or Linux host supporting sparse files. It is an opt-in test. `--limited-view`, `--no-view`, `--committed-mapping` and `--point-gates` cover quota accounting, release and fallback.

Two tables sharing one configuration received 200 and 56 GiB. A third received no grant, then acquired 80 GiB after the first closed. Another configuration could independently reserve 256 GiB. With an explicit shared cap of 300 GiB, the second configuration instead received the remaining 44 GiB. Zero, integer, string, negative and unrecognized settings were also tested. The grant test includes real reads at the boundary and past the end of the grant.

The full Windows suites passed for .NET 8 and .NET 11, with 302 PASS lines including groups per target. The separate Linux x64 run under Ubuntu on WSL passed 14 groups, including the sparse-file test. Both Windows builds updated high keys and verified Commit and Rollback. The 1.148 release and the earlier 1.149 build reopened all six fixtures and checked keys and values. The release API manifests matched. Process interruption tests covered five storage boundaries. The two Release builds produced 703 warnings each and no errors. Version parameters were supplied at build time. Source project version fields and package signing were left to the release workflow.

## Binary identity

The three .NET 8 test binaries have the same version number, 1.149.2026.1226. The CSV identifies each by SHA-256. The earlier build is the binary in the [original Rust comparison](DBreeze_1.149_vs_Rust.md). The single-view build is an intermediate control.

| Build | SHA-256 |
|---|---|
| Earlier .NET 8 | `682C31307CC9E93AE42A37320EBC1D85575EF949F2886658B82570334A0342FC` |
| Single view .NET 8 | `5551DF6B499C038042A8EE1D73EB4EE4EFA3727081C070F56F2EEBF1722B545A` |
| Revised .NET 8 | `A1465834C29FFB76527C9C88F33F9576BB7E3EC74320AA11F7E51F57307A26D4` |
| Revised .NET 11 | `C543137C32FD2294A673A03B22183ECBFFD54B6A4F0327078B1AB1C0039B6D22` |
| 1.148.2026.1225 release control | `7FA760AD4C9290DE068EA7ECA26D48BF61A24A170C5908224147578BBC86F456` |

The controls CSV uses nanoseconds for time and bytes for memory. In the repeat suite, the cycle field identifies the pass. In the dense suite, cycle 0 is the first pass and 1 is the second. For short transactions it gives per-process median duration, p95 and p99 for the complete transaction. For region probes, cycle 0 means before the first read and −1 means after disposal.
