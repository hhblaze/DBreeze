# DBreeze 1.149 vs DBreezeRust

> Historical measurement for the candidate with SHA-256 starting `682C3130`. The [updated mapping policy and its measurements](DBreeze_1.149_large_tables.md) use a different build with the same version number.

Windows x64 · 2026-12-26 · .NET 8.0.34 · rustc 1.101.0 (4fe83d837 2026-12-22)

[Interactive HTML report](DBreeze_1.149_vs_Rust.html) · [Individual observations](DBreeze_1.149_vs_Rust.csv) · [Process memory](DBreeze_1.149_vs_Rust-process.csv) · [Ordered HNSW results](DBreeze_1.149_vs_Rust-top10.csv)

Across 66 shared cases, the .NET candidate led by more than 5% in 8, Rust in 46, and 12 fell within 5%. This is a count of cases with equal weight. Actual application throughput depends on the workload mix.

## Reading the results

**Four readers.** The million-row test reached 1,207,661 queries/s in .NET and 1,112,082 in Rust. The shuffled 100K test reached 3,230,971 queries/s in .NET and 3,879,292 in Rust. The two cases use different query counts and insertion orders.

**Index reuse.** Exact WABI search on disk reached 13,455 queries/s in .NET and 15,850 in Rust. The test reuses one compressed block in a single transaction. Its result does not predict the first lookup in a new transaction.

**Physical layout.** Scanning 100K rows after shuffled insertion reached 1,050,356 rows/s in .NET and 1,038,444 in Rust. Scanning after ordered insertion reached 1,993,742 rows/s in .NET and 2,505,236 in Rust.

**Vector search.** Both engines returned the same 2,000 IDs in the same order across all 24 graph runs. Recall@10 was 64.95% (1,299 of 2,000) against an exhaustive cosine search.

Throughput is the number of operations divided by the median elapsed time. The Rust / .NET column divides Rust throughput by .NET throughput. A ratio above 1.00 favors Rust. A dagger (†) flags the 29 cases in which the longest run took more than 1.5 times the shortest for at least one engine.

## One million rows

Local disk. One million Int64 keys and 256-byte values. Reads and edits use the ordered base unless the operation specifies a new table.

| Operation | Count | Unit | .NET 1.149 | Rust 0.117.0 | Rust / .NET |
|---|---:|:---|---:|---:|---:|
| Sequential insert | 1,000,000 | rows/s | 1,294,455 | 2,043,027 | 1.58× |
| Batched insert | 1,000,000 | rows/s | 70,479 | 71,559 | 1.02× |
| Random insert † | 1,000,000 | rows/s | 655,823 | 1,016,976 | 1.55× |
| Random update † | 250,000 | rows/s | 34,450 | 46,574 | 1.35× |
| Random remove † | 100,000 | rows/s | 73,876 | 113,131 | 1.53× |
| Point read † | 250,000 | queries/s | 449,884 | 387,170 | 0.86× |
| Point read · 90% hits † | 250,000 | queries/s | 473,790 | 426,974 | 0.90× |
| Range · 1,000 rows † | 1,000,000 | rows/s | 2,167,481 | 2,115,283 | 0.98× |
| Composite prefix † | 1,000,000 | rows/s | 1,814,268 | 1,759,772 | 0.97× |
| SelectForward † | 1,000,000 | rows/s | 2,166,705 | 2,458,065 | 1.13× |
| SelectBackward † | 1,000,000 | rows/s | 2,258,231 | 2,521,751 | 1.12× |
| Point read · 4 threads † | 400,000 | queries/s | 1,207,661 | 1,112,082 | 0.92× |
| Insert · 20 writers | 200,000 | rows/s | 15,888 | 15,811 | 1.00× |

## Write strategies

Local disk. RKS uses RandomKeySorter. The timing includes flushing and commit. Overwrite protection may increase persistent file size.

| Operation | Count | Unit | .NET 1.149 | Rust 0.117.0 | Rust / .NET |
|---|---:|:---|---:|---:|---:|
| Batches · no overwrite | 1,000,000 | rows/s | 62,315 | 63,317 | 1.02× |
| Random insert · RKS † | 1,000,000 | rows/s | 364,450 | 472,238 | 1.30× |
| Update · RKS † | 250,000 | rows/s | 47,134 | 54,493 | 1.16× |
| Update · RKS, no overwrite † | 250,000 | rows/s | 166,683 | 161,944 | 0.97× |
| Remove · sorted † | 100,000 | rows/s | 142,746 | 153,141 | 1.07× |

