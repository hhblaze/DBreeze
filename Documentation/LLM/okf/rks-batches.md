---
type: report
title: RandomKeySorter within one DBreeze transaction
description: The effect of explicit flushes, value ownership and repeated keys in the net8.0 release.
sources:
  - id: sorter
    resource: "../../../DBreeze.Net8/Transactions/RandomKeySorter.cs"
  - id: transaction
    resource: "../../../DBreeze.Net8/Transactions/Transaction.cs"
  - id: encoding
    resource: "../../../DBreeze.Net8/DataTypes/DataTypesConvertor.cs"
  - id: measurements
    resource: "../../../../_docs/findings/random-key-sorter-2026-12-29/report.md"
  - id: driver
    resource: "../../../../tools/rks/Program.cs"
---

# RandomKeySorter within one DBreeze transaction

29 December 2026. The [single-commit study](../../../../_docs/findings/random-key-sorter-2026-12-29/report.md) measured the original net8.0 release DLL 1.149.2026.1227, default disk storage and ordinary overwrite policy. Both experimental strategies use public Insert calls. They are outside the distributed library.

## What a batch means

`InsertRandomKeySorter` and `RemoveRandomKeySorter` update the pending operation for a serialized key. A deletion shadows an earlier insert. A later insert supersedes a deletion. A normal Select does not read the pending dictionary. Calling `transaction.RandomKeySorter.Flush(table)` applies that table's work inside the transaction. A successful flush removes the queue for that table. Rollback undoes flushed edits and discards remaining queued edits. Commit flushes what remains and publishes all participants together. When mixing ordinary and queued writes, choose explicit flush boundaries according to required visibility and operation order.

The dictionary owns a copy of the binary key. Converted values can refer to the caller's byte arrays. Keep those arrays unchanged until their batch clears. A repeated pool of 1,024 arrays and a distinct array per input have very different lifetimes. Include payload ownership and temporary arrays in any memory budget. Peak process commit includes the CLR, earlier allocations and the transaction's storage buffers.

## Optimization boundary

The current FlushBatch rents an array of pending operations while the dictionary is still live, sorts binary keys and applies removals before inserts. Array pooling improves reuse but can retain capacity. The current API has pending lookups needed by object storage, including identity counters. The compatibility field AutomaticFlushLimitQuantityPerTable is inactive. Enabling it implicitly could change those lookups, the visibility of edits, write reservation timing and failure timing.

A prospective numeric fast path should preserve the last change per serialized key, including a queued removal, and keep the original per-table dictionary available on failed flush. Evaluate sorting compact keys or indices instead of copying and sorting entire operations. Never retain a mutable caller-owned key. An API for caller-provided immutable bulk input can have a simpler contract than the general object-layer buffer. The measurements cover signed Int64 input. Arbitrary binary keys, mixed types, deletes, object indexes and other targets need additional acceptance tests before any production change.
