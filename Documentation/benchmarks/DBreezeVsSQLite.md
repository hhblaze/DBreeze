# DBreeze .NET, DBreeze Rust and SQLite

**Windows x64 disk benchmark**

2026-12-29 · Intel(R) Core(TM) i7-8700 CPU @ 3.20GHz · 12 logical processors · Windows 10.0.26300

**DBreeze .NET 1.150.2026.1229**, **DBreeze Rust 0.118.0** and **SQLite 3.55.0**

This page is updated in place after each release. It covers ordered key–value operations on disk. It does not measure BM25, vector search or background indexing.

## Results at a glance

Across 13 workloads, DBreeze .NET led 4 by median throughput, DBreeze Rust led 7 and SQLite led 2. Each workload has six measured runs per engine.

- **Random bulk insert, one commit.** DBreeze .NET reached 929,748 writes/s, Rust 1,333,685 and SQLite 39,021.
- **Sequential inserts, one commit per 1,000 rows.** DBreeze .NET reached 72,450 writes/s, Rust 70,499 and SQLite 220,810. Choose the row that matches your transaction size.

## Throughput

Rates divide the operation count by median elapsed time. Each ratio divides the first engine’s throughput by the second’s. A ratio above 1.00× favors the first engine.

| Workload | Operations | Unit | DBreeze .NET | DBreeze Rust | SQLite | Rust / .NET | .NET / SQLite | Rust / SQLite |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Sequential bulk insert | 1,000,000 | writes/s | 1,792,654 | 2,351,370 | 425,201 | 1.31× | 4.22× | 5.53× |
| Sequential insert, batches of 1,000 | 1,000,000 | writes/s | 72,450 | 70,499 | 220,810 | 0.97× | 0.33× | 0.32× |
| Parallel insert, 20 writers, batches of 50 | 200,000 | writes/s | 15,781 | 15,649 | 16,467 | 0.99× | 0.96× | 0.95× |
| Random bulk insert | 1,000,000 | writes/s | 929,748 | 1,333,685 | 39,021 | 1.43× | 23.83× | 34.18× |
| Random point reads, 100% hits | 250,000 | queries/s | 545,979 | 496,901 | 140,608 | 0.91× | 3.88× | 3.53× |
| Mixed point reads, 90% hits | 250,000 | queries/s | 614,409 | 511,015 | 153,752 | 0.83× | 4.00× | 3.32× |
| Full forward traversal | 1,000,000 | rows/s | 2,853,716 | 2,963,221 | 2,317,833 | 1.04× | 1.23× | 1.28× |
| Full backward traversal | 1,000,000 | rows/s | 2,805,170 | 3,298,206 | 2,248,659 | 1.18× | 1.25× | 1.47× |
| Bounded range reads, 1,000 rows per query | 1,000,000 | rows/s | 2,638,050 | 2,586,140 | 2,497,322 | 0.98× | 1.06× | 1.04× |
| Parallel point reads, 4 readers | 400,000 | queries/s | 1,421,843 | 1,556,384 | 194,528 | 1.09× | 7.31× | 8.00× |
| Prefix traversal | 1,000,000 | rows/s | 2,646,280 | 2,164,745 | 2,186,817 | 0.82× | 1.21× | 0.99× |
| Random update | 250,000 | writes/s | 42,872 | 56,162 | 39,183 | 1.31× | 1.09× | 1.43× |
| Random delete | 100,000 | writes/s | 104,979 | 166,472 | 30,034 | 1.59× | 3.50× | 5.54× |

## Elapsed time and variability

Milliseconds per workload, shown as median (minimum–maximum). All trials are included. A dagger (†) marks the 16 series where the slowest trial took more than 1.5 times as long as the fastest. Small differences in medians can fall within this variation.