## Disk · API

100,000 Int64 keys on local disk. KV reads use the shuffled table. Nested tables have 25,000 Int32 pairs. Search uses separate fixtures.

| Operation | Count | Unit | .NET 1.149 | Rust 0.117.0 | Rust / .NET |
|---|---:|:---|---:|---:|---:|
| Sequential insert | 100,000 | rows/s | 1,004,014 | 1,348,773 | 1.34× |
| Random insert | 100,000 | rows/s | 726,587 | 1,113,766 | 1.53× |
| Random update | 25,000 | rows/s | 73,678 | 98,914 | 1.34× |
| Random remove | 10,000 | rows/s | 295,965 | 450,758 | 1.52× |
| Point read | 100,000 | queries/s | 1,422,540 | 1,781,771 | 1.25× |
| Point read · 90% hits | 100,000 | queries/s | 1,813,018 | 1,923,428 | 1.06× |
| SelectForward | 100,000 | rows/s | 1,573,823 | 2,513,627 | 1.60× |
| SelectBackward † | 100,000 | rows/s | 1,631,844 | 2,638,710 | 1.62× |
| Range · 32 rows † | 3,125 | queries/s | 29,042 | 48,074 | 1.66× |
| Range · 1,000 rows † | 100 | queries/s | 1,459 | 2,570 | 1.76× |
| Prefix · 256 rows | 390 | queries/s | 5,101 | 7,626 | 1.49× |
| Point read · 4 threads | 100,000 | queries/s | 3,230,971 | 3,879,292 | 1.20× |
| Insert · 4 writers | 100,000 | rows/s | 692,870 | 652,377 | 0.94× |
| Nested · insert | 25,000 | rows/s | 549,328 | 561,102 | 1.02× |
| Nested · point read | 25,000 | queries/s | 1,416,511 | 3,136,369 | 2.21× |
| Nested · SelectForward † | 25,000 | rows/s | 1,777,361 | 5,820,180 | 3.27× |
| WABI · index documents † | 10,000 | docs/s | 24,630 | 73,202 | 2.97× |
| WABI · exact tag † | 200 | queries/s | 13,455 | 15,850 | 1.18× |
| WABI · substring † | 200 | queries/s | 13,484 | 17,967 | 1.33× |
| HNSW · build graph | 10,000 | vectors/s | 4,799 | 4,699 | 0.98× |
| HNSW · top 10 | 200 | queries/s | 2,788 | 3,131 | 1.12× |

## Memory · API

The same API workloads run with in-memory storage, including search and nested tables.

| Operation | Count | Unit | .NET 1.149 | Rust 0.117.0 | Rust / .NET |
|---|---:|:---|---:|---:|---:|
| Sequential insert | 100,000 | rows/s | 2,574,443 | 3,581,264 | 1.39× |
| Random insert | 100,000 | rows/s | 1,606,000 | 1,823,064 | 1.14× |
| Random update | 25,000 | rows/s | 389,097 | 1,967,226 | 5.06× |
| Random remove | 10,000 | rows/s | 1,287,689 | 1,696,223 | 1.32× |
| Point read | 100,000 | queries/s | 2,663,031 | 2,488,726 | 0.93× |
| Point read · 90% hits | 100,000 | queries/s | 3,134,737 | 2,594,199 | 0.83× |
| SelectForward | 100,000 | rows/s | 2,954,786 | 3,683,011 | 1.25× |
| SelectBackward | 100,000 | rows/s | 2,864,743 | 3,739,989 | 1.31× |
| Range · 32 rows | 3,125 | queries/s | 49,535 | 104,251 | 2.10× |
| Range · 1,000 rows | 100 | queries/s | 2,708 | 3,568 | 1.32× |
| Prefix · 256 rows | 390 | queries/s | 9,761 | 11,605 | 1.19× |
| Point read · 4 threads | 100,000 | queries/s | 2,737,012 | 4,033,153 | 1.47× |
| Insert · 4 writers | 100,000 | rows/s | 3,501,033 | 6,692,858 | 1.91× |
| Nested · insert | 25,000 | rows/s | 2,541,541 | 2,445,825 | 0.96× |
| Nested · point read | 25,000 | queries/s | 2,795,701 | 4,807,877 | 1.72× |
| Nested · SelectForward | 25,000 | rows/s | 4,268,798 | 7,872,776 | 1.84× |
| WABI · index documents | 10,000 | docs/s | 31,977 | 107,226 | 3.35× |
| WABI · exact tag † | 200 | queries/s | 20,333 | 20,135 | 0.99× |
| WABI · substring † | 200 | queries/s | 21,869 | 23,086 | 1.06× |
| HNSW · build graph | 10,000 | vectors/s | 4,711 | 4,661 | 0.99× |
| HNSW · top 10 | 200 | queries/s | 2,555 | 3,686 | 1.44× |

