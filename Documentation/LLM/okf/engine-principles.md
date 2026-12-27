---
type: decision
title: Development principles for DBreeze and DBreezeRust
description: How to assess engine changes for data safety, compatibility, concurrency, performance under load, memory use, and file growth.
sources:
  - id: compatibility
    resource: "../../../AGENTS.md"
  - id: transactions
    resource: "transaction-read-modify-write.md"
  - id: storage
    resource: "../../../DBreeze.Net8/LianaTrie/LTrieGenerationNode.cs"
  - id: branches
    resource: "../../../DBreeze.Net8/LianaTrie/LTrieRootNode.Branches.cs"
  - id: tests
    resource: "../../../DBreeze.Net8.Tests/InsertBranchTests.cs"
  - id: measurements
    resource: "net8-audit/random-insert-148.md"
---

# Development principles for DBreeze and DBreezeRust

Check data safety and compatibility first. Then measure the benefits and costs of the change under typical and heavy workloads. Choose tests that exercise the affected code paths.

- **Data safety and durability.** Preserve the guarantees of `Commit`, `Rollback`, and crash recovery, including recovery after power loss. Protect committed records and leave unrelated files untouched. Test interrupted writes and verify the data after reopening the database.
- **Compatibility.** Preserve public API behavior, key ordering, and the format of existing databases. For storage changes, create a database with one engine, read and modify it with the other, then reopen it with the first engine and verify the changes. Repeat with the roles reversed.
- **Concurrency.** Check which changes readers can see and how locks behave when readers and writers run concurrently. Test contention on the same tables and independent operations on different tables.
- **Performance under load.** Compare throughput and latency, including time spent in `Commit`. Measure frequent short transactions of 1, 10, and 100 records separately from large batches. Investigate significant slowdowns and determine how often the affected operation runs.
- **Memory efficiency.** Measure total allocations, retained memory, and peak memory use separately. Account for the combined cost of caches and buffers across tables, transactions, and engine instances.
- **Disk space efficiency.** For the same amount of user data, compare how much disk space remains in use after the operation. If an optimization increases disk usage, quantify the cost, explain the cause, and check whether the gap widens as the workload repeats.

## Measuring file growth

When changing how LianaTrie writes or caches nodes, preserve its ability to reuse reserved space. If overwrites are allowed and the new child pointers fit, update the node at its existing address. When the node runs out of space, it can move to a larger block. Run a separate test with overwrites explicitly disabled.

1. Use the same keys and values for sequential and random inserts. Run each workload both as a single transaction and as separately committed batches. Also add keys to existing branches and repeatedly update existing records without increasing the row count.
2. Record the lengths of the main table file, `.rol`, and `.rhp` after `Commit` and again after reopening the database. Measure peak temporary disk space and total bytes written separately. An in-place update can rewrite an entire block without increasing the file length.
3. Compare file growth with the size of the new records. To explain any difference, inspect node addresses and capacities, count the blocks that were replaced, and identify when the replacements occurred. After `Rollback`, reopen the database and check which records are visible. Bytes from rolled-back writes may remain at the end of the file.

## Coordinating changes across engines

When changing or extending either engine, assess the impact on the other. For changes to shared APIs, data formats, or recovery rules, identify the implementation work and tests needed in the other engine. For an internal optimization, confirm that the shared behavior is unchanged.

Write project-wide principles and general developer documentation in English. Audits and reports prepared for the project owner may be in Russian.

Each project's OKF contains a standalone copy of `engine-principles.md`. When the shared principles change, update both copies and compare the text from the main heading up to the **Project resources** section. Keep source references and resource links local to each project.

## Project resources

- [Synchronizing reads and writes](transaction-read-modify-write.md) and [cross-platform checks](net8-audit/platforms.md).
- [Node capacity and writes](../../../DBreeze.Net8/LianaTrie/LTrieGenerationNode.cs), [branch eviction](../../../DBreeze.Net8/LianaTrie/LTrieRootNode.Branches.cs), and [branch cache tests](../../../DBreeze.Net8.Tests/InsertBranchTests.cs).
- [Short transactions, bulk writes, and recovery tests](net8-audit/random-insert-148.md).
