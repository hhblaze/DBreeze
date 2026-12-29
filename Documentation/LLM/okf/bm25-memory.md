---
type: report
title: DBreeze .NET BM25 transaction and maintenance memory
description: Managed allocation, process private memory and a disposable per-bucket reconstruction experiment.
sources:
  - id: writes
    resource: "../../../DBreeze.Net8/Transactions/Transaction.TextBM25.cs"
  - id: maintenance
    resource: "../../../DBreeze.Net8/Transactions/Transaction.TextBM25.Maintenance.cs"
  - id: pages
    resource: "../../../DBreeze.Net8/Transactions/Transaction.TextBM25.Pages.cs"
  - id: measures
    resource: "../../../../_docs/findings/bm25-memory-2026-12-28/report.md"
  - id: experiment
    resource: "../../../../tools/bm25_audit/bucket_probe.py"
  - id: proposal
    resource: "../../../../_docs/okf/bm25-memory.md"
---

# DBreeze .NET BM25 transaction and maintenance memory

These measurements describe the baseline before the [implementation of deferred writes and bounded scratch](text-bm25.md#deferred-writes). See the [subsequent measurement series](../../../../_docs/findings/bm25-background-2026-12-28/report.md) for the new implementation.

28 December 2026. Working tree in Release, unsigned net8.0, Windows x64, tiered compilation disabled. Measurements are specific to .NET 8. The net11.0 project shares the implementation. [Measurement definitions](../../../../_docs/findings/bm25-memory-2026-12-28/report.md) · [Raw phases](../../../../_docs/findings/bm25-memory-2026-12-28/memory.csv)

## Observations

- At 250,000 documents the draft retained 322.3 MiB on the managed heap after full collection. Commit peaked at 927.6 MiB of sampled managed heap and 964.2 MiB of sampled process private bytes. The subsequent collection reduced the live heap to 1.8 MiB while private bytes remained at 889.4 MiB. Managed object lifetime and runtime memory retention are distinct measurements.
- At 100,000 documents the private peak was 389.0 MiB for a draft read and 404.2 MiB for commit. A hundred 1,000-row calls in one transaction still reached 400.6 MiB during commit. Separate application commits reached 34.9 MiB but increased measured staging plus commit time from 4.43 to 7.97 seconds and changed the visibility boundary.
- At 250,000 documents, independently reopened Verify and Rebuild reached 491.3 and 483.3 MiB of private bytes. They allocated a total of 2,507.7 and 2,264.5 MiB respectively. The corresponding settled managed heap fell to 0.8 MiB in each process after discarding the result. At 10,000 documents, changing from shared terms to a vocabulary of 170,002 increased the Verify private peak from 42.9 to 148.0 MiB.

## Code paths and implementation order

1. `TextBM25InsertBatch` validates into a separate dictionary before joining `BMDraft.Docs`. `TextBM25RemoveBatch` first materializes the IDs. For large inputs, keep the same atomic call boundary using private sorted runs. Preserve ownership of mutable arrays and JSON values. Deduplicate IDs in operation order before comparing with the base revision.
2. `BMView` builds serialized values and a dictionary of unpacked blocks together with masks, lengths and DF changes. Reads can rebuild this view before `PrepareBM25` builds it again. Process the visible document stream by ID in 128-ID groups. Retain a bounded, seekable sorted delta between reads. Avoid large transient lists, oversized pooled buffers and unbounded per-table caches.
3. `ReconstructBM25` retains a sorted tree of ID and frequency arrays per word and bucket, then produces the packed expected map. A completed bucket cannot receive further entries during a correct ordered document traversal. Flush it immediately, then stream packed records to a bounded sorter. The caller still receives the full sorted dictionary in `BM25Stats.Df`. Preserve its ordinal key order independently of the byte order used for disk keys.
4. `VerifyPages` needs exact duplicate-address detection. `PrepareBM25` currently also accumulates differences, optional vectors and graph delta keys. Feed a sorted comparison into `PageWriter` without creating another full list in `Publish`. Bound retired addresses and optional vector processing separately. A healthy rebuild is only one workload. Include missing, extra and corrupted records, draft edits and failure injection before adoption.
5. Keep the current database, journal, reader and transaction contracts. The [shared proposal](../../../../_docs/okf/bm25-memory.md) defines the acceptance checks. No global collection, runtime GC setting or new production assembly is required.

## Working-tree test runs

Both complete console runs from the DBreeze repository passed on 28 December 2026. Each reported the same ordered set of 303 PASS lines. The net8.0 and net11.0 Release builds used local unsigned assemblies with durability test hooks. Each build reported 15 warnings and zero errors. The initial sandboxed runs stopped at Windows hard-link creation after 143 PASS lines. Both full runs were repeated with hard links available on new disposable directories, including PlacementApprovalTests and the final deadlock test.

For each target, DBreeze.BM25.Tests used that target's freshly built DLL. The `--concurrency` and `--migration` runs passed the long term, draft visibility, mutation isolation, rollback, paused reader on disk and in memory, and two-page import with subsequent edits. These tests use the working tree. The instrumented assembly for historical Rust compatibility checks has a separately pinned identity.

## Disposable reconstruction experiment

The [controlled A/B run](../../../../_docs/findings/bm25-memory-2026-12-28/report.md#controlled-net-reconstruction-experiment) flushed unpacked blocks with the existing packer as soon as the document stream left each 128-ID group. Median sampled private peaks on 250,000 dense documents fell from 486.94 to 74.63 MiB for Verify and from 485.27 to 74.31 MiB for Rebuild. For 170,002 terms in 10,000 sparse documents the corresponding values were 148.02 to 84.26 MiB and 144.02 to 94.52 MiB. The dense allocation volume barely changed. Rebuild timing increased on two smaller profiles. The experiment used two observations per variant and fresh processes. Rust verified all 16 rebuilt databases on reopen. These comparisons used healthy indexes. Keep the existing implementation until the change has coverage for malformed records, concurrent reads, transaction failure and repeated timing.

## Ordinary key-value workloads

A [separate Windows x64 comparison](../../../../DBreezeRust/_docs/benchmarks/windows-dbreeze-rust-dotnet-sqlite-bm25-pages-2026-12-28.md) used the unsigned net8.0 working tree without the temporary bucket implementation or test hooks. The median of six process peaks was 342.8 MiB working set and 67.8 MiB private commit. The tests used the original 13 key-value workloads. They do not measure text indexing.