## Layout & contention

Reopen on local disk. The first two cases scan by key. Each point-read case uses the same total of 100,000 successful requests across all workers.

| Operation | Count | Unit | .NET 1.149 | Rust 0.117.0 | Rust / .NET |
|---|---:|:---|---:|---:|---:|
| Scan after ordered insert † | 100,000 | rows/s | 1,993,742 | 2,505,236 | 1.26× |
| Scan after random insert † | 100,000 | rows/s | 1,050,356 | 1,038,444 | 0.99× |
| Point read · 100K keys · 1 thread † | 100,000 | queries/s | 1,082,989 | 769,174 | 0.71× |
| Point read · 100K keys · 4 threads † | 100,000 | queries/s | 1,934,010 | 2,211,367 | 1.14× |
| Point read · 1M keys · 1 thread † | 100,000 | queries/s | 355,944 | 327,084 | 0.92× |
| Point read · 1M keys · 4 threads † | 100,000 | queries/s | 677,908 | 762,710 | 1.13× |

## Process memory

Medians of process peaks in MiB, including setup and warmup. Working set includes resident mapped pages. Private commit measures private committed memory. The two peaks can occur at different times. The Rust layout run also includes two extra cache settings.

| Suite | .NET working set | Rust working set | .NET private commit | Rust private commit |
|---|---:|---:|---:|---:|
| Million-row suite | 375.22 | 333.36 | 133.10 | 185.95 |
| Disk · rows | 119.87 | 110.76 | 47.12 | 57.80 |
| Disk · search | 73.12 | 29.65 | 45.33 | 21.78 |
| Memory · rows | 251.13 | 120.47 | 231.70 | 118.17 |
| Memory · search | 71.81 | 30.17 | 47.16 | 25.34 |
| Layout & contention | 281.16 | 458.25 | 45.69 | 263.00 |

## Database size

Median sum of file lengths in the database directory after each operation, in MiB. This includes journals and metadata. Temporary peaks, filesystem allocation and cumulative writes are separate quantities. Updates and deletes start from copies of the same ordered fixture.

| Operation | .NET MiB | Rust MiB |
|---|---:|---:|
| Sequential insert | 265.17 | 265.17 |
| Batched insert | 265.49 | 265.49 |
| Random insert | 265.18 | 265.17 |
| Random update | 332.20 | 332.17 |
| Random remove | 271.91 | 271.94 |
| Insert · 20 writers | 54.07 | 54.07 |
| Batches · no overwrite | 266.99 | 266.99 |
| Random insert · RKS | 277.77 | 265.17 |
| Update · RKS | 338.91 | 332.17 |
| Update · RKS, no overwrite | 349.97 | 336.51 |
| Remove · sorted | 271.91 | 271.94 |

## Rust cache controls

Additional Rust-only runs on the million-key table. Four readers perform 100,000 lookups in total. The second pass reuses the same engine. Page bytes describe cache occupancy, not total process memory. These controls are excluded from the 66 comparisons.

| Page cache setting | Pass | Queries/s | Pages in use, MiB |
|---|---:|---:|---:|
| 32 MiB | 1 | 773,973 | 6.73 |
| 32 MiB | 2 | 1,452,583 | 6.73 |
| 320 MiB | 1 | 560,226 | 217.38 |
| 320 MiB | 2 | 3,076,516 | 217.38 |

## Release control · .NET only

