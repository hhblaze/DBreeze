---
okf_version: "0.2"
---
# DBreeze Knowledge

Implementation knowledge maintained with DBreeze changes, following the
[OKF specification](https://github.com/GoogleCloudPlatform/open-knowledge-format/blob/main/SPEC.md).
Repository workflow: [AGENTS.md](../../../AGENTS.md).
Compact production usage: [DBreeze skill](../DBreeze_skill.md).

## Transactions

- [Read-modify-write synchronization](transaction-read-modify-write.md) - Prevent lost updates by reserving tables before dependent reads, even for one table.

## Engine Resources

- [Resources cache and storage consistency](resources-consistency.md) - Cache admission, removal, buffer ownership, and prefix iterator lifetime.

## Utilities

- [CloneByExpressionTree](clone-by-expression-tree.md) - Deep cloning of nested application data using cached expression-tree delegates, with production constraints.

## Target frameworks

- [Сборки .NET 8 и .NET 11](modern-targets.md) — общие исходники, Deployer, выбор NuGet, тесты и совместимость числовых ключей.

## Compatibility audits

- [Платформы DBreeze.Net8](net8-audit/platforms.md) — проверенные среды, перенос файлов и особенности публикации.
- [Аудит совместимости DBreeze .NET 8](net8-audit/index.md) — контекст, реестр решений, файлы и разбор наблюдений на русском языке.

## History

- [Update log](log.md) - Changes to this knowledge bundle.
