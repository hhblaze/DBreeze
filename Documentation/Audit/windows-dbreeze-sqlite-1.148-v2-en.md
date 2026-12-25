# DBreeze .NET 1.148 vs. SQLite 3.55.0

Windows x64 · Benchmark v2 · December 25, 2026

[Interactive HTML report with CSV download](windows-dbreeze-sqlite-1.148-v2-en.html)

The benchmark includes 474 observations, with six timed trials per engine and workload after warm-up. Throughput uses the median elapsed time. The † mark identifies results where the slowest trial took more than 1.5 times as long as the fastest.

[Disk benchmarks](#disk-benchmarks) · [Write strategies](#write-strategies) · [DBreeze API on disk](#dbreeze-api-on-disk) · [DBreeze API in memory](#dbreeze-api-in-memory) · [Read behavior](#read-behavior) · [Methodology](#methodology)

## DBreeze .NET 1.148 compared with v1

Medians from two separate benchmark runs. The current build includes LianaTrie and HNSW optimizations.

| Operation | v1 | v2 | v2 / v1 |
| --- | ---: | ---: | ---: |
| Sequential Insert · 1 million keys | 1,755,553 writes/s | 1,752,607 writes/s | 1.00× |
| Random Insert · 1 million keys | 955,894 writes/s | 904,974 writes/s | 0.95× |
| Random Update · 250,000 keys | 14,747 writes/s | 40,203 writes/s | 2.73× |
| Random Delete · 100,000 keys | 29,418 writes/s | 105,404 writes/s | 3.58× |
| Point Select · 1 million keys | 456,805 queries/s | 460,922 queries/s | 1.01× |
| Select with four readers · 1 million keys | 805,858 queries/s | 698,491 queries/s | 0.87× |
| HNSW · disk graph build | 541 vectors/s | 4,530 vectors/s | 8.38× |
| HNSW · disk Top-10 | 521 queries/s | 2,636 queries/s | 5.06× |
| HNSW · in-memory graph build | 557 vectors/s | 4,736 vectors/s | 8.50× |
| HNSW · in-memory Top-10 | 539 queries/s | 2,903 queries/s | 5.38× |

## Disk benchmarks

The main table contains Int64 keys and 256-byte values. Read workloads use a table populated in key order. Ratios compare throughput. A ratio of 2.00× means that DBreeze .NET processes twice as many operations per second as SQLite.

### Writes and deletes

| Operation | Workload | Unit | DBreeze .NET | SQLite | DBreeze / SQLite |
| --- | --- | --- | ---: | ---: | ---: |
| Sequential Insert | 1,000,000 keys | writes/s | **1,752,607** | 253,897 | 6.90× |
| Batched Insert | 1,000 × 1,000 | writes/s | 71,969 | **176,358** | 0.41× |
| Random Insert | 1,000,000 keys | writes/s | **904,974** | 34,817 | 25.99× |
| Random Update | 250,000 keys | writes/s | **40,203** | 36,672 | 1.10× |
| Random Delete | 100,000 keys | writes/s | **105,404**† | 27,599 | 3.82× |

### Point reads

| Operation | Workload | Unit | DBreeze .NET | SQLite | DBreeze / SQLite |
| --- | --- | --- | ---: | ---: | ---: |
| Point Select · hits only | 250,000 queries | queries/s | **460,922** | 118,026 | 3.91× |
| Point Select · 90% hits | 250,000 queries | queries/s | **491,927** | 123,356 | 3.99× |

### Range queries and scans

| Operation | Workload | Unit | DBreeze .NET | SQLite | DBreeze / SQLite |
| --- | --- | --- | ---: | ---: | ---: |
| Range query · 1,000 rows | 1,000 ranges | rows/s | **2,323,281** | 1,418,848 | 1.64× |
| Prefix scan · compound key | 1,000 prefixes | rows/s | **2,165,407**† | 1,314,821 | 1.65× |
| SelectForward | 1,000,000 rows | rows/s | **2,462,075** | 1,361,305 | 1.81× |
| SelectBackward | 1,000,000 rows | rows/s | **2,029,506** | 1,347,982 | 1.51× |

### Concurrent operations

| Operation | Workload | Unit | DBreeze .NET | SQLite | DBreeze / SQLite |
| --- | --- | --- | ---: | ---: | ---: |
| Point Select · four readers | 4 × 100,000 | queries/s | **698,491** | 111,011 | 6.29× |
| Insert · 20 writers | 20 × 10,000 | writes/s | **15,847** | 11,771† | 1.35× |

<details>
<summary>Six trials per workload · Disk benchmarks</summary>

**Sequential Insert**

An empty table receives Int64 keys from 0 to 999,999 in ascending order with one commit.

- **DBreeze .NET** 545.22 · 574.71 · 566.45 · 605.08 · 543.80 · 640.72 ms · 265.17 MiB
- **SQLite** 4,061.14 · 3,822.98 · 4,239.79 · 3,853.54 · 3,836.93 · 4,023.67 ms · 261.08 MiB

**Batched Insert**

Sequential writes into an empty table with one transaction per 1,000 records.

- **DBreeze .NET** 13,898.60 · 13,806.83 · 14,225.96 · 13,891.04 · 14,056.12 · 13,886.19 ms · 265.49 MiB
- **SQLite** 5,655.47 · 5,744.30 · 5,685.12 · 5,648.54 · 5,643.46 · 5,760.43 ms · 261.08 MiB

**Random Insert**

One permutation without duplicates. Calls Insert directly for each key in that order, then commits once.

- **DBreeze .NET** 955.89 · 1,089.89 · 1,229.23 · 1,071.11 · 1,203.20 · 1,120.12 ms · 265.18 MiB
- **SQLite** 28,007.47 · 28,515.88 · 33,530.60 · 29,103.57 · 28,152.35 · 28,927.58 ms · 296.51 MiB

**Random Update**

Updates the first 250,000 keys from the permutation with values of the same length. DBreeze uses Insert and SQLite uses UPDATE. Both commit once.

- **DBreeze .NET** 5,965.62 · 5,940.22 · 6,853.91 · 7,202.51 · 5,930.62 · 6,471.35 ms · 332.20 MiB
- **SQLite** 6,527.72 · 7,000.34 · 6,818.01 · 6,816.52 · 6,932.95 · 6,677.09 ms · 261.08 MiB

**Random Delete**

Deletes the first 100,000 keys from the permutation. DBreeze uses RemoveKey and SQLite uses DELETE. Both commit once.

- **DBreeze .NET** 1,005.99 · 926.04 · 947.87 · 1,921.95 · 931.30 · 949.59 ms · 271.91 MiB
- **SQLite** 3,571.90 · 3,466.80 · 3,674.68 · 3,556.20 · 3,678.67 · 3,828.77 ms · 261.08 MiB

**Point Select · hits only**

Looks up existing keys in random order and reads the entire 256-byte value.

- **DBreeze .NET** 588.59 · 527.91 · 587.98 · 529.28 · 531.55 · 553.23 ms · 265.17 MiB
- **SQLite** 2,038.89 · 2,085.99 · 2,050.50 · 2,885.97 · 2,150.35 · 2,168.74 ms · 261.08 MiB

**Point Select · 90% hits**

Every tenth query uses a missing key. The queries return 225,000 records in total.

- **DBreeze .NET** 517.72 · 487.18 · 628.06 · 494.53 · 498.69 · 525.31 ms · 265.17 MiB
- **SQLite** 1,857.51 · 2,074.48 · 1,968.48 · 2,081.46 · 1,978.85 · 2,451.82 ms · 261.08 MiB

**Range query · 1,000 rows**

Reads 1,000 ranges with inclusive endpoints. Throughput counts rows returned per second.

- **DBreeze .NET** 431.45 · 429.41 · 480.73 · 533.58 · 420.32 · 417.83 ms · 265.17 MiB
- **SQLite** 701.64 · 707.95 · 693.34 · 692.79 · 708.50 · 709.52 ms · 261.08 MiB

**Prefix scan · compound key**

Reads 1,000 groups of 1,000 rows each. DBreeze uses a four-byte group ID and an eight-byte item ID in big-endian order. SQLite uses a (group_id, item_id) primary key in a WITHOUT ROWID table.

- **DBreeze .NET** 475.23 · 433.21 · 781.96 · 612.06 · 437.20 · 448.39 ms · 269.24 MiB
- **SQLite** 763.21 · 767.15 · 757.91 · 754.84 · 804.49 · 751.36 ms · 280.28 MiB

**SelectForward**

Scans all keys in ascending order, loads all values, and verifies the order and checksum.

- **DBreeze .NET** 395.78 · 405.61 · 442.96 · 406.55 · 405.77 · 421.81 ms · 265.17 MiB
- **SQLite** 725.26 · 818.26 · 715.12 · 715.96 · 747.73 · 743.92 ms · 261.08 MiB

**SelectBackward**

Scans all keys in descending order and checks the keys and values.

- **DBreeze .NET** 465.44 · 504.36 · 483.01 · 553.54 · 488.56 · 496.90 ms · 265.17 MiB
- **SQLite** 733.60 · 715.10 · 732.53 · 750.09 · 753.60 · 796.24 ms · 261.08 MiB

**Point Select · four readers**

Four workers start together and read disjoint portions of the same permutation from a shared table. Each SQLite worker uses its own connection.

- **DBreeze .NET** 603.19 · 498.54 · 649.18 · 633.84 · 516.74 · 542.13 ms · 265.17 MiB
- **SQLite** 3,498.53 · 3,583.09 · 3,558.77 · 3,724.50 · 3,955.45 · 3,623.38 ms · 261.08 MiB

**Insert · 20 writers**

Twenty workers share one database and each writes to its own table. They insert 50 consecutive records per transaction and run 4,000 transactions in total. The harness verifies every row.

- **DBreeze .NET** 12,582.50 · 12,698.81 · 12,606.11 · 12,635.23 · 12,649.44 · 12,591.22 ms · 54.07 MiB
- **SQLite** 16,854.56 · 19,077.23 · 17,128.07 · 13,204.39 · 11,740.63 · 22,261.53 ms · 52.35 MiB

</details>

## Write strategies

RandomKeySorter (RKS) sorts writes in batches. NoOverwrite disables in-place overwrites. Each throughput ratio uses the corresponding standard DBreeze .NET operation in the first table.

### Write strategies

| Operation | Workload | Unit | DBreeze .NET | vs. standard |
| --- | --- | --- | ---: | ---: |
| Batched Insert · NoOverwrite | 1,000 × 1,000 | writes/s | 63,233 | 0.88× |
| Random Insert · RKS | 1,000,000 keys | writes/s | 463,651 | 0.51× |
| Random Update · RKS | 250,000 keys | writes/s | 56,029 | 1.39× |
| Random Update · RKS + NoOverwrite | 250,000 keys | writes/s | 208,231 | 5.18× |
| Random Delete · sorted keys | 100,000 keys | writes/s | 176,231† | 1.67× |

**Database size after updates.** Combining RKS and NoOverwrite added 11.06 MiB compared with RKS alone. Expand the rows to see timings and database sizes.

<details>
<summary>Six trials per workload · Write strategies</summary>

**Batched Insert · NoOverwrite**

Sequential inserts in separate transactions with in-place overwrites disabled.

- **DBreeze .NET** 15,740.43 · 15,806.33 · 15,822.79 · 15,837.09 · 15,769.59 · 15,847.11 ms · 266.99 MiB

**Random Insert · RKS**

Buffers keys in RandomKeySorter, flushes every 100,000 rows, and commits once.

- **DBreeze .NET** 2,092.66 · 2,276.10 · 2,392.18 · 2,164.26 · 2,149.33 · 2,068.84 ms · 277.77 MiB

**Random Update · RKS**

Updates the same keys through RandomKeySorter. It flushes twice at 100,000 rows and commits the remainder.

- **DBreeze .NET** 4,725.88 · 4,288.44 · 4,556.37 · 5,496.50 · 4,367.51 · 4,286.40 ms · 338.91 MiB

**Random Update · RKS + NoOverwrite**

Disables in-place overwrites before the first change. The row details show the final database size.

- **DBreeze .NET** 1,231.21 · 1,115.83 · 1,260.25 · 1,404.90 · 1,169.97 · 1,167.63 ms · 349.97 MiB

**Random Delete · sorted keys**

Sorts the selected keys in ascending order before deleting. The timer includes sorting. The harness copies the array before timing.

- **DBreeze .NET** 576.72 · 498.86 · 574.40 · 981.74 · 488.92 · 560.47 ms · 271.91 MiB

</details>

## DBreeze API on disk

The main table contains 100,000 keys inserted in a random order. The range and prefix workloads in this section report queries per second. Their counterparts in the first table report rows per second.

### Writes and deletes

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| Sequential Insert | 100,000 keys | writes/s | 1,091,063 |
| Random Insert | 100,000 keys | writes/s | 866,552 |
| Random Update | 25,000 keys | writes/s | 80,081 |
| Random RemoveKey | 10,000 keys | writes/s | 328,397 |

### Point reads

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| Point Select · hits only | 100,000 queries | queries/s | 1,359,532 |
| Point Select · 90% hits | 100,000 queries | queries/s | 1,972,877 |

### Range queries and scans

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| Range query · 32 rows | 3,125 ranges | queries/s | 6,071 |
| Range query · 1,000 rows | 100 ranges | queries/s | 228 |
| Prefix scan · 256 rows | 390 prefixes | queries/s | 883 |
| SelectForward | 100,000 rows | rows/s | 228,114 |
| SelectBackward | 100,000 rows | rows/s | 228,350 |

### Concurrent operations

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| Point Select · four readers | 4 × 25,000 | queries/s | 2,059,637 |
| Insert · four writers | 4 × 25,000 | writes/s | 645,478 |

### Nested tables

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| Nested table · Insert | 25,000 keys | writes/s | 535,078 |
| Nested table · Select | 25,000 queries | queries/s | 367,731 |
| Nested table · SelectForward | 25,000 rows | rows/s | 392,635 |

### WABI text search

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| WABI · index documents | 10,000 documents | docs/s | 23,666 |
| WABI · exact tag search | 200 × 100 IDs | queries/s | 1,125 |
| WABI · substring search | 200 × 100 IDs | queries/s | 1,125 |

### HNSW vector search

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| HNSW · build graph | 10,000 × 32 | vectors/s | 4,530 |
| HNSW · Top-10 search | 200 × 10 IDs | queries/s | 2,636 |

**HNSW Recall@10 was 64.95%.** Of the 2,000 returned positions, 1,299 contained neighbors from the exact top ten. DBreeze .NET returned the same ranked IDs in all disk and memory trials, including v1.

<details>
<summary>Six trials per workload · DBreeze API on disk</summary>

**Sequential Insert**

Writes Int64 keys from 0 to 99,999 in one transaction, including the commit.

- **DBreeze .NET** 91.50 · 95.39 · 102.81 · 87.72 · 91.80 · 88.75 ms

**Random Insert**

Inserts the same keys directly into an empty table in a random permutation without duplicates.

- **DBreeze .NET** 121.67 · 116.25 · 108.18 · 114.55 · 111.08 · 125.82 ms

**Random Update**

Calls Insert on existing keys with new values of the same length. The harness verifies every updated value after the commit.

- **DBreeze .NET** 315.97 · 311.46 · 312.34 · 312.02 · 320.33 · 309.75 ms

**Random RemoveKey**

Deletes previously updated keys. After the commit, the harness checks the remaining count and verifies that every deleted key is absent.

- **DBreeze .NET** 30.60 · 30.43 · 30.13 · 30.47 · 31.83 · 30.10 ms

**Point Select · hits only**

Queries each existing key once in random order and reads the full value.

- **DBreeze .NET** 75.02 · 73.42 · 71.72 · 71.62 · 73.72 · 73.69 ms

**Point Select · 90% hits**

Uses a missing key for every tenth query and reads the values for all hits.

- **DBreeze .NET** 52.44 · 50.63 · 50.24 · 50.18 · 52.51 · 50.74 ms

**Range query · 32 rows**

Uses SelectForwardFromTo on disjoint blocks in a permuted order. The lower endpoint is inclusive and the upper endpoint is exclusive. The queries read 100,000 rows in total.

- **DBreeze .NET** 530.31 · 539.59 · 511.37 · 510.82 · 506.85 · 518.06 ms

**Range query · 1,000 rows**

Uses the same range bounds and block order as the 32-row query. It reads each result in full and returns 100,000 rows in total.

- **DBreeze .NET** 488.25 · 445.17 · 437.54 · 438.36 · 435.60 · 431.56 ms

**Prefix scan · 256 rows**

Calls SelectForwardStartsWith on the seven most significant bytes of the key. It reads all 99,840 rows from complete groups.

- **DBreeze .NET** 471.35 · 476.99 · 431.55 · 436.98 · 436.75 · 445.95 ms

**SelectForward**

Scans all keys in ascending order and reads every value.

- **DBreeze .NET** 450.40 · 442.71 · 440.04 · 431.93 · 436.71 · 433.33 ms

**SelectBackward**

Scans all keys in descending order and reads every value.

- **DBreeze .NET** 456.19 · 457.20 · 438.63 · 432.83 · 437.22 · 436.90 ms

**Point Select · four readers**

Four concurrent readers share a table. Each reads one quarter of the permutation. The timer includes thread startup.

- **DBreeze .NET** 50.69 · 48.88 · 48.23 · 52.54 · 48.18 · 48.23 ms

**Insert · four writers**

Each worker writes to its own empty table in one database. The timer includes thread startup and all four commits.

- **DBreeze .NET** 164.24 · 166.18 · 150.73 · 149.25 · 147.53 · 159.12 ms

**Nested table · Insert**

Opens two levels of nesting and inserts shuffled Int32 keys with Int32 values into the inner table, then commits once.

- **DBreeze .NET** 47.98 · 46.35 · 47.91 · 45.31 · 45.57 · 47.10 ms

**Nested table · Select**

Reads the same keys in a different permutation through the open inner table.

- **DBreeze .NET** 67.87 · 68.10 · 67.42 · 67.17 · 70.32 · 68.43 ms

**Nested table · SelectForward**

Scans all values in one nested table after the point queries.

- **DBreeze .NET** 63.51 · 64.50 · 63.26 · 62.76 · 66.05 · 63.83 ms

**WABI · index documents**

Indexes short synthetic documents synchronously and commits. Each document has a word for substring search and an exact tag.

- **DBreeze .NET** 478.95 · 414.94 · 423.12 · 421.98 · 449.63 · 413.42 ms

**WABI · exact tag search**

Runs two passes of 100 queries for exact tags tag000 through tag099. Each query returns 100 IDs, all of which are read.

- **DBreeze .NET** 214.57 · 163.19 · 186.27 · 180.25 · 175.32 · 168.51 ms

**WABI · substring search**

Searches for six characters inside a word, such as de042e in code042end. Each of the two passes runs 100 queries and reads every returned ID.

- **DBreeze .NET** 206.78 · 167.01 · 173.18 · 179.75 · 175.95 · 208.16 ms

**HNSW · build graph**

Builds and commits the graph in one call with 10,000 float32 vectors of 32 dimensions. It uses one worker with quantization disabled.

- **DBreeze .NET** 2,395.52 · 2,169.60 · 2,218.63 · 2,196.85 · 2,398.96 · 2,140.63 ms

**HNSW · Top-10 search**

Runs 200 new queries from the same distribution in a separate transaction and records ten IDs per query. Recall@10 uses an exhaustive cosine-similarity search as the reference.

- **DBreeze .NET** 75.65 · 75.41 · 81.46 · 82.59 · 74.85 · 76.12 ms

</details>

## DBreeze API in memory

These trials use the same input, batch sizes, and queries as the disk API section. Each process creates a new MEMORY database. This configuration measures writes without disk persistence.

### Writes and deletes

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| Sequential Insert | 100,000 keys | writes/s | 2,469,785 |
| Random Insert | 100,000 keys | writes/s | 1,520,116 |
| Random Update | 25,000 keys | writes/s | 310,084† |
| Random RemoveKey | 10,000 keys | writes/s | 1,222,823† |

### Point reads

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| Point Select · hits only | 100,000 queries | queries/s | 2,580,362 |
| Point Select · 90% hits | 100,000 queries | queries/s | 3,019,816 |

### Range queries and scans

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| Range query · 32 rows | 3,125 ranges | queries/s | 47,906 |
| Range query · 1,000 rows | 100 ranges | queries/s | 2,656 |
| Prefix scan · 256 rows | 390 prefixes | queries/s | 9,854 |
| SelectForward | 100,000 rows | rows/s | 2,844,521 |
| SelectBackward | 100,000 rows | rows/s | 2,703,437 |

### Concurrent operations

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| Point Select · four readers | 4 × 25,000 | queries/s | 2,548,777 |
| Insert · four writers | 4 × 25,000 | writes/s | 3,097,510 |

### Nested tables

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| Nested table · Insert | 25,000 keys | writes/s | 2,412,452† |
| Nested table · Select | 25,000 queries | queries/s | 2,529,596 |
| Nested table · SelectForward | 25,000 rows | rows/s | 4,170,490† |

### WABI text search

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| WABI · index documents | 10,000 documents | docs/s | 31,689 |
| WABI · exact tag search | 200 × 100 IDs | queries/s | 1,813 |
| WABI · substring search | 200 × 100 IDs | queries/s | 1,850 |

### HNSW vector search

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| HNSW · build graph | 10,000 × 32 | vectors/s | 4,736 |
| HNSW · Top-10 search | 200 × 10 IDs | queries/s | 2,903 |

<details>
<summary>Six trials per workload · DBreeze API in memory</summary>

**Sequential Insert**

Writes Int64 keys from 0 to 99,999 in one transaction, including the commit.

- **DBreeze .NET** 45.84 · 40.30 · 42.82 · 39.14 · 40.68 · 40.04 ms

**Random Insert**

Inserts the same keys directly into an empty table in a random permutation without duplicates.

- **DBreeze .NET** 71.11 · 62.97 · 76.87 · 61.10 · 65.67 · 65.89 ms

**Random Update**

Calls Insert on existing keys with new values of the same length. The harness verifies every updated value after the commit.

- **DBreeze .NET** 83.52 · 84.68 · 77.36 · 77.73 · 61.90 · 93.67 ms

**Random RemoveKey**

Deletes previously updated keys. After the commit, the harness checks the remaining count and verifies that every deleted key is absent.

- **DBreeze .NET** 8.11 · 7.78 · 8.24 · 12.85 · 7.71 · 10.39 ms

**Point Select · hits only**

Queries each existing key once in random order and reads the full value.

- **DBreeze .NET** 42.04 · 36.17 · 41.77 · 36.58 · 38.63 · 38.88 ms

**Point Select · 90% hits**

Uses a missing key for every tenth query and reads the values for all hits.

- **DBreeze .NET** 33.90 · 30.39 · 33.61 · 31.15 · 32.62 · 33.75 ms

**Range query · 32 rows**

Uses SelectForwardFromTo on disjoint blocks in a permuted order. The lower endpoint is inclusive and the upper endpoint is exclusive. The queries read 100,000 rows in total.

- **DBreeze .NET** 67.81 · 65.26 · 65.20 · 64.65 · 63.06 · 69.96 ms

**Range query · 1,000 rows**

Uses the same range bounds and block order as the 32-row query. It reads each result in full and returns 100,000 rows in total.

- **DBreeze .NET** 37.31 · 38.39 · 37.99 · 36.72 · 37.17 · 40.30 ms

**Prefix scan · 256 rows**

Calls SelectForwardStartsWith on the seven most significant bytes of the key. It reads all 99,840 rows from complete groups.

- **DBreeze .NET** 39.29 · 41.61 · 39.87 · 39.10 · 38.85 · 44.40 ms

**SelectForward**

Scans all keys in ascending order and reads every value.

- **DBreeze .NET** 34.17 · 35.31 · 34.77 · 35.82 · 35.00 · 37.76 ms

**SelectBackward**

Scans all keys in descending order and reads every value.

- **DBreeze .NET** 36.61 · 37.37 · 36.51 · 42.68 · 35.43 · 39.04 ms

**Point Select · four readers**

Four concurrent readers share a table. Each reads one quarter of the permutation. The timer includes thread startup.

- **DBreeze .NET** 39.95 · 38.41 · 40.25 · 38.21 · 38.52 · 40.89 ms

**Insert · four writers**

Each worker writes to its own empty table in one database. The timer includes thread startup and all four commits.

- **DBreeze .NET** 33.12 · 32.66 · 31.91 · 28.69 · 27.38 · 38.17 ms

**Nested table · Insert**

Opens two levels of nesting and inserts shuffled Int32 keys with Int32 values into the inner table, then commits once.

- **DBreeze .NET** 10.13 · 9.79 · 10.72 · 14.97 · 9.69 · 10.60 ms

**Nested table · Select**

Reads the same keys in a different permutation through the open inner table.

- **DBreeze .NET** 10.79 · 8.96 · 10.02 · 10.61 · 9.28 · 9.75 ms

**Nested table · SelectForward**

Scans all values in one nested table after the point queries.

- **DBreeze .NET** 6.08 · 5.74 · 5.91 · 6.70 · 5.62 · 8.99 ms

**WABI · index documents**

Indexes short synthetic documents synchronously and commits. Each document has a word for substring search and an exact tag.

- **DBreeze .NET** 301.10 · 342.88 · 310.61 · 320.52 · 336.48 · 301.73 ms

**WABI · exact tag search**

Runs two passes of 100 queries for exact tags tag000 through tag099. Each query returns 100 IDs, all of which are read.

- **DBreeze .NET** 110.03 · 110.60 · 108.80 · 113.53 · 112.67 · 108.52 ms

**WABI · substring search**

Searches for six characters inside a word, such as de042e in code042end. Each of the two passes runs 100 queries and reads every returned ID.

- **DBreeze .NET** 101.83 · 107.20 · 101.68 · 114.82 · 108.98 · 118.57 ms

**HNSW · build graph**

Builds and commits the graph in one call with 10,000 float32 vectors of 32 dimensions. It uses one worker with quantization disabled.

- **DBreeze .NET** 2,031.85 · 2,149.95 · 2,072.60 · 2,033.22 · 2,180.58 · 2,165.70 ms

**HNSW · Top-10 search**

Runs 200 new queries from the same distribution in a separate transaction and records ten IDs per query. Recall@10 uses an exhaustive cosine-similarity search as the reference.

- **DBreeze .NET** 68.18 · 70.66 · 66.35 · 67.12 · 83.52 · 69.63 ms

</details>

## Read behavior

The forward scans use the same 100,000 key-value pairs inserted in two different orders. The point-read trial compares one and four threads over tables populated in key order. The harness reopens the database before each trial and excludes setup from the timing.

### SelectForward scans

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| Scan after sequential insertion | 100,000 rows | rows/s | 2,327,749 |
| Scan after shuffled insertion | 100,000 rows | rows/s | 168,712 |

### Point reads · same workload on one and four threads

| Operation | Workload | Unit | DBreeze .NET |
| --- | --- | --- | ---: |
| Select · 100,000 keys · 1 thread | 100,000 queries | queries/s | 1,068,542 |
| Select · 100,000 keys · 4 threads | 4 × 25,000 | queries/s | 1,387,941 |
| Select · 1,000,000 keys · 1 thread | 100,000 queries | queries/s | 310,965 |
| Select · 1,000,000 keys · 4 threads | 4 × 25,000 | queries/s | 403,227 |

**Insertion order**

Sequential insertion yielded **13.80×** the forward-scan throughput of shuffled insertion. Both scans read all values.

**One reader and four readers**

With four threads, throughput was **1.30×** the single-thread result on 100,000 keys and **1.30×** on 1,000,000 keys. Each pair uses the same 100,000 point queries.

<details>
<summary>Six trials per workload · Read behavior</summary>

**Scan after sequential insertion**

Runs a full forward scan after inserting keys in order, committing, and reopening the database.

- **DBreeze .NET** 42.35 · 41.82 · 44.84 · 43.57 · 45.54 · 42.25 ms

**Scan after shuffled insertion**

Runs the same scan over the same records after inserting the keys in a permuted order.

- **DBreeze .NET** 642.23 · 577.73 · 600.79 · 593.46 · 583.26 · 591.99 ms

**Select · 100,000 keys · 1 thread**

Reads complete values for random queries that all hit. Time includes starting workers, opening transactions, and waiting for results.

- **DBreeze .NET** 99.51 · 93.42 · 89.76 · 93.75 · 89.28 · 96.27 ms

**Select · 100,000 keys · 4 threads**

Reads complete values for random queries that all hit. Time includes starting workers, opening transactions, and waiting for results.

- **DBreeze .NET** 79.68 · 71.92 · 71.57 · 67.26 · 73.69 · 72.18 ms

**Select · 1,000,000 keys · 1 thread**

Reads complete values for random queries that all hit. Time includes starting workers, opening transactions, and waiting for results.

- **DBreeze .NET** 364.94 · 316.85 · 335.76 · 320.82 · 322.34 · 318.73 ms

**Select · 1,000,000 keys · 4 threads**

Reads complete values for random queries that all hit. Time includes starting workers, opening transactions, and waiting for results.

- **DBreeze .NET** 252.87 · 255.71 · 287.05 · 230.81 · 231.03 · 243.13 ms

</details>

## Methodology

### Environment

Intel Core i7-8700 at 3.20 GHz with 12 logical processors. Windows 10.0.26100 x64 on drive D. Release builds run on .NET 8.0.34 with tiered compilation disabled.

DBreeze 1.148.2026.1225 was tested using its unsigned net8.0 release candidate. SHA-256 `A9B6AC2DB848E6470AC96DFFEE47119B8214E899A86282364D301D267A4FDA72`.

The harness verified the SQLite 3.55.0 x64 archive, DLL, and loaded version. It uses Microsoft.Data.Sqlite.Core 8.0.20 with SQLitePCLRaw 2.1.6. [SQLite archive](https://sqlite.org/2026/sqlite-dll-win-x64-3550000.zip)

### Run order and timing

The original v2 schedule varied the engine order across six rounds. Engines ran one at a time. Each process warmed up on a separate database. Windows retained its file cache between trials.

Throughput is the amount of work divided by the median elapsed time. Bold values show the higher throughput in a row. Gray ratio labels mark differences within 3%. These values are descriptive comparisons.

### One million keys

DBreeze .NET and SQLite use the shared SqliteComparisonSuite workload. The input uses random seed 20260826 and two pools of 1,024 values. SQLite uses an INTEGER PRIMARY KEY and BLOB values with WAL and synchronous=FULL. Its busy timeout is five seconds for the main workloads and 60 seconds for the 20-writer workload.

Timing includes transactions, reading values, and commits. Opening the database, preparing SQL and fixtures, and the separate SQLite checkpoint take place outside the timed interval. Update and Delete each use a separate copy. Database sizes include sidecar files after closing.

### DBreeze API workloads

The API suite uses 100,000 shuffled keys and a pool of 4,096 values of 256 bytes each. Reads use an open database. Write timings include the commit. Deletes target previously updated keys. In the four-writer workload, each worker uses its own table and one transaction.

The sections report the APIs measured for each engine. For example, the WABI and HNSW workloads have DBreeze .NET timings only.

### Result checks

The harness compares counts and checksums for workloads shared by both engines. Read checksums use the returned results and write checksums use the inputs. After writes it checks the row count and a sample of values or deleted keys. In the 20-writer workload it verifies every row.

The API suite verifies read checksums and the effects of writes. A zero checksum for an API write in the CSV indicates that the harness did not record a separate checksum.

### WABI and HNSW inputs

WABI indexes 10,000 short documents synchronously. Exact tag search and substring search each run 200 queries returning 100 IDs per query. The harness verifies the count and sum of the IDs.

HNSW builds a graph from 10,000 float32 vectors in 32 dimensions with one worker and quantization disabled. The benchmark runs 200 new queries for the top ten neighbors. The exhaustive reference uses double-precision cosine similarity.

<details>
<summary>Run times and SHA-256 checksums</summary>

2026-12-25T15:57:09+01:00 — 2026-12-25T16:25:58+01:00

| Input or build | SHA-256 |
| --- | --- |
| 1000000.bin | `DEFBC8E3CA9FCC241EBD6E93C91D054560F15634889AE8046A55C316FFED450D` |
| 10000.bin | `B6F6BF42BF60B872EA20DCC3A739928905C11336F0B05876F7B505DBC3463F99` |
| sqlite3.dll | `1F6993A4EB45403B6BF7145A1F08193634AEA21B69B84EE8CE5CE2861E7AC94D` |
| Suite.cs | `F714A108ACCF1BCAB647A2E0AC1DBAF98576FE9098B2D5150EB06B626F1341B4` |
| Parallel.cs | `10AC6DE4415E744149E8211933833E725DA89B87D0F00F20C93AF8CBF5A93157` |
| bin/Core/release/Core.dll | `C58A6EF395040618C768C619BC2E65C4A0B6AFCB4DD0DD7B8DC00A8441F21024` |
| bin/Core/release/DBreeze.dll | `A9B6AC2DB848E6470AC96DFFEE47119B8214E899A86282364D301D267A4FDA72` |
| bin/Api/release/Api.dll | `B4191276A8AB8D8558DA67D3095A18F51B8D960F4DFF51AD8F06016630F51BEA` |
| bin/Layout/release/Layout.dll | `3B0CAE8DF2C509350A51B370F74198D64BEEBFF5F1875B21B2AE4D5165732B32` |
| bin/Layout/release/DBreeze.dll | `A9B6AC2DB848E6470AC96DFFEE47119B8214E899A86282364D301D267A4FDA72` |
| input.bin | `52C1D1A404171B46D4ACB002897A07127086F5DE1AE9A696FFE43A5186429684` |
| HNSW neighbor IDs (JSON) | `283950D622C8999E2788E288D6F6EF84A098F98BE7CAFE618D642C0634180086` |

</details>