Separate paired tests against the NuGet release, excluded from the 66 comparisons. The point rows show the repeat after high variability in the first series. Both series are in the controls CSV. Timing includes checking full values or result IDs where requested. Higher throughput is better.

| Workload | Unit | 1.148 | 1.149 | 1.149 / 1.148 |
|---|---:|---:|---:|---:|
| Scan after ordered insert | rows/s | 2,352,147 | 2,685,613 | 1.14× |
| Scan after random insert | rows/s | 188,735 | 1,435,356 | 7.61× |
| Reverse scan after random insert | rows/s | 184,495 | 1,394,828 | 7.56× |
| Nested scan after random insert | rows/s | 402,831 | 2,297,910 | 5.70× |
| Select then Value · 4 threads | queries/s | 1,958,779 | 3,315,523 | 1.69× |
| Eager Select · 4 threads | queries/s | 1,976,468 | 4,452,310 | 2.25× |
| Exists · 4 threads | queries/s | 3,762,631 | 6,692,029 | 1.78× |
| WABI · exact, one block | queries/s | 1,275 | 14,516 | 11.39× |
| WABI · substring, one block | queries/s | 1,238 | 12,267 | 9.91× |
| WABI · new transaction per query | queries/s | 1,231 | 1,656 | 1.34× |

## Mapping budget · .NET only

The mapping budget is shared across engines in the same loaded assembly. It limits mapped bytes. The process also uses memory outside these views. This test scans one million shuffled keys in a 265.17 MiB table. The default has two observations, each explicit cap has one. Smaller times are better.

| Shared budget | First scan, s | Working set, MiB | Private, MiB |
|---|---:|---:|---:|
| Default | 0.754 | 303.35 | 17.23 |
| 256 MiB | 0.864 | 294.16 | 17.23 |
| 128 MiB | 3.342 | 166.67 | 17.48 |
| 0 MiB | 5.830 | 38.10 | 16.73 |

[Release control observations](DBreeze_1.149_controls.csv) · [Implementation notes](../LLM/okf/performance-1.149.md)

## Method and provenance

**Conditions.** Intel(R) Core(TM) i7-8700 CPU @ 3.20GHz · 12 logical CPUs · Windows 10.0.26100 x64 · local volume D: · .NET 8.0.34 · rustc 1.101.0 (4fe83d837 2026-12-22). Both builds use release optimizations. .NET tiered compilation was disabled. The candidate is unsigned. No package was published as part of this test.

**Protocol.** Each engine ran in a separate process, one at a time. Six pairs per suite alternated the starting engine. A smaller fixture warmed each process. The OS file cache was not cleared. Full scans and random lookups measure different access patterns. Results on this machine do not establish cold-device performance or statistical significance.

**Validation.** Each workload checked counts and its specified checksum or postcondition. HNSW compared every ordered result ID and computed recall@10 against exhaustive search. The source fixture and candidate assembly hashes were verified. A lead requires more than 5% higher throughput than the other engine. Cases inside that band still show their measured ratio.

**Memory policy.** This comparison used the earlier .NET candidate with an automatic shared budget of one eighth of the memory reported by the runtime. In the revised candidate the shared limit is opt-in. It limits the total length of mapped views in one loaded DBreeze assembly. It does not cap total working set. Mapping the entire input can increase residency even with little change in private memory. Other limits can change the ranking.

**Build identity.** DBreeze 1.149.2026.1226 targets net8.0. DBreezeRust 0.117.0 was built with cargo build --release --locked --offline and optimized standalone drivers. The original input generators and workload bodies come from the DBreezeRust Windows benchmark suite. The runner pins this candidate separately from the Rust acceptance reference.

.NET candidate `682C31307CC9E93AE42A37320EBC1D85575EF949F2886658B82570334A0342FC`

Rust source revision `d7520a24b8ea0a2530debba31898a6b45051b937`

Rust library SHA-256 `9FB0A1195912C2D07208B149942208234CA6518593C1D891D89B4D5D7A1EC174`

API input SHA-256 `52C1D1A404171B46D4ACB002897A07127086F5DE1AE9A696FFE43A5186429684`

Million-row input SHA-256 `DEFBC8E3CA9FCC241EBD6E93C91D054560F15634889AE8046A55C316FFED450D`
