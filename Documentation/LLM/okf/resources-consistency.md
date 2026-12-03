---
type: Storage and Concurrency
title: Resources cache and storage consistency
description: Describes how Resources coordinates its cache, committed storage, value buffers, and streaming iterators.
tags: [resources, cache, storage, concurrency]
sources:
  - id: modern-resources
    resource: ../../../DBreeze.Net8/Engine/DBreezeResources.cs
  - id: shared-resources
    resource: ../../../DBreeze/Engine/DBreezeResources.cs
  - id: regression-checks
    resource: ../../../DBreeze.Storage.Contracts/ResourceContracts.cs
---
# Storage and cache

`DBreezeResources` owns its serialized value buffers. It copies nonempty buffers
on insertion and before converting a value for a caller, including with a custom
deserializer. `null`, an empty array, and a missing key have distinct storage and
cache states. A point read can return `null` for either a stored null or a
missing key. A persisted null can appear in prefix results.

The storage write lock serializes mutations. A prefix cursor takes the read
lock for one step. The cursor can consult and fill the cache while its captured
version is current. The lock makes the version check and cache fill atomic
with respect to mutations. Once the version changes, the cursor reads values
from its trie traversal. Concurrent writes can affect the results across steps.
A cached persisted value can serve as the equality check for
`InsertWithVerification`, so cache admission must obey the same version rule
as point reads. [Modern implementation][modern] · [Shared implementation][shared]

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
