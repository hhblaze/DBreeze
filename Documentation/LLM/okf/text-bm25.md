---
type: guide
title: Transactional BM25, BM25F and TextHybridRRFSearch
description: How the new .NET search APIs share a document revision with Rust and preserve existing WABI behavior.
sources:
  - id: unicode1
    resource: "../../../DBreeze.Net8/TextBM25/Unicode1.cs"
  - id: unicode-data
    resource: "../../../DBreeze.Net8/TextBM25/unicode1.bin"
  - id: guide-examples
    resource: "../DBreeze_skill.md"
  - id: checks
    resource: "../../../DBreeze.BM25.Tests/ConcurrentSearch.cs"
  - id: unicode-standard
    resource: "https://www.unicode.org/Public/17.0.0/ucd/"
  - id: types
    resource: "../../../DBreeze.Net8/TextBM25/Contract.cs"
  - id: storage
    resource: "../../../DBreeze.Net8/Transactions/Transaction.TextBM25.cs"
  - id: pages
    resource: "../../../DBreeze.Net8/Transactions/Transaction.TextBM25.Pages.cs"
  - id: transaction
    resource: "../../../DBreeze.Net8/Transactions/Transaction.cs"
  - id: ranking
    resource: "../../../DBreeze.Net8/Transactions/Transaction.TextHybridRRF.cs"
  - id: configuration
    resource: "../../../DBreeze.Net8/Engine/DBreezeConfiguration.Lifetime.cs"
  - id: runs
    resource: "../../../DBreeze.Net8/Transactions/Transaction.TextBM25.Runs.cs"
  - id: worker
    resource: "../../../DBreeze.Net8/TextSearch/TextDeferredIndexer.cs"
  - id: isolated-queue
    resource: "../../../DBreeze.Net8/TextSearch/TextDeferredIndexer.BM25.cs"
  - id: queue-checks
    resource: "../../../../_docs/okf/bm25-queue.md"
  - id: rollback-compatibility
    resource: "../../../../_docs/okf/bm25-downgrade.md"
  - id: handler
    resource: "../../../DBreeze.Net8/TextSearch/TextSearchHandler.cs"
  - id: coordinator
    resource: "../../../DBreeze.Net8/Transactions/TransactionsCoordinator.cs"
  - id: maintenance
    resource: "../../../DBreeze.Net8/Transactions/Transaction.TextBM25.Maintenance.cs"
  - id: test
    resource: "../../../DBreeze.BM25.Tests/ConcurrentSearch.cs"
---

# Transactional BM25, BM25F and TextHybridRRFSearch

The implementation lives in the existing assembly. The net11.0 project links the net8.0 sources. Keep the release-facing reference pinned to published APIs until release. WABI and the original vector APIs have independent contracts.

## Tokenization and index lifetime