| Workload | DBreeze .NET | DBreeze Rust | SQLite |
| --- | ---: | ---: | ---: |
| Sequential bulk insert | 557.8 (539.7–634.5) | 425.3 (369.4–1,018.6) † | 2,351.8 (2,184.6–2,771.2) |
| Sequential insert, batches of 1,000 | 13,802.6 (13,759.3–13,895.2) | 14,184.7 (13,567.2–41,121.5) † | 4,528.8 (4,452.3–5,063.0) |
| Parallel insert, 20 writers, batches of 50 | 12,673.8 (12,579.4–12,720.5) | 12,780.6 (12,630.2–12,963.2) | 12,145.6 (10,113.3–25,923.4) † |
| Random bulk insert | 1,075.6 (1,020.1–1,187.1) | 749.8 (681.6–1,689.0) † | 25,627.0 (24,208.2–30,396.5) |
| Random point reads, 100% hits | 457.9 (435.4–554.8) | 503.1 (493.3–1,144.7) † | 1,778.0 (1,636.2–1,901.8) |
| Mixed point reads, 90% hits | 406.9 (394.5–459.7) | 489.2 (447.8–899.5) † | 1,626.0 (1,509.4–1,790.7) |
| Full forward traversal | 350.4 (345.0–355.3) | 337.5 (314.2–648.1) † | 431.4 (405.5–829.5) † |
| Full backward traversal | 356.5 (348.6–363.4) | 303.2 (291.8–608.8) † | 444.7 (411.9–506.9) |
| Bounded range reads, 1,000 rows per query | 379.1 (366.6–381.8) | 386.7 (378.5–818.4) † | 400.4 (375.9–484.9) |
| Parallel point reads, 4 readers | 281.3 (268.9–296.3) | 257.0 (247.5–464.9) † | 2,056.3 (1,884.1–2,538.8) |
| Prefix traversal | 377.9 (373.2–455.4) | 461.9 (447.7–878.8) † | 457.3 (437.9–577.0) |
| Random update | 5,831.3 (5,754.9–6,081.6) | 4,451.4 (4,152.2–8,219.0) † | 6,380.4 (5,742.4–9,861.1) † |
| Random delete | 952.6 (919.7–1,039.3) | 600.7 (578.7–1,166.1) † | 3,329.5 (3,051.4–5,550.6) † |

## Storage and memory

Median size of each closed database in MiB, including its accompanying files. Updates and deletes start from separate copies of the sequential database. These sizes describe this workload and do not predict long-term churn.

| Workload | DBreeze .NET | DBreeze Rust | SQLite |
| --- | ---: | ---: | ---: |
| Sequential bulk insert | 265.2 | 265.2 | 261.1 |
| Sequential insert, batches of 1,000 | 265.5 | 265.5 | 261.1 |
| Parallel insert, 20 writers, batches of 50 | 54.1 | 54.1 | 52.3 |
| Random bulk insert | 265.2 | 265.2 | 296.5 |
| Prefix traversal | 269.2 | 269.2 | 280.3 |
| Random update | 332.2 | 332.2 | 261.1 |
| Random delete | 271.9 | 271.9 | 261.1 |

Median of the six Windows process peaks in MiB. Each peak covers the whole run, including warm-up and verification. Working set includes resident mapped pages. Private commit measures committed process memory. Neither metric isolates the allocations of an individual operation.

| Engine | Peak working set | Peak private commit |
| --- | ---: | ---: |
| DBreeze .NET | 343.1 | 67.8 |
| DBreeze Rust | 333.1 | 164.0 |
| SQLite | 32.1 | 27.7 |

## Method

The input contains 1,000,000 signed 64-bit keys and 256-byte payloads drawn from deterministic pools of 1,024 values. The permutation seed is 20260826. Both input generators produced identical fixtures. Each measured process first runs the suite on 10,000 rows. The timed rows above use the larger database.

- A bulk insert, random update or delete uses one commit. Batched inserts commit every 1,000 rows. Parallel inserts use 20 writers, each writing 10,000 rows in groups of 50. SQLite keeps all 20 tables in one database.
- Range reads cover 1,000 ranges of 1,000 rows. Prefix reads use 1,000 groups. DBreeze uses a big-endian composite key. SQLite uses a composite primary key with WITHOUT ROWID.
- SQLite uses prepared statements, WAL and synchronous=FULL. DBreeze uses its ordinary disk commits. Operating-system file caches remain enabled.
- Rust and SQLite alternate which process runs first in each pair. The six .NET processes run afterwards with tiered compilation disabled. Time of execution and host activity may affect comparisons. The figures describe one machine.
- The drivers use the Windows x64 Rust release archive (rustc 1.101.0 (4fe83d837 2026-12-22)) and the net8.0 DLL from the DBreeze NuGet package. The .NET SDK was 11.0.101 and the runtime was 8.0.34.

## Correctness and repeatability

All 234 observations matched on operation count, returned count and checksum across the three engines. Process memory was recorded for 18 measured processes. Neither the warm-up nor the separate smoke tests contribute to the headline rates.

<details>
<summary>Build identities and input fingerprints</summary>

