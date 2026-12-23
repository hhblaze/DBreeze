---
type: report
title: "№ 7.10. Область изменений по целевым сборкам"
description: "Проекты, включающие общие исходники DBreeze, и границы проверки их совместимости."
sources:
  - id: matrices
    resource: "../../../../../DBreeze.Net8/VectorLayer/HNSW/TurboQuantMath.cs"
  - id: transform
    resource: "../../../../../DBreeze/VectorLayer/HNSW/SmallWorld.Storage.cs"
  - id: portable
    resource: "../../../../../NETPortable/DBreezeTMP.csproj"
  - id: matrix
    resource: "../../../../../../DBreezeRust/.artifacts/net8-release-buffers-20261222/targets/comparison.tsv"
---

# № 7.10. Область изменений по целевым сборкам

## № 7.10. Какие проекты используют общие файлы

[Сравнение с 1.143](../../../../../../DBreezeRust/.artifacts/net8-release-buffers-20261222/target-build.py) охватывает исходники библиотек относительно 9cf5f3a. [Список Compile и условные символы](../../../../../../DBreezeRust/.artifacts/net8-release-buffers-20261222/targets/sources.tsv) получены через MSBuild. Для каждого файла Roslyn сравнил активные лексемы со старым текстом при символах соответствующей конфигурации. Это показывает, где код изменился при компиляции. Из этого нельзя заключить, что поведение каждого метода изменилось. Файлы тестов и документация в 99 исходников не входят.

### Что потребовало исправлений