The current source defaults to `Unicode1` for both indexing and lookup. `PretokenizedV1` accepts exact application tokens. See the [startup and custom tokenizer examples](../DBreeze_skill.md#91-bm25-bm25f-and-hybrid-rrf). Commit creation once per dedicated index. Matching creation after reopening validates the definition without resetting its revision. An incompatible definition produces SchemaMismatch. Do not initialize inside the import loop.

[Unicode1.cs](../../../DBreeze.Net8/TextBM25/Unicode1.cs) reads immutable scalar properties, case maps and normalization data from an embedded resource in the two modern targets. ASCII and stable tokens avoid normalization buffers. The slow path applies canonical decomposition, stable ordering by combining class and recomposition with algorithmic Hangul, before and after full default case folding. It reuses two lists within one call and uses counting sort only for unordered combining sequences. No language dictionaries are loaded. The embedded data includes the [Unicode license](../../../DBreeze.Net8/TextBM25/UNICODE-LICENSE.txt).

The current source follows the local 1.150 package preparation. Previously prepared packages retain the earlier experimental analyzer. Regenerate the packages before distributing these changes. Create a fresh index from original rows for databases using the removed raw profile. Existing WABI tables do not need reindexing.

Windows x64, 29 December 2026. Both .NET console suites passed 303 checks and 22 focused checks per target. Inputs covered all Unicode scalar values, 20,034 normalization cases and 1,585 default folds. The full comparison also ran net8.0 with globalization invariant mode enabled. On a Russian and English sample, managed allocations per call went from 9,146 to 1,821 KiB and throughput from 12.20 to 71.12 MiB/s. See [measurements](https://github.com/hhblaze/DBreezeRust/blob/main/_docs/benchmarks/unicode1-tokenizer.md).

## Writes

Use an unused table name for each BM25 index. A repeated `TextBM25Create` checks the field order, weights, analyzer, IDF, metadata types and vector profile. For an incompatible schema, create a new table and populate it from the original application data. The [manual migration example](../../../DBreeze.BM25.Tests/MigrationExample.cs) assumes a stable source and nonnegative Int64 keys. It shows how to page through an existing table and update both tables atomically thereafter.

Pass raw field values in `BM25Document.Text` for Unicode1 or token arrays in `Fields` for PretokenizedV1. Full replacements use `TextBM25Insert` or `TextBM25InsertBatch`. Omitted data, including vectors, is removed. Use `TextBM25Remove` or `TextBM25RemoveBatch` to delete. Reserve every table to be changed with one `SynchronizeTables` call first. Commit and rollback belong to the caller. Roll back the entire transaction on a failed write.

## Deferred writes

The existing overloads of `TextBM25Insert`, `TextBM25InsertBatch`, `TextBM25Remove` and `TextBM25RemoveBatch` stay synchronous. Pass `deferredIndexing: true` to the new overloads to queue work for the same background worker as WABI. For an existing index with a body field, a long ID and a string body, a typical write is

```csharp
using (var tx = engine.GetTransaction())
{
    tx.SynchronizeTables("articles", "articles-bm25");
    tx.Insert("articles", id, body);
    tx.TextBM25Insert("articles-bm25", new BM25Document
    {
        Id = id, Text = new() { ["body"] = body }
    }, deferredIndexing: true);
    tx.Commit();
}
```

Input validation and tokenization run on the caller. The durable signal and the last pending edit for each ID commit with the source. Background transactions publish groups of up to 4,096 edits or approximately 1 MiB. Search, filters and vectors see the last indexed document until its group commits. A subsequent synchronous edit cancels stale work even if it leaves the indexed value unchanged. Foreground rollback does not publish work. Closing the engine can leave unfinished disk work for the next open.

Release writer reservations before waiting. Poll `tx.TextBM25Pending(table)` in fresh transactions with a deadline and observe `TextDefferedIndexingHasFailed`. A zero document count can precede queue acknowledgement and release of the name for administrative changes. A full closed database, including its queue and journal, can resume in Rust. See the [common queue and file contract](../../../../_docs/okf/text-bm25.md).

## Queries

`TextBM25Search` ranks by BM25 or BM25F. Frequencies are normalized per field and combined before saturation. Document frequency counts a document once across all fields. Totals include empty documents. Metadata equality, membership, presence and integer ranges are applied before ranks and windows. Use `BM25Query.Cancellation` to cancel between blocks. Explanations are opt-in.

`TextVectorSearch` computes cosine similarity against the full coordinates by default. Set `Hnsw` for a prepared graph. Recent vector changes use exact scoring. A short filtered window can fall back to exact scoring or produce a partial result. `TextHybridRRFSearch` shares one revision across lexical and vector retrieval. The independent `BM25.FuseRRF` function also accepts external ranked lists. A zero weight disables a channel.

## Sort buffer configuration

Set `DBreezeConfiguration.BM25SortBufferSize` before passing the configuration to an engine. The default is 40 MiB (41,943,040 bytes). Values must be positive. The binding guard rejects changes while the configuration is in use. For example, an application that prefers less memory per sorting buffer can use

```csharp
var config = new DBreezeConfiguration
{
    DBreezeDataFolderName = folder,
    BM25SortBufferSize = 8L * 1024 * 1024
};
using var db = new DBreezeEngine(config);
```

The threshold is an estimate based on encoded key and value lengths and 96 bytes per entry. Each BM25 sorting buffer has its own threshold. No full-size allocation occurs at startup. Drafts, temporary views of large edits, background writes, Verify and Rebuild use this setting. The processing group of 4,096 edits or approximately 1 MiB is independent. Local files, WABI settings, HNSW and cache limits retain their formats and semantics. Opening the same database with a different value requires no migration. See [measurements](../../../../_docs/findings/bm25-sort-buffer-2026-12-28/report.md).

## Storage and lifetime

The final edit of each ID determines its value and timing. Reads see synchronous edits in the draft. Commit prepares the final differences before publishing through the DBreeze transaction coordinator. An unchanged final document produces no new revision. Rolling back before preparation discards the pending changes. The single-document and batch methods share the same preparation path.

The head holds a root link, height and free stack lengths. Each reference contains a birth revision and a DBreeze block address. [Page updates](../../../DBreeze.Net8/Transactions/Transaction.TextBM25.Pages.cs) copy changed paths and put retired pages in size-specific pools. A query registers its root per coordinator and table and rechecks the head before reading pages. No active revision in the page lifetime interval may reference a reused block. See [write reservations](transaction-read-modify-write.md).

Field lengths are stored separately from posting frequencies. A metadata-only replacement preserves the vector stamp. Explanations use the selected results and the same immutable view. `TextBM25Verify` checks the active page tree and reconstructs postings, counters, overlay membership and masks. It does not scan the writer's mutable free list. `TextBM25Rebuild` compares the reconstructed data to the current view before changing pages. Optionally supply a fresh graph table reserved with the index. Retire previous graph tables separately after all readers finish. The input to graph building is submitted in groups of up to 1,000 vectors. HNSW has its own memory requirements.

`TextBM25VerifySummary` performs the same independent verification without materializing the full DF dictionary. Its `BM25Verification` result has Revision, Count, Lengths and Terms. Both checks validate pending payloads and counts. Ordered runs spill large local disk batches, page address sets, expected records and repair differences to exclusive temporary files. Equal keys are resolved in input order. The page writer merges into leaves incrementally and protects the original revision through the entire user transaction. MEMORY and remote tables never spill to local files. Per-buffer thresholds exclude the largest document or bucket, result dictionary, runtime caches and HNSW. See the [measurement report](../../../../_docs/findings/bm25-background-2026-12-28/report.md).

`TextBM25Compact` marks retired pages safe to use again in a fresh transaction. It returns the number marked and does not truncate storage. Normal allocation also checks page eligibility. Direct application writes to the dedicated table are unsupported.

## Downgrade risk checked on 29 December 2026

The [Windows upgrade and downgrade checks](../../../../_docs/okf/bm25-downgrade.md) used the release net8.0 DLL 1.149.2026.1227 from NuGet, SHA-256 `1E5AF7B31F732C9E67D281B2075837670DE3CF20492FF54D75F5453E401ABD8A`. Current unsigned Release builds for net8.0 and net11.0 passed the migration, concurrency, sort buffer, cross-engine and 9,000-document deferred tests. Both targets consumed previous-generation WABI work from each old writer.

In the retired shared-queue prototype, with an extended queue record present, the old .NET worker reported `Unknown protocol in TextDeferredIndexer.Indexer().` after a successful deferred WABI write. Normal KV reads succeeded. A separate instrumented current net8.0 process stopped at `bm25.indexed` with the last document indexed and zero pending IDs. Both old readers still failed to process the queue until a current worker acknowledged the entry. A zero per-table count alone cannot guarantee an empty shared queue.

## Isolated BM25 queue

Local deferred writes use a separate `_DBreezeBM25Indexer` trie. The key is the strict UTF-8 table name. Values 1 and 0 mark active and idle entries. Persist the first activation before committing the ordinary participants. An active marker covers every further edit until the worker commits the last chunk and resets the flag under the same writer reservation. On restart an empty table or an already applied update leaves no work. A missing table is reported and parked. WABI retains its own journal participant and its original key format.

The first activation writes the reserved schema key `@@@@BM25Indexer` with a one-byte value of 1, including on local disk. A RemoteInstance can then discover a queue without creating an empty file or adding a connection on ordinary databases. This key is permanent and carries no job state.

The worker processes at most one BM25 chunk per turn and rotates unfinished tables. Keep the queue lock out of table reservation waits. Recovery reads the small marker table, without scanning application tables. The backup stream uses UInt64.MaxValue minus 5. Registered placement checks the optional file set, including both rollback companions. When present, its three Windows IDs extend the v4 digest before the ordered user entries. Recapture on a verified, idle database when the optional queue first appears.

See [the repeat tests and timings](../../../../_docs/okf/bm25-queue.md). Old clients now continue to service WABI. Editing source records through old clients still bypasses BM25.

### Isolation checks on 29 December 2026

Both Release console suites emitted 303 PASS lines before the final RemoteInstance discovery change. The original test root mixed slash types, which the Windows extended path test rejects. Both full runs used normalized absolute Windows paths. On the final net8.0 and net11.0 builds, the BM25 suite covered local and remote reopen, 16 activation cycles, four competing writers and rollback. WABI queue, backup actions, remote commit, journal ownership and placement tests also passed. Rust exchanged files in both directions with each target, including malformed logical rows, missing names and process exits around the journal decision.

On .NET 8 the median sum of 100 commits under a single reservation fell from 5,737 to 1,341 ms. For 50 mixed WABI and BM25 commits it changed from 3,580 to 3,606 ms. The first deferred write into an existing index took 94 versus 63 ms. See [measurements and limitations](../../../../_docs/okf/bm25-queue.md).

## Reproduction

The pre-redesign Windows .NET 8 spot check compared the official 1.149.2026.1227 DLL to an unsigned local Release build. Each iteration inserted 100000 sequential Int32 pairs into a new in-memory engine, committed once and selected all keys. Three alternating processes per version each ran one warm-up and five measured samples. Median write/select times were 68.941/97.928 ms for the baseline and 60.752/86.973 ms for the candidate. Timing varied widely with tiered compilation.

A second series with tiered compilation disabled used five alternating processes and 25 measured samples per version. Median write/select times were 24.633/33.812 ms and 24.826/33.879 ms respectively. All checksums matched. These results cover a single sequential workload.

Run [DBreeze.BM25.Tests](../../../DBreeze.BM25.Tests/Program.cs) with `--migration` or `--concurrency <isolated-folder>`. With no arguments it runs the in-memory JSON adapter. A single directory argument opens a persistent test database. Each line is a separate transaction. The concurrency test holds a revision across multiple commits, rollback and graph rebuild, then checks both the old and current result.

## Queue validation on 28 December 2026

The complete Release console suites reported 303 PASS lines on net8.0 and 303 on net11.0 with durability test hooks. The default sandbox cannot create Windows hard links, so the complete suites ran with hard-link access on dedicated disposable directories. Both targets also passed the BM25 migration and concurrency programs. They exercised repeated edits, a rejected batch, rollback, a mixed WABI and BM25 commit, synchronous cancellation of pending work, pending counts and a reader pinned across background writes on disk and in memory.

The [cross-engine runner](../../../../tools/deferred_bm25.py) checked both directions with Rust on each target, including an Int64.MaxValue ID. Termination before the queue decision retained the original database. Termination after one background transaction allowed the other engine to finish the remaining edits. The large-input checks on net8.0 also compared precommit and reopened statistics, verified rollback after spilling and checked the same HNSW top ten across readers for a graph built in two batches. These tests use private builds of the current code.
