# DBreeze .NET, DBreeze Rust and SQLite

**Windows x64 disk benchmark**

2026-12-29 · Intel(R) Core(TM) i7-8700 CPU @ 3.20GHz · 12 logical processors · Windows 10.0.26300

**DBreeze .NET 1.150.2026.1229**, **DBreeze Rust 0.118.0** and **SQLite 3.55.0**

This page is updated in place after each release. It covers ordered key–value operations on disk. It does not measure BM25, vector search or background indexing.

## Results at a glance

Across 13 workloads, DBreeze .NET led 4 by median throughput, DBreeze Rust led 7 and SQLite led 2. Each workload has six measured runs per engine.

- **Random bulk insert, one commit.** DBreeze .NET reached 907,027 writes/s, Rust 1,352,622 and SQLite 40,209.
- **Sequential inserts, one commit per 1,000 rows.** DBreeze .NET reached 72,453 writes/s, Rust 71,108 and SQLite 206,419. Choose the row that matches your transaction size.

## Throughput

Rates divide the operation count by median elapsed time. Each ratio divides the first engine’s throughput by the second’s. A ratio above 1.00× favors the first engine.

| Workload | Operations | Unit | DBreeze .NET | DBreeze Rust | SQLite | Rust / .NET | .NET / SQLite | Rust / SQLite |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Sequential bulk insert | 1,000,000 | writes/s | 1,801,424 | 2,631,042 | 346,648 | 1.46× | 5.20× | 7.59× |
| Sequential insert, batches of 1,000 | 1,000,000 | writes/s | 72,453 | 71,108 | 206,419 | 0.98× | 0.35× | 0.34× |
| Parallel insert, 20 writers, batches of 50 | 200,000 | writes/s | 16,292 | 16,111 | 15,211 | 0.99× | 1.07× | 1.06× |
| Random bulk insert | 1,000,000 | writes/s | 907,027 | 1,352,622 | 40,209 | 1.49× | 22.56× | 33.64× |
| Random point reads, 100% hits | 250,000 | queries/s | 538,254 | 499,228 | 152,049 | 0.93× | 3.54× | 3.28× |
| Mixed point reads, 90% hits | 250,000 | queries/s | 611,480 | 526,872 | 168,112 | 0.86× | 3.64× | 3.13× |
| Full forward traversal | 1,000,000 | rows/s | 2,720,401 | 3,099,077 | 2,474,912 | 1.14× | 1.10× | 1.25× |
| Full backward traversal | 1,000,000 | rows/s | 2,671,182 | 3,420,398 | 2,386,218 | 1.28× | 1.12× | 1.43× |
| Bounded range reads, 1,000 rows per query | 1,000,000 | rows/s | 2,535,979 | 2,651,664 | 2,672,539 | 1.05× | 0.95× | 0.99× |
| Parallel point reads, 4 readers | 400,000 | queries/s | 1,411,135 | 1,427,092 | 211,114 | 1.01× | 6.68× | 6.76× |
| Prefix traversal | 1,000,000 | rows/s | 2,513,536 | 2,303,878 | 2,327,959 | 0.92× | 1.08× | 0.99× |
| Random update | 250,000 | writes/s | 41,682 | 57,711 | 43,238 | 1.38× | 0.96× | 1.33× |
| Random delete | 100,000 | writes/s | 103,657 | 162,703 | 31,598 | 1.57× | 3.28× | 5.15× |

## Elapsed time and variability

Milliseconds per workload, shown as median (minimum–maximum). All trials are included. A dagger (†) marks the 12 series where the slowest trial took more than 1.5 times as long as the fastest. Small differences in medians can fall within this variation.