Изменение кеша матриц в [№ 6.23](N160-turbo-cache.md) затронуло три проекта, которые подключают [TurboQuantMath.cs](../../../../../DBreeze.Net8/VectorLayer/HNSW/TurboQuantMath.cs#L55) из каталога .NET 8. Сборкам .NET Standard 2.1, .NET Core 3.1 и .NET 6 недоступны интерфейсы обобщённой математики и T.CreateTruncating. Кроме того, [Transform](../../../../../DBreeze/VectorLayer/HNSW/SmallWorld.Storage.cs#L398) передавал номер генератора вместо матрицы. В этих трёх проектах используется явная запись float или double без упаковки коэффициентов в object. Для DBreeze.Net8 сохранены обобщённая математика и матрица из настроек графа. В старой ветви без NET6FUNC осталась передача номера генератора.

В [DBreezeTMP](../../../../../NETPortable/DBreezeTMP.csproj#L81) уже в исходной 1.143 отсутствовали ссылки на BufferedWriteSet.cs и DurabilityTestHooks.cs. Они добавлены так же, как в DBreeze.Portable. Проект проверен отдельно. У него нет работоспособной сборки 1.143 для сравнения публичных членов. Это изменение состава проекта, без включения тестовых хуков.

### Проверки и границы совместимости

- Все семь проектов собраны в Debug и Release на Windows AMD64. [Сборки](../../../../../../DBreezeRust/.artifacts/net8-release-buffers-20261222/target-build.log), [первичная диагностика](../../../../../../DBreezeRust/.artifacts/net8-release-buffers-20261222/../net8-buffers-stats-20261222/target-build.log), [повтор для Core 3.1 с локальными сборками](../../../../../../DBreezeRust/.artifacts/net8-release-buffers-20261222/../net8-buffers-stats-20261222/trial-targets.log). У пяти дополнительных проектов с исправным эталоном [публичные члены](../../../../../../DBreezeRust/.artifacts/net8-release-buffers-20261222/target-api.log) совпали с 1.143 для каждой конфигурации. У DBreeze.Net8 сверены 1 271 сигнатура и имя. Проверки не включают разрешение подписанных зависимостей развёрнутого приложения.
- [54 перекрёстных чтения](../../../../../../DBreezeRust/.artifacts/net8-release-buffers-20261222/targets/runs/graphs/cross.tsv) охватили десять DLL. Каждый писатель сохранил 1 088 точек. Каждый читатель воспроизвёл 4 479 строк проверки писателя, включая 1 083 записи форматов 6 и 7. Для каждой из трёх целевых сборок результаты до и после полностью совпали. [Независимо созданные графы](../../../../../../DBreezeRust/.artifacts/net8-release-buffers-20261222/target-graphs.log) у 1.138 и 1.143 различаются. Сравнение при обмене проведено на одних и тех же файлах.
- [32 дополнительные цепочки](../../../../../../DBreezeRust/.artifacts/net8-release-buffers-20261222/targets/runs/regular/ordinary.tsv) включают DBreeze, DBreeze.NetStandard, DBreeze.NetCoreApp и DBreeze.Net5. Оба варианта каждой сборки читали и дополняли файлы 1.138, затем 1.138 проверяла их. Во втором направлении рабочая .NET 8 дополняла их собственные файлы. Проверены обычное и альтернативное размещение. Все 64 комплекта основной таблицы, .rol и .rhp совпали с эталоном.
- Portable требует настроенного FSFactory. Со [штатной реализацией](../../../../../NETPortable/__Prereq/FSFactory.cs) проверены MEMORY и [девять цепочек DISK](../../../../../../DBreezeRust/.artifacts/net8-release-buffers-20261222/port.log) между двумя версиями DBreeze.Portable и исправленной DBreezeTMP. В каждой цепочке запись в две таблицы, Commit, изменение и Rollback с контролем 96 строк в каждой таблице. [Клиент](../../../../../../DBreezeRust/.artifacts/net8-release-buffers-20261222/Port.cs).
- Все эти файлы и чтение проверены локально в процессе .NET 8. Не проверены установка и выполнение на каждой исторической платформе, подписанные пакеты и развёртывание под другой ОС. Этот набор проверок не разрешает открывать любой новый формат старой библиотекой. Ограничения отдельных индексов сохраняются.

### Матрица исходников

В обеих конфигурациях состав и отметки совпадают. Знак + означает различие активного кода, = означает совпадение, точка означает отсутствие файла в проекте. [Все 578 сравнений](../../../../../../DBreezeRust/.artifacts/net8-release-buffers-20261222/targets/comparison.tsv) включают число активных лексем.

| Код | Проект | Подключено файлов | Активный код различается |
|---|---|---:|---:|
| 472 | DBreeze | 35 | 17 |
| P | DBreeze.Portable | 22 | 9 |
| TMP | DBreezeTMP | 22 | 9 |
| Std | DBreeze.NetStandard | 37 | 18 |
| Core | DBreeze.NetCoreApp | 37 | 18 |
| 6 | DBreeze.Net5 | 38 | 18 |
| 8 | DBreeze.Net8 | 98 | 96 |

| Исходник | 472 | P | TMP | Std | Core | 6 | 8 |
|---|---:|---:|---:|---:|---:|---:|---:|
| [DBreeze.Net5/Utils/MultiKeyConcurrentSortedDictionary.cs](../../../../../DBreeze.Net5/Utils/MultiKeyConcurrentSortedDictionary.cs) | · | · | · | · | · | = | + |
| [DBreeze.Net8/DataStructures/DataAsTree.cs](../../../../../DBreeze.Net8/DataStructures/DataAsTree.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/DataTypes/DataTypesConvertor.cs](../../../../../DBreeze.Net8/DataTypes/DataTypesConvertor.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Diagnostic/SpeedStatistic.cs](../../../../../DBreeze.Net8/Diagnostic/SpeedStatistic.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Engine/DBreezeConfiguration.Lifetime.cs](../../../../../DBreeze.Net8/Engine/DBreezeConfiguration.Lifetime.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Engine/DBreezeEngine.cs](../../../../../DBreeze.Net8/Engine/DBreezeEngine.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Engine/DBreezeRemoteEngine.cs](../../../../../DBreeze.Net8/Engine/DBreezeRemoteEngine.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Engine/DBreezeResources.cs](../../../../../DBreeze.Net8/Engine/DBreezeResources.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Engine/Scheme.cs](../../../../../DBreeze.Net8/Engine/Scheme.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/LianaTrie/CommittedReadNodeCache.cs](../../../../../DBreeze.Net8/LianaTrie/CommittedReadNodeCache.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/LianaTrie/Iterations/Forward.Net8.cs](../../../../../DBreeze.Net8/LianaTrie/Iterations/Forward.Net8.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/LianaTrie/LTrieGenerationNode.cs](../../../../../DBreeze.Net8/LianaTrie/LTrieGenerationNode.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/LianaTrie/LTrieKidsInNode.cs](../../../../../DBreeze.Net8/LianaTrie/LTrieKidsInNode.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/LianaTrie/LTrieRootNode.cs](../../../../../DBreeze.Net8/LianaTrie/LTrieRootNode.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/LianaTrie/LTrieRow.cs](../../../../../DBreeze.Net8/LianaTrie/LTrieRow.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/LianaTrie/LTrieWriteCache.cs](../../../../../DBreeze.Net8/LianaTrie/LTrieWriteCache.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/LianaTrie/LianaTrie.cs](../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/LianaTrie/NestedTables/NestedTableInternal.Binding.cs](../../../../../DBreeze.Net8/LianaTrie/NestedTables/NestedTableInternal.Binding.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/LianaTrie/NestedTables/NestedTableStorage.cs](../../../../../DBreeze.Net8/LianaTrie/NestedTables/NestedTableStorage.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/LianaTrie/NestedTables/NestedTablesCoordinator.cs](../../../../../DBreeze.Net8/LianaTrie/NestedTables/NestedTablesCoordinator.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/SchemeInternal/Sheme.OpenTable.cs](../../../../../DBreeze.Net8/SchemeInternal/Sheme.OpenTable.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/SchemeInternal/Sheme.UserTable.cs](../../../../../DBreeze.Net8/SchemeInternal/Sheme.UserTable.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Storage/BufferedWriteSet.cs](../../../../../DBreeze.Net8/Storage/BufferedWriteSet.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Storage/FSR.RestorePaths.cs](../../../../../DBreeze.Net8/Storage/FSR.RestorePaths.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Storage/FSR.RestorePublication.cs](../../../../../DBreeze.Net8/Storage/FSR.RestorePublication.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Storage/FSR.RestoreSource.cs](../../../../../DBreeze.Net8/Storage/FSR.RestoreSource.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Storage/FSR.cs](../../../../../DBreeze.Net8/Storage/FSR.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Storage/MSR.cs](../../../../../DBreeze.Net8/Storage/MSR.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Storage/MemoryStorage.cs](../../../../../DBreeze.Net8/Storage/MemoryStorage.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Storage/MemoryTableData.cs](../../../../../DBreeze.Net8/Storage/MemoryTableData.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Storage/RemoteJournalRecovery.cs](../../../../../DBreeze.Net8/Storage/RemoteJournalRecovery.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Storage/StorageLayer.cs](../../../../../DBreeze.Net8/Storage/StorageLayer.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/TextSearch/TextDeferredIndexer.cs](../../../../../DBreeze.Net8/TextSearch/TextDeferredIndexer.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/TextSearch/TextSearchHandler.cs](../../../../../DBreeze.Net8/TextSearch/TextSearchHandler.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/TextSearch/TextSearchTable.Range.cs](../../../../../DBreeze.Net8/TextSearch/TextSearchTable.Range.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/TextSearch/WABI.cs](../../../../../DBreeze.Net8/TextSearch/WABI.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Transactions/RandomKeySorter.cs](../../../../../DBreeze.Net8/Transactions/RandomKeySorter.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Transactions/Transaction.Net8.cs](../../../../../DBreeze.Net8/Transactions/Transaction.Net8.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Transactions/Transaction.Vector.cs](../../../../../DBreeze.Net8/Transactions/Transaction.Vector.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Transactions/Transaction.cs](../../../../../DBreeze.Net8/Transactions/Transaction.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Transactions/TransactionTablesLocker.cs](../../../../../DBreeze.Net8/Transactions/TransactionTablesLocker.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Transactions/TransactionUnit.cs](../../../../../DBreeze.Net8/Transactions/TransactionUnit.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Transactions/TransactionsCoordinator.cs](../../../../../DBreeze.Net8/Transactions/TransactionsCoordinator.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Transactions/TransactionsJournal.cs](../../../../../DBreeze.Net8/Transactions/TransactionsJournal.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/BiserBinaryCursor.cs](../../../../../DBreeze.Net8/Utils/BiserBinaryCursor.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/BiserDates.cs](../../../../../DBreeze.Net8/Utils/BiserDates.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/BiserJsonText.cs](../../../../../DBreeze.Net8/Utils/BiserJsonText.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/BiserProtoReader.cs](../../../../../DBreeze.Net8/Utils/BiserProtoReader.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/BloomFilter.cs](../../../../../DBreeze.Net8/Utils/BloomFilter.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/BrotliFileOutput.cs](../../../../../DBreeze.Net8/Utils/BrotliFileOutput.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/BytesProcessing.cs](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/CompressedInput.cs](../../../../../DBreeze.Net8/Utils/CompressedInput.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/CompressionBrotli.cs](../../../../../DBreeze.Net8/Utils/CompressionBrotli.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/DbReaderWriterLock.cs](../../../../../DBreeze.Net8/Utils/DbReaderWriterLock.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/DeepCopyByExpressionTrees.cs](../../../../../DBreeze.Net8/Utils/DeepCopyByExpressionTrees.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/MultiKeyPath.cs](../../../../../DBreeze.Net8/Utils/MultiKeyPath.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/MurMurHash.cs](../../../../../DBreeze.Net8/Utils/MurMurHash.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/StringProcessing.cs](../../../../../DBreeze.Net8/Utils/StringProcessing.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/TemporalXml.cs](../../../../../DBreeze.Net8/Utils/TemporalXml.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/XmlObjectContract.cs](../../../../../DBreeze.Net8/Utils/XmlObjectContract.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/Utils/XmlSerializator.cs](../../../../../DBreeze.Net8/Utils/XmlSerializator.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/VectorLayer/HNSW/CosineDistance.cs](../../../../../DBreeze.Net8/VectorLayer/HNSW/CosineDistance.cs) | · | · | · | · | · | · | + |
| [DBreeze.Net8/VectorLayer/HNSW/TurboQuantMath.cs](../../../../../DBreeze.Net8/VectorLayer/HNSW/TurboQuantMath.cs) | · | · | · | + | + | + | + |
| [DBreeze.NetStandard/Utils/Compression.cs](../../../../../DBreeze.NetStandard/Utils/Compression.cs) | · | = | = | = | = | = | + |
| [DBreeze/DataTypes/Row.cs](../../../../../DBreeze/DataTypes/Row.cs) | + | + | + | + | + | + | + |
| [DBreeze/Engine/DBreezeConfiguration.cs](../../../../../DBreeze/Engine/DBreezeConfiguration.cs) | + | · | · | + | + | + | + |
| [DBreeze/Exceptions/DBreezeException.cs](../../../../../DBreeze/Exceptions/DBreezeException.cs) | = | = | = | = | = | = | + |
| [DBreeze/LianaTrie/Iterations/Backward.cs](../../../../../DBreeze/LianaTrie/Iterations/Backward.cs) | + | + | + | + | + | + | + |
| [DBreeze/LianaTrie/Iterations/Forward.cs](../../../../../DBreeze/LianaTrie/Iterations/Forward.cs) | + | + | + | + | + | + | + |
| [DBreeze/LianaTrie/LTrieRootNode.cs](../../../../../DBreeze/LianaTrie/LTrieRootNode.cs) | + | + | + | + | + | + | · |
| [DBreeze/LianaTrie/NestedTables/NestedTable.cs](../../../../../DBreeze/LianaTrie/NestedTables/NestedTable.cs) | + | + | + | + | + | + | + |
| [DBreeze/LianaTrie/NestedTables/NestedTableInternal.cs](../../../../../DBreeze/LianaTrie/NestedTables/NestedTableInternal.cs) | + | + | + | + | + | + | + |
| [DBreeze/Objects/DBreezeIndex.cs](../../../../../DBreeze/Objects/DBreezeIndex.cs) | = | = | = | = | = | = | + |
| [DBreeze/Storage/Backup/Backup.cs](../../../../../DBreeze/Storage/Backup/Backup.cs) | + | · | · | + | + | + | + |
| [DBreeze/Storage/Backup/BackupRestorer.cs](../../../../../DBreeze/Storage/Backup/BackupRestorer.cs) | + | · | · | + | + | + | + |
| [DBreeze/Storage/RISR.cs](../../../../../DBreeze/Storage/RISR.cs) | + | + | + | + | + | + | + |
| [DBreeze/Storage/RemoteInstance/RemoteInstanceCommander.cs](../../../../../DBreeze/Storage/RemoteInstance/RemoteInstanceCommander.cs) | + | · | · | + | + | + | + |
| [DBreeze/Storage/RemoteInstance/RemoteTable.cs](../../../../../DBreeze/Storage/RemoteInstance/RemoteTable.cs) | + | · | · | + | + | + | + |
| [DBreeze/Storage/RemoteInstance/RemoteTablesHandler.cs](../../../../../DBreeze/Storage/RemoteInstance/RemoteTablesHandler.cs) | + | · | · | + | + | + | + |
| [DBreeze/Storage/TrieSettings.cs](../../../../../DBreeze/Storage/TrieSettings.cs) | + | + | + | + | + | + | + |
| [DBreeze/TextSearch/SBlock.cs](../../../../../DBreeze/TextSearch/SBlock.cs) | = | = | = | = | = | = | + |
| [DBreeze/TextSearch/TextSearchTable.cs](../../../../../DBreeze/TextSearch/TextSearchTable.cs) | + | + | + | + | + | + | + |
| [DBreeze/Transactions/TransactionJournalPayloadCodec.cs](../../../../../DBreeze/Transactions/TransactionJournalPayloadCodec.cs) | = | = | = | = | = | = | + |
| [DBreeze/Utils/Biser.cs](../../../../../DBreeze/Utils/Biser.cs) | = | = | = | = | = | = | + |
| [DBreeze/Utils/BiserDecoder.cs](../../../../../DBreeze/Utils/BiserDecoder.cs) | = | = | = | = | = | = | + |
| [DBreeze/Utils/BiserEncoder.cs](../../../../../DBreeze/Utils/BiserEncoder.cs) | = | = | = | = | = | = | + |
| [DBreeze/Utils/BiserJsonDecoder.cs](../../../../../DBreeze/Utils/BiserJsonDecoder.cs) | = | = | = | = | = | = | + |
| [DBreeze/Utils/BiserJsonEncoder.cs](../../../../../DBreeze/Utils/BiserJsonEncoder.cs) | = | = | = | = | = | = | + |
| [DBreeze/Utils/BiserJsonSettings.cs](../../../../../DBreeze/Utils/BiserJsonSettings.cs) | = | = | = | = | = | = | = |
| [DBreeze/Utils/FastRandom.cs](../../../../../DBreeze/Utils/FastRandom.cs) | = | · | · | = | = | = | + |
| [DBreeze/Utils/MultiKeyDictionaryTyped.cs](../../../../../DBreeze/Utils/MultiKeyDictionaryTyped.cs) | = | = | = | = | = | = | + |
| [DBreeze/Utils/MultiKeySortedDictionaryTyped.cs](../../../../../DBreeze/Utils/MultiKeySortedDictionaryTyped.cs) | = | = | = | = | = | = | + |
| [DBreeze/VectorLayer/HNSW/HNSW.Composer.cs](../../../../../DBreeze/VectorLayer/HNSW/HNSW.Composer.cs) | + | · | · | + | + | + | + |
| [DBreeze/VectorLayer/HNSW/SmallWorld.Caches.cs](../../../../../DBreeze/VectorLayer/HNSW/SmallWorld.Caches.cs) | = | · | · | = | = | = | + |
| [DBreeze/VectorLayer/HNSW/SmallWorld.Graph.cs](../../../../../DBreeze/VectorLayer/HNSW/SmallWorld.Graph.cs) | = | · | · | = | = | = | + |
| [DBreeze/VectorLayer/HNSW/SmallWorld.Node.cs](../../../../../DBreeze/VectorLayer/HNSW/SmallWorld.Node.cs) | = | · | · | = | = | = | + |
| [DBreeze/VectorLayer/HNSW/SmallWorld.Storage.cs](../../../../../DBreeze/VectorLayer/HNSW/SmallWorld.Storage.cs) | + | · | · | + | + | + | + |
| [DBreeze/VectorLayer/HNSW/TurboQuantParams.cs](../../../../../DBreeze/VectorLayer/HNSW/TurboQuantParams.cs) | = | · | · | = | = | = | = |
| [DBreeze/VectorLayer/HNSW/VectorTran.cs](../../../../../DBreeze/VectorLayer/HNSW/VectorTran.cs) | = | · | · | = | = | = | + |

[Измерения в .NET 8](../measurements.md#22-декабря-2026-года--71-76-и-710-выделения-памяти-точность-счётчиков-и-целевые-сборки) · [Временные буферы](N098-temporary-buffers.md) · [Счётчики](N148-speed-statistic.md)
