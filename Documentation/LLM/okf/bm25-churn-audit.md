---
type: report
title: DBreeze .NET BM25 update and deletion audit
description: Space amplification, managed allocations and read latency under repeated changes with an active posting cursor.
sources:
  - id: writes
    resource: "../../../DBreeze.Net8/Transactions/Transaction.TextBM25.cs"
  - id: maintenance
    resource: "../../../DBreeze.Net8/Transactions/Transaction.TextBM25.Maintenance.cs"
  - id: rank
    resource: "../../../DBreeze.Net8/Transactions/Transaction.TextHybridRRF.cs"
  - id: disk
    resource: "../../../DBreeze.Net8/Storage/FSR.cs"
  - id: memory
    resource: "../../../DBreeze.Net8/Storage/MemoryTableData.cs"
  - id: probes
    resource: "DBreezeRealm tools/bm25_audit and _docs/findings/bm25-audit-2026-12-28"
---

# Archived DBreeze .NET BM25 update and deletion audit

The following measurements refer to the discarded prototype. It was never released. See [current page storage](text-bm25.md). The source paths now contain updated code.

**The index retains old physical data and walks obsolete keys during retrieval.** Windows x64, local net8.0 Release candidate with tiered compilation disabled. The scheduling probe pauses after the posting cursors open. Public-API file checks were also repeated on net11.0 using the original runners. The code under audit is the [transactional BM25 implementation](text-bm25.md).

## Stable population

One token was added and removed repeatedly in ID 0. The collection contained 384 documents with 19 shared terms in two fields. One change per commit, 512 commits. The initial file length was 274,514 bytes. Ending sizes matched across three runs. Timings are medians of the three run medians.

| Reader and maintenance | Keys | Main file MiB | Write incl. commit ms | Commit ms | Common query µs |
| --- | ---: | ---: | ---: | ---: | ---: |
| No paused query, no cleanup | 11731 | 29.33 | 17.85 | 13.53 | 2527.5 |
| One paused query, four skipped cleanups | 11731 | 29.33 | 17.73 | 13.51 | 3011.6 |
| Cleanup every 128 changes | 469 | 29.32 | 18.02 | 13.72 | 230.3 |

The writer finished while the reader waited. The reader resumed after all documents were removed and returned the original IDs and scores. The static `BMStore.Readers` count blocked cleanup for a different engine as well. After the query returned, the same control could prune 20 keys. A transaction that retained only an already materialized result did not block cleanup.

### Prefix traversal

`BMStore.Records` enumerates physical keys under the prefix and discards older versions after retrieving each key. The 25-query median for a common term rose from 161.6 µs before updates to 2527.5 µs after updates, then fell to 206.2 µs after cleanup. The median of per-run p95 write times was 21.83 ms. A single run had a median write time of 47.6 ms, so absolute wall-clock costs should be rechecked under production storage conditions.

### RAM and temporary allocations

At 2,048 changes in memory the managed heap after full GC grew from 1.20 to 117.66 MiB. Removing 45,054 superseded keys left 117.94 MiB. Even the empty rebuilt index retained 117.95 MiB. With periodic cleanup the heap was 117.66 MiB after the same writes. The separate paused case reached 117.72 MiB. [MemoryTableData](../../../DBreeze.Net8/Storage/MemoryTableData.cs) appends pages, advances EOF and keeps its capacity until clear or disposal. The address space has an explicit size limit. No limit was reached during these tests.

- Updating 100 IDs in one transaction through individual calls allocated about 380.7 MiB per transaction on average, compared with 16.1 MiB for one batch. The respective median times were 349.5 and 32.6 ms. Cumulative allocations measure GC pressure, not the live heap.
- At 25,000 matches and limit 10, a lexical query allocated about 7.0 MiB and took 8.07 ms. With explanations these rose to 14.43 MiB and 11.04 ms. The current ranking loop allocates explanations for candidates before trimming to the limit.
- At 25,000 documents verification allocated about 247 MiB and rebuilding allocated 448 MiB. Both use a corpus-wide reconstruction. Compaction holds every discarded key in a list until the scan finishes. Use bounded passes with an explicit reclamation boundary.

## Rollback and retained space

On both net8.0 and net11.0, 100 alternating replacements of one ID in one transaction ended at the original document. One batch kept revision 1 and file length 274,514 bytes. Single calls followed by commit reached revision 101 and 6,237,967 bytes. Rolling back the single calls preserved revision 1 and the original query results but left 5,511,644 bytes after restart. Rust reopened and verified the data in all three cases.

[FSR](../../../DBreeze.Net8/Storage/FSR.cs) appends in a 1 MiB sequential buffer. Flushing advances the physical length. RollbackCore restores overwritten data and clears the random-write buffer without truncating the appended tail. The file result demonstrates wasted capacity, not visibility of rolled-back documents. Avoid general truncation on rollback without checking existing physical pointers, recovery, backups and readers.

## Graph and maintenance

Replacing metadata only on 640 documents with unchanged vectors raised HNSW mode from 6.97 to 124.82 ms per query. Exact took 18.92 ms. Allocations reached 199.31 MiB per HNSW query. Changed documents are marked for the vector delta even if the vector did not change. Candidate resolution deserializes each document before checking the revision and the expanding windows revisit earlier IDs. Even with zero live documents, HNSW mode took 97.73 ms after cleanup.

Track actual vector changes separately, consult current metadata at ranking time, avoid repeated lookups and return immediately on empty collections. Account for graph table retirement explicitly. Do not remove a retired graph while any earlier reader can still reference it.
