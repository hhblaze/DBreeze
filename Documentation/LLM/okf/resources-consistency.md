---
type: Storage and Concurrency
title: Resources cache and storage consistency
description: Describes how Resources coordinates its cache, committed storage, value buffers, and streaming iterators.
tags: [resources, cache, storage, concurrency]
sources:
  - id: modern-resources
    resource: ../../../DBreeze.Net8/Engine/DBreezeResources.cs
  - id: modern-decoder
    resource: ../../../DBreeze.Net8/DataTypes/DataTypesConvertor.cs
  - id: shared-resources
    resource: ../../../DBreeze/Engine/DBreezeResources.cs
  - id: resource-cursor
    resource: ../../../DBreeze.Net8.Tests/ResourceCursorTests.cs
  - id: regression-checks
    resource: ../../../DBreeze.Storage.Contracts/ResourceContracts.cs
---
# Storage and cache

`DBreezeResources` owns its serialized value buffers. It copies nonempty buffers
on insertion and before returning a byte array or passing bytes to a custom
deserializer. The .NET 8 resource decoder passes the owned bytes directly to
built-in decoders that only read them. New built-in decoders must never mutate
or retain this input. `null`, an empty array, and a missing key have distinct storage and
cache states. A point read can return `null` for either a stored null or a
missing key. A persisted null can appear in prefix results.

The storage write lock serializes mutations. A prefix cursor takes the read
lock for one step. The check, read and cache admission happen under that lock.
A cached persisted value can serve as the equality check for
`InsertWithVerification`.

The [modern .NET 8 implementation][modern] enumerates persisted names, applying
current memory overrides. A memory-only name without a persisted key is available
through point and batch reads. A cache-only write leaves the trie position intact.
After a trie version change, the next step seeks strictly past the last delivered
key in the original direction and stops at the prefix boundary. This works even
when that key was deleted. New keys ahead may appear, deleted ones are skipped
and keys behind are not revisited. Each step sees current data, without a snapshot
of the entire range. The [shared implementation][shared] retains its older rule
of bypassing the cache after a version change.

In .NET 8, point, batch and prefix reads report conversion errors as
`DBreezeException` with the original error in `InnerException`. Existing
DBreeze exceptions pass through unchanged. A failed conversion does not
replace the stored bytes. See [cursor tests](../../../DBreeze.Net8.Tests/ResourceCursorTests.cs)
and [audit 4.47](net8-audit/findings/N085-resource-cursor.md).

# Batch removal

`Remove(IList<string>)` fully enumerates the list and converts its keys before
acquiring the write lock. Once prepared, it stages the deletions and commits
them together. It invalidates the affected cache entries under the write lock
after commit. `LTrie` handles rollback for staging or commit failures. The
resource layer clears pooled committed read roots on these failures so that
the next storage read rents a current root.

# Shutdown

The iterator releases the read lock before returning a result.
`Dispose()` can close storage while a cursor is paused between steps. Its next
`MoveNext()` throws `ObjectDisposedException` before using storage. Previously
returned values remain usable. Disposal clears the resource cache and the
committed read-root pool.

The [resource regression runner][tests] covers serialized cache admission,
input-enumeration failure, rollback after an injected storage write failure,
mutable buffers, and shutdown from the same and a different thread. See the
[production usage reference](../DBreeze_skill.md#11-synchronized-engine-resources).

[modern]: ../../../DBreeze.Net8/Engine/DBreezeResources.cs
[shared]: ../../../DBreeze/Engine/DBreezeResources.cs
[tests]: ../../../DBreeze.Storage.Contracts/ResourceContracts.cs