| Workload | DBreeze .NET | DBreeze Rust | SQLite |
| --- | ---: | ---: | ---: |
| Sequential bulk insert | 555.1 (544.3–652.6) | 380.1 (358.1–600.7) † | 2,884.8 (2,355.4–4,067.5) † |
| Sequential insert, batches of 1,000 | 13,802.1 (13,748.2–13,930.1) | 14,063.2 (13,670.4–14,218.1) | 4,844.5 (4,673.6–5,215.0) |
| Parallel insert, 20 writers, batches of 50 | 12,275.8 (12,187.2–12,336.0) | 12,414.0 (12,337.9–12,466.1) | 13,148.4 (10,641.8–18,917.3) † |
| Random bulk insert | 1,102.5 (1,070.7–1,185.0) | 739.3 (682.3–1,227.3) † | 24,870.3 (24,194.7–30,624.3) |
| Random point reads, 100% hits | 464.5 (426.5–541.6) | 500.8 (489.1–870.7) † | 1,644.2 (1,591.3–2,501.9) † |
| Mixed point reads, 90% hits | 408.8 (401.4–438.8) | 474.5 (452.0–698.4) † | 1,487.1 (1,445.5–2,161.3) |
| Full forward traversal | 367.6 (359.2–380.3) | 322.7 (312.0–459.0) | 404.1 (390.5–597.4) † |
| Full backward traversal | 374.4 (361.0–399.0) | 292.4 (276.2–429.8) † | 419.1 (409.3–602.5) |
| Bounded range reads, 1,000 rows per query | 394.3 (386.2–407.7) | 377.1 (367.0–583.8) † | 374.2 (367.5–520.7) |
| Parallel point reads, 4 readers | 283.5 (259.1–300.7) | 280.3 (273.3–373.0) | 1,894.7 (1,869.6–2,869.2) † |
| Prefix traversal | 397.8 (381.1–409.3) | 434.1 (418.8–793.7) † | 429.6 (424.9–525.1) |
| Random update | 5,997.7 (5,927.7–6,105.4) | 4,332.0 (4,242.0–6,248.6) | 5,781.9 (5,686.4–7,005.6) |
| Random delete | 964.7 (921.6–1,068.3) | 614.6 (578.7–777.3) | 3,164.8 (3,067.3–3,643.3) |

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
| DBreeze .NET | 343.2 | 68.0 |
| DBreeze Rust | 333.4 | 164.3 |
| SQLite | 32.2 | 27.7 |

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
| DBreeze Rust | 0.118.0 | 967056a96c231f6bc642dfa39a37743ac65bffe7c63a0428e2bb3d7f149f04e5 |
| SQLite | 3.55.0 | 1f6993a4eb45403b6bf7145a1f08193634aea21b69b84ee8ce5ce2861e7ac94d |

