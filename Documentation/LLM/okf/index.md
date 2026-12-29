---
okf_version: "0.2"
---
# DBreeze Knowledge

Implementation knowledge maintained with DBreeze changes, following the
[OKF specification](https://github.com/GoogleCloudPlatform/open-knowledge-format/blob/main/SPEC.md).
Repository workflow: [AGENTS.md](../../../AGENTS.md).
Compact production usage: [DBreeze skill](../DBreeze_skill.md).

## Development principles

- [BM25 transaction and maintenance memory](bm25-memory.md) — draft lifetime, per-bucket packing and bounds on Verify results.

- [Transactional BM25, BM25F and TextHybridRRFSearch](text-bm25.md) — [Unicode1 and setup](text-bm25.md#tokenization-and-index-lifetime), [deferred writes](text-bm25.md#deferred-writes), [isolated queue](text-bm25.md#isolated-bm25-queue), streaming page updates, verification, migration and reader lifetime.

- [Development principles for DBreeze and DBreezeRust](engine-principles.md) — data safety, compatibility, concurrency, performance under load, memory use, and file growth.

## Performance

- [RandomKeySorter within one transaction](rks-batches.md) — explicit flushing, memory, repeated keys and experimental alternatives.

- [BM25 update and deletion audit](bm25-churn-audit.md) — posting churn, heap retention, file sizes after rollback and old graph generations.

- [WABI document IDs in the 1.149 candidate](performance-1.149.md#wabi-document-ids) — writer path, fallback, [timings, allocations and file compatibility](../../Audit/DBreeze_1.149_wabi_ids.md).

- [Large mapped tables in the revised 1.149 candidate](../../Audit/DBreeze_1.149_large_tables.md) — view boundaries, the 256 GiB configuration budget, optional shared limits and measured costs.

- [1.149 read design and earlier measurements](performance-1.149.md) — mapped read budget, point reads and WABI. [Benchmark against DBreezeRust](../../Audit/DBreeze_1.149_vs_Rust.md) · [Interactive report](../../Audit/DBreeze_1.149_vs_Rust.html)

## Releases

- [DBreeze 1.150](release-1.150.md) — package identities, ranked search, test coverage and the [current SQLite comparison](../../benchmarks/DBreezeVsSQLite.md).

- [DBreeze 1.147.2026.1224](audit-1.147.md) — HNSW writer ownership after a search, diagnostics for existing graphs and compatibility with 1.146.

- [DBreeze 1.146.2026.1224](audit-1.146.md) — deferred WABI tasks during table maintenance, HNSW clear, file exchange and measurements.

- [DBreeze 1.145](release-1.145.md) — local recovery, nested parent replacement and offline registration in .NET 8 and .NET 11.

## Transactions

- [Read-modify-write synchronization](transaction-read-modify-write.md) - Prevent lost updates by reserving tables before dependent reads, even for one table.

## Engine Resources

- [Resources cache and storage consistency](resources-consistency.md) - Cache admission, removal, buffer ownership, and prefix iterator lifetime.

## Utilities

- [CloneByExpressionTree](clone-by-expression-tree.md) - Deep cloning of nested application data using cached expression-tree delegates, with production constraints.

## Target frameworks

- [Сборки .NET 8 и .NET 11](modern-targets.md) — общие исходники, Deployer, выбор NuGet, тесты и совместимость числовых ключей.

## Compatibility audits

- [1.148. Построение графа и поиск Top-10](net8-audit/hnsw-148.md) — скорость по режимам хранения, выделения памяти, точность и обмен графами.

- [1.148. Крупная запись и случайные изменения](net8-audit/random-insert-148.md#крупная-запись-и-случайные-изменения) — загрузка 10 и 20 млн строк, индекс отката, пакетные фиксации и тесты совместимости.
- [RI-147 и RI-147B. Кандидат 1.148 и короткие транзакции](net8-audit/random-insert-148.md) — кеш ветвей, перезапись, память и проверка совместимости с 1.147.
- [RI-147. Случайная вставка в 1.147](net8-audit/findings/random-insert-147.md) — стоимость смены ветвей, обновления, память длинной транзакции и модель кеша.
- [Платформы DBreeze.Net8](net8-audit/platforms.md) — проверенные среды, перенос файлов и особенности публикации.
- [Аудит совместимости DBreeze .NET 8](net8-audit/index.md) — контекст, реестр решений, файлы и разбор наблюдений на русском языке.

## History

- [Update log](log.md) - Changes to this knowledge bundle.