| Engine | Version | SHA-256 of the measured library |
| --- | ---: | ---: |
| DBreeze .NET | 1.150.2026.1229 | bbbef70cef58a911d8c430ec7c482b8185abba13f54a11c23fded09af33286e6 |
| DBreeze Rust | 0.118.0 | 6334609978be0fefe3540468b5a1bc3ab6db415647fb4677565285b8fedd96ec |
| SQLite | 3.55.0 | 1f6993a4eb45403b6bf7145a1f08193634aea21b69b84ee8ce5ce2861e7ac94d |

- 10,000-row fixture SHA-256 `b6f6bf42bf60b872ea20dcc3a739928905c11336f0b05876f7b505dbc3463f99`
- 1,000,000-row fixture SHA-256 `defbc8e3ca9fcc241ebd6e93c91d054560f15634889ae8046a55c316ffed450d`
- Measurement window from 2026-12-29T17:00:37+01:00 to 2026-12-29T17:17:06+01:00

</details>

<details>
<summary>Returned counts and checksums</summary>

| Workload | Returned | Checksum |
| --- | ---: | ---: |
| Sequential bulk insert | 1000000 | -7139303159362386508 |
| Sequential insert, batches of 1,000 | 1000000 | -7139303159362386508 |
| Parallel insert, 20 writers, batches of 50 | 200000 | 3130150519115716829 |
| Random bulk insert | 1000000 | -7139303159362386508 |
| Random point reads, 100% hits | 250000 | 8408904680701277393 |
| Mixed point reads, 90% hits | 225000 | -2449998263300648383 |
| Full forward traversal | 1000000 | -7139303159362386508 |
| Full backward traversal | 1000000 | -7139303159362386508 |
| Bounded range reads, 1,000 rows per query | 1000000 | -7139303159362386508 |
| Parallel point reads, 4 readers | 400000 | -7102170047071704028 |
| Prefix traversal | 1000000 | -332110516311764940 |
| Random update | 250000 | -5216091695499725033 |
| Random delete | 100000 | 19827219482965 |

</details>

<details>
<summary>All elapsed times in execution order, milliseconds</summary>