- 10,000-row fixture SHA-256 `b6f6bf42bf60b872ea20dcc3a739928905c11336f0b05876f7b505dbc3463f99`
- 1,000,000-row fixture SHA-256 `defbc8e3ca9fcc241ebd6e93c91d054560f15634889ae8046a55c316ffed450d`
- Measurement window from 2026-12-29T08:43:23+01:00 to 2026-12-29T08:58:56+01:00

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
| Sequential bulk insert | DBreeze .NET | 545.67 | 546.74 | 652.62 | 573.60 | 563.49 | 544.30 |
| Sequential bulk insert | DBreeze Rust | 600.75 | 371.06 | 391.00 | 368.22 | 389.09 | 358.09 |
| Sequential bulk insert | SQLite | 4,067.47 | 3,018.34 | 2,785.41 | 2,984.13 | 2,669.77 | 2,355.41 |
| Sequential insert, batches of 1,000 | DBreeze .NET | 13,930.09 | 13,781.04 | 13,823.16 | 13,896.20 | 13,748.21 | 13,768.74 |
| Sequential insert, batches of 1,000 | DBreeze Rust | 14,218.06 | 14,169.72 | 13,670.42 | 14,051.87 | 13,717.04 | 14,074.54 |
| Sequential insert, batches of 1,000 | SQLite | 5,215.00 | 4,971.10 | 4,717.93 | 4,673.62 | 4,685.00 | 5,044.47 |
| Parallel insert, 20 writers, batches of 50 | DBreeze .NET | 12,188.82 | 12,274.24 | 12,326.55 | 12,187.19 | 12,277.44 | 12,335.98 |
| Parallel insert, 20 writers, batches of 50 | DBreeze Rust | 12,466.07 | 12,443.13 | 12,357.80 | 12,337.93 | 12,411.00 | 12,416.95 |
| Parallel insert, 20 writers, batches of 50 | SQLite | 18,917.28 | 11,785.43 | 16,334.03 | 12,072.33 | 10,641.82 | 14,224.41 |
| Random bulk insert | DBreeze .NET | 1,110.40 | 1,107.04 | 1,070.66 | 1,081.51 | 1,184.99 | 1,097.97 |
| Random bulk insert | DBreeze Rust | 1,227.28 | 756.97 | 721.64 | 829.24 | 700.60 | 682.32 |
| Random bulk insert | SQLite | 30,624.30 | 24,838.31 | 24,902.30 | 25,933.82 | 24,195.76 | 24,194.65 |
| Random point reads, 100% hits | DBreeze .NET | 541.56 | 454.90 | 474.21 | 474.03 | 426.49 | 430.45 |
| Random point reads, 100% hits | DBreeze Rust | 870.73 | 504.45 | 497.09 | 489.12 | 496.71 | 507.81 |
| Random point reads, 100% hits | SQLite | 2,501.92 | 1,726.70 | 1,613.33 | 1,591.30 | 1,675.08 | 1,602.28 |
| Mixed point reads, 90% hits | DBreeze .NET | 438.82 | 408.95 | 408.74 | 411.39 | 401.38 | 408.18 |
| Mixed point reads, 90% hits | DBreeze Rust | 698.38 | 452.00 | 480.39 | 468.61 | 481.16 | 467.46 |
| Mixed point reads, 90% hits | SQLite | 2,161.27 | 1,496.65 | 1,495.75 | 1,478.45 | 1,445.52 | 1,446.34 |
| Full forward traversal | DBreeze .NET | 380.33 | 359.21 | 374.53 | 370.73 | 364.46 | 362.13 |
| Full forward traversal | DBreeze Rust | 458.98 | 312.00 | 335.06 | 315.43 | 327.92 | 317.44 |
| Full forward traversal | SQLite | 597.36 | 399.02 | 409.09 | 411.34 | 390.54 | 397.50 |
| Full backward traversal | DBreeze .NET | 399.01 | 373.34 | 378.30 | 375.39 | 364.29 | 361.02 |
| Full backward traversal | DBreeze Rust | 429.80 | 288.49 | 297.72 | 276.22 | 281.60 | 296.23 |
| Full backward traversal | SQLite | 602.49 | 420.94 | 413.92 | 417.21 | 437.23 | 409.35 |
| Bounded range reads, 1,000 rows per query | DBreeze .NET | 395.68 | 391.74 | 406.49 | 407.70 | 386.18 | 392.97 |
| Bounded range reads, 1,000 rows per query | DBreeze Rust | 583.79 | 379.55 | 385.92 | 371.93 | 374.70 | 366.96 |
| Bounded range reads, 1,000 rows per query | SQLite | 520.68 | 367.53 | 374.73 | 368.88 | 373.62 | 459.49 |
| Parallel point reads, 4 readers | DBreeze .NET | 300.65 | 291.08 | 259.06 | 290.62 | 276.30 | 274.23 |
| Parallel point reads, 4 readers | DBreeze Rust | 373.00 | 280.52 | 285.33 | 278.15 | 280.06 | 273.33 |
| Parallel point reads, 4 readers | SQLite | 2,869.20 | 1,977.19 | 1,903.65 | 1,869.57 | 1,885.77 | 1,873.10 |
| Prefix traversal | DBreeze .NET | 385.59 | 381.05 | 408.13 | 409.28 | 403.63 | 392.06 |
| Prefix traversal | DBreeze Rust | 661.42 | 424.24 | 418.77 | 418.95 | 443.86 | 793.67 |
| Prefix traversal | SQLite | 512.82 | 525.07 | 430.44 | 428.69 | 424.95 | 425.99 |
| Random update | DBreeze .NET | 6,066.67 | 6,007.45 | 5,927.67 | 6,105.45 | 5,987.99 | 5,962.64 |
| Random update | DBreeze Rust | 6,248.55 | 4,318.99 | 4,286.85 | 4,242.04 | 4,346.08 | 4,344.94 |
| Random update | SQLite | 7,005.56 | 6,323.03 | 5,785.23 | 5,686.42 | 5,778.59 | 5,740.11 |
| Random delete | DBreeze .NET | 1,068.28 | 964.27 | 921.62 | 960.17 | 1,017.00 | 965.17 |
| Random delete | DBreeze Rust | 777.31 | 644.77 | 626.40 | 602.83 | 578.65 | 592.05 |
| Random delete | SQLite | 3,643.28 | 3,457.92 | 3,195.11 | 3,067.30 | 3,134.46 | 3,114.21 |

</details>

## Reproduce

Use adjacent DBreeze and DBreezeRust checkouts on Windows x64 with the matching Rust compiler, .NET SDK, Python 3.13 and the NuGet dependency cache. Put the DBreeze release package in Deployment/Nuget. Supply the Windows Rust ZIP and its matching .sha256 file. From the DBreezeRust checkout, run the [release benchmark](https://github.com/hhblaze/DBreezeRust/blob/main/tools/windows-sqlite/run-release.ps1) with the official SQLite ZIP.

```powershell
./tools/windows-sqlite/run-release.ps1 `
    -RustArchive ./dbreeze-0.118.0-x86_64-pc-windows-msvc.zip `
    -SQLiteArchive ./sqlite-dll-win-x64-3550000.zip
```

The runner validates the library identities and both fixture hashes before timing. A failed or incomplete series leaves the existing report in place.