| Workload | Engine | Run 1 | Run 2 | Run 3 | Run 4 | Run 5 | Run 6 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Sequential bulk insert | DBreeze .NET | 564.72 | 565.44 | 550.94 | 634.46 | 539.68 | 550.88 |
| Sequential bulk insert | DBreeze Rust | 447.51 | 403.06 | 846.31 | 372.36 | 369.42 | 1,018.62 |
| Sequential bulk insert | SQLite | 2,771.19 | 2,729.58 | 2,379.59 | 2,313.61 | 2,324.07 | 2,184.62 |
| Sequential insert, batches of 1,000 | DBreeze .NET | 13,763.69 | 13,793.80 | 13,811.41 | 13,895.23 | 13,854.73 | 13,759.27 |
| Sequential insert, batches of 1,000 | DBreeze Rust | 13,567.15 | 14,351.31 | 15,225.24 | 14,018.03 | 13,739.19 | 41,121.54 |
| Sequential insert, batches of 1,000 | SQLite | 4,677.25 | 5,063.04 | 4,540.62 | 4,452.25 | 4,516.94 | 4,484.44 |
| Parallel insert, 20 writers, batches of 50 | DBreeze .NET | 12,635.55 | 12,720.48 | 12,713.66 | 12,712.03 | 12,579.41 | 12,602.80 |
| Parallel insert, 20 writers, batches of 50 | DBreeze Rust | 12,630.24 | 12,963.15 | 12,790.65 | 12,746.98 | 12,770.52 | 12,793.17 |
| Parallel insert, 20 writers, batches of 50 | SQLite | 25,923.40 | 11,089.80 | 15,125.44 | 13,132.95 | 10,113.28 | 11,158.22 |
| Random bulk insert | DBreeze .NET | 1,083.82 | 1,085.03 | 1,067.30 | 1,187.08 | 1,020.08 | 1,052.78 |
| Random bulk insert | DBreeze Rust | 1,016.21 | 1,689.01 | 750.08 | 681.56 | 697.88 | 749.52 |
| Random bulk insert | SQLite | 28,178.13 | 30,396.52 | 24,581.38 | 24,208.22 | 25,347.85 | 25,906.25 |
| Random point reads, 100% hits | DBreeze .NET | 457.95 | 457.84 | 469.12 | 554.81 | 435.40 | 436.62 |
| Random point reads, 100% hits | DBreeze Rust | 647.17 | 1,144.65 | 495.82 | 493.29 | 510.41 | 495.83 |
| Random point reads, 100% hits | SQLite | 1,818.78 | 1,901.83 | 1,636.20 | 1,640.98 | 1,809.61 | 1,746.38 |
| Mixed point reads, 90% hits | DBreeze .NET | 408.16 | 395.92 | 405.63 | 459.68 | 394.53 | 417.01 |
| Mixed point reads, 90% hits | DBreeze Rust | 592.70 | 899.50 | 458.27 | 486.68 | 447.76 | 491.76 |
| Mixed point reads, 90% hits | SQLite | 1,731.17 | 1,790.75 | 1,526.48 | 1,509.41 | 1,624.28 | 1,627.72 |
| Full forward traversal | DBreeze .NET | 349.35 | 351.49 | 355.25 | 353.58 | 345.01 | 348.61 |
| Full forward traversal | DBreeze Rust | 512.71 | 648.05 | 331.77 | 325.57 | 314.25 | 343.17 |
| Full forward traversal | SQLite | 457.26 | 453.02 | 409.85 | 405.48 | 407.62 | 829.45 |
| Full backward traversal | DBreeze .NET | 363.36 | 355.99 | 353.54 | 362.76 | 356.98 | 348.64 |
| Full backward traversal | DBreeze Rust | 335.00 | 608.77 | 309.92 | 293.38 | 296.47 | 291.84 |
| Full backward traversal | SQLite | 506.92 | 445.80 | 411.95 | 448.96 | 412.96 | 443.62 |
| Bounded range reads, 1,000 rows per query | DBreeze .NET | 379.70 | 378.43 | 381.68 | 381.76 | 368.80 | 366.61 |
| Bounded range reads, 1,000 rows per query | DBreeze Rust | 436.76 | 818.43 | 391.24 | 382.11 | 378.46 | 381.01 |
| Bounded range reads, 1,000 rows per query | SQLite | 484.90 | 410.59 | 394.34 | 375.88 | 377.31 | 406.52 |
| Parallel point reads, 4 readers | DBreeze .NET | 284.91 | 268.91 | 281.47 | 296.26 | 281.18 | 277.28 |
| Parallel point reads, 4 readers | DBreeze Rust | 264.96 | 464.88 | 251.32 | 247.47 | 262.69 | 251.07 |
| Parallel point reads, 4 readers | SQLite | 2,538.75 | 2,218.66 | 1,933.73 | 1,884.08 | 2,005.58 | 2,106.94 |
| Prefix traversal | DBreeze .NET | 375.43 | 373.19 | 380.34 | 455.45 | 374.74 | 384.44 |
| Prefix traversal | DBreeze Rust | 468.61 | 878.84 | 514.00 | 447.73 | 449.64 | 455.28 |
| Prefix traversal | SQLite | 508.80 | 462.81 | 451.76 | 437.91 | 577.01 | 449.96 |
| Random update | DBreeze .NET | 5,806.22 | 5,817.95 | 5,879.22 | 6,081.63 | 5,754.94 | 5,844.65 |
| Random update | DBreeze Rust | 4,623.67 | 8,218.97 | 4,732.91 | 4,200.36 | 4,152.24 | 4,279.21 |
| Random update | SQLite | 7,312.24 | 9,861.10 | 5,742.39 | 5,809.41 | 5,753.08 | 6,951.36 |
| Random delete | DBreeze .NET | 930.17 | 919.74 | 1,039.27 | 952.14 | 985.13 | 953.00 |
| Random delete | DBreeze Rust | 691.02 | 1,166.11 | 607.66 | 584.54 | 593.74 | 578.65 |
| Random delete | SQLite | 3,516.01 | 5,550.62 | 3,143.04 | 3,052.40 | 3,051.45 | 4,290.11 |

</details>

## Reproduce

Use adjacent DBreeze and DBreezeRust checkouts on Windows x64 with the matching Rust compiler, .NET SDK, Python 3.13 and the NuGet dependency cache. Put the DBreeze release package in Deployment/Nuget. Supply the Windows Rust ZIP and its matching .sha256 file. From the DBreezeRust checkout, run the [release benchmark](https://github.com/hhblaze/DBreezeRust/blob/main/tools/windows-sqlite/run-release.ps1) with the official SQLite ZIP.

```powershell
./tools/windows-sqlite/run-release.ps1 `
    -RustArchive ./dbreeze-0.118.0-x86_64-pc-windows-msvc.zip `
    -SQLiteArchive ./sqlite-dll-win-x64-3550000.zip
```

The runner validates the library identities and both fixture hashes before timing. A failed or incomplete series leaves the existing report in place.
