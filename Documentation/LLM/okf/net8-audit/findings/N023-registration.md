---
type: report
title: "№ 4.29. Закрепление проверенных путей при перезапуске"
description: "Регистрация размещения в закрытой базе, проверка до открытия журнала, перенос и границы совместимости."
sources:
  - id: auxiliaryMarker
    resource: "../../../../../DBreeze.Net8/Engine/Scheme.cs#L613"
  - id: auxiliaryDecision
    resource: "../../../../../DBreeze.Net8/Transactions/TransactionsJournal.cs#L212"
  - id: auxiliaryTests
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L2056"
  - id: auxiliaryEvidence
    resource: "../../../../../../DBreezeRust/.artifacts/net8-auxiliary-marker-20261223/SystemMarker.cs"
  - id: windowsOpenLinks
    resource: "../../../../../DBreeze.Net8/Storage/FSR.cs#L435"
  - id: windowsLinkCount
    resource: "../../../../../DBreeze.Net8/Storage/FSR.RestorePaths.cs#L150"
  - id: windowsOpenLinksTest
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1661"
  - id: registeredAuxiliaryOpen
    resource: "../../../../../DBreeze.Net8/Engine/Scheme.cs#L591"
  - id: registeredAuxiliaryRun
    resource: "../../../../../DBreeze.Net8/Engine/DBreezeEngine.cs#L307"
  - id: registeredAuxiliaryTests
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L2021"
  - id: registrationOwnership
    resource: "../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L122"
  - id: registrationOwnershipTests
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1710"
  - id: registrationOwnershipCases
    resource: "../../../../../../DBreezeRust/.artifacts/net8-registration-ownership-20261223/Register.cs"
  - id: copyLinkCount
    resource: "../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L485"
  - id: copyExternalTests
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1830"
  - id: copyExternalExamples
    resource: "../../../../../../DBreezeRust/.artifacts/net8-copy-external-20261223/Third.cs"
  - id: closedMove
    resource: "../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L308"
  - id: closedMoveTest
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1942"
  - id: closedMoveBackup
    resource: "../../../../../DBreeze.Net8.Tests/BackupActionTests.cs#L195"
  - id: closedMoveEvidence
    resource: "../../../../../../DBreezeRust/.artifacts/net8-closed-move-20261223/final-exchanges/cases.tsv"
  - id: registrationAuxiliary
    resource: "../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L101"
  - id: registrationAuxiliaryTest
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L2093"
  - id: registrationAuxiliaryBackup
    resource: "../../../../../DBreeze.Net8.Tests/BackupActionTests.cs#L151"
  - id: registrationAuxiliaryResults
    resource: "../../../../../../DBreezeRust/.artifacts/net8-registration-system-20261223/new-pinned.tsv"
  - id: registrationMode
    resource: "../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L176"
  - id: registrationModeTest
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L2164"
  - id: registrationModeArchive
    resource: "../../../../../DBreeze.Net8.Tests/BackupActionTests.cs#L173"
  - id: registrationModeProof
    resource: "../../../../../../DBreezeRust/.artifacts/net8-registration-mode-20261223/new-pinned.tsv"
  - id: systemFilesCapture
    resource: "../../../../../DBreeze.Net8.Tests/VerifiedDiskPlacement.cs#L110"
  - id: systemFilesCheck
    resource: "../../../../../DBreeze.Net8/Engine/Scheme.cs#L531"
  - id: systemFilesTest
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1857"
  - id: systemFilesProof
    resource: "../../../../../../DBreezeRust/.artifacts/net8-system-files-20261223/pending/results.tsv"
  - id: copyIdentity
    resource: "../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L470"
  - id: copyIdentityTest
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1761"
  - id: copyIdentityResults
    resource: "../../../../../../DBreezeRust/.artifacts/net8-copy-fileids-20261223/links-after-pinned.tsv"
  - id: copyOf
    resource: "../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L291"
  - id: copyRegression
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1574"
  - id: copyBackup
    resource: "../../../../../DBreeze.Net8.Tests/BackupActionTests.cs#L181"
  - id: copyMatrix
    resource: "../../../../../../DBreezeRust/.artifacts/net8-copy-compare-20261223/exchanges/matrix.tsv"
  - id: registrationFiles
    resource: "../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L165"
  - id: registrationCases
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1517"
  - id: registrationBackupCheck
    resource: "../../../../../DBreeze.Net8.Tests/BackupActionTests.cs#L162"
  - id: registrationEvidence
    resource: "../../../../../../DBreezeRust/.artifacts/net8-registration-files-20261223/after-move.tsv"
  - id: windowsJournalReference
    resource: "../../../../../DBreeze.Net8.Tests/VerifiedDiskPlacement.cs#L100"
  - id: windowsSystemPreflight
    resource: "../../../../../DBreeze.Net8/Engine/Scheme.cs#L511"
  - id: windowsSystemHandles
    resource: "../../../../../DBreeze.Net8/Storage/FSR.RestorePaths.cs#L215"
  - id: windowsJournalChecks
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1427"
  - id: windowsJournalExchange
    resource: "../../../../../../DBreezeRust/.artifacts/net8-journal-identity-20261222/recovery/exchange.tsv"
  - id: registeredJournalOpen
    resource: "../../../../../DBreeze.Net8/Transactions/TransactionsJournal.cs#L170"
  - id: registeredJournalReset
    resource: "../../../../../DBreeze.Net8/Storage/FSR.cs#L1112"
  - id: registeredJournalTests
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1371"
  - id: registeredJournalInterruptions
    resource: "../../../../../../DBreezeRust/.artifacts/net8-registered-journal-20261222/cases/stops.tsv"
  - id: schemaLogCleanup
    resource: "../../../../../DBreeze.Net8/Storage/FSR.cs#L554"
  - id: schemaLogApproval
    resource: "../../../../../DBreeze.Net8/Engine/DBreezeEngine.cs#L299"
  - id: schemaLogTests
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1316"
  - id: schemaRecoveryCases
    resource: "../../../../../../DBreezeRust/.artifacts/net8-schema-recycle-20261222/large/results.tsv"
  - id: createdWindowsTable
    resource: "../../../../../DBreeze.Net8/Engine/Scheme.cs#L1320"
  - id: createdWindowsTests
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1261"
  - id: createdWindowsCases
    resource: "../../../../../../DBreezeRust/.artifacts/net8-new-table-files-20261222/fresh.tsv"
  - id: liveWindowsTable
    resource: "../../../../../DBreeze.Net8/Engine/Scheme.cs#L563"
  - id: liveWindowsHandles
    resource: "../../../../../DBreeze.Net8/Storage/FSR.RestorePaths.cs#L204"
  - id: liveWindowsTests
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1171"
  - id: liveWindowsCases
    resource: "../../../../../../DBreezeRust/.artifacts/net8-live-file-set-20261222/live2.tsv"
  - id: createRegistered
    resource: "../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L244"
  - id: createRegisteredTests
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1122"
  - id: createExchange
    resource: "../../../../../../DBreezeRust/.artifacts/net8-create-registered-20261222/cross/results.tsv"
  - id: windowsRollbackCheck
    resource: "../../../../../DBreeze.Net8/Engine/Scheme.cs#L490"
  - id: windowsRollbackTests
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1030"
  - id: windowsRollbackScope
    resource: "../../../../../../DBreezeRust/.artifacts/net8-recovery-file-set-20261222/scope/limits.tsv"
  - id: windowsFileSet
    resource: "../../../../../../DBreezeRust/.artifacts/net8-windows-file-set-20261222/fixed/results.tsv"
  - id: windowsFileSetTests
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L909"
  - id: existingDiskFiles
    resource: "../../../../../../DBreezeRust/.artifacts/net8-registered-user-files-20261222/fixed/matrix.tsv"
  - id: requiredRegistration
    resource: "../../../../../../DBreezeRust/.artifacts/net8-require-registration-20261222/cross/matrix.tsv"
  - id: remoteMatrix
    resource: "../../../../../../DBreezeRust/.artifacts/net8-placement-route-20261222/traffic/rows.tsv"
  - id: startup
    resource: "../../../../../DBreeze.Net8/Engine/DBreezeEngine.cs"
  - id: scheme
    resource: "../../../../../DBreeze.Net8/Engine/Scheme.cs"
  - id: record
    resource: "../../../../../DBreeze.Net8/Engine/DiskPlacementRecord.cs"
  - id: maintenance
    resource: "../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs"
  - id: tests
    resource: "../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs"
  - id: archive
    resource: "../../../../../DBreeze.Net8.Tests/BackupActionTests.cs"
  - id: writer
    resource: "../../../../../DBreeze.Net8/Storage/FSR.cs"
  - id: exchange
    resource: "../../../../../../DBreezeRust/.artifacts/net8-placement-schema-20261222/exchange.py"
---

# № 4.29. Закрепление проверенных путей при перезапуске

**Решение от 23 декабря 2026 года.** № 4.29 согласована с ограничением совместимости. Используйте независимый эталон конкретной базы и OpenRegistered. Для старого незарегистрированного каталога риск ошибки в пути сохраняется. [Сверка двух экземпляров](../acceptance.md#файлы-и-повторное-открытие). Ранние записи ниже отражают состояние на момент соответствующего опыта.

**Когда это полезно.** В двух базах есть файл 10000001. Путь к orders по ошибке изменили на каталог второго экземпляра. Без записи в журнале транзакций проверка [№ 4.29.4](N023-journal-files.md) не сработает. После регистрации обычный конструктор DBreeze.Net8 откажет до открытия файла orders. База без регистрации сохранит прежнее поведение.

**Граница решения.** [Старые файлы двух разных историй](N023-placement.md#две-истории-с-одинаковыми-файлами) могут совпадать побайтно. Автоматически закрепив путь при первом чтении, можно навсегда одобрить ошибку. Поэтому приложение выбирает независимо проверенный вариант один раз. Для уже работающих баз регистрация добровольная. № 4.29 остаётся открытой для запусков без такого эталона.

## № 4.29. Создание зарегистрированной базы

**Только для новой локальной базы DISK.** Раньше перед Register нужно было открыть базу обычным способом, закрыть её и зарегистрировать. Обычный Open принимает и уже существующую базу. Если два модуля выбрали одну папку, такой запуск мог вернуть согласованные на вид данные другого модуля ещё до регистрации. После прерывания между открытием и регистрацией в папке могла остаться обычная незарегистрированная база.

Для установки нового экземпляра выберите отсутствующую основную папку, отдельные каталоги данных модуля и проверенные абсолютные пути. Подключите три исходных файла из [инструкции](#как-включить). Открывайте модуль после успешного создания.

~~~csharp
var rules = new Dictionary<string, string> { ["orders"] = ordersFolder };
var approved = new DBreeze.Deployment.VerifiedDiskPlacement(mainFolder, rules);
approved.CreateRegistered(); // один раз при установке
using var db = approved.OpenRegistered(mainFolder, rules); // каждый запуск
~~~

[CreateRegistered](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L244) записывает в схему отпечаток конечной папки и правил. Помощник создаёт схему, журнал и их файлы отката в отдельной соседней папке. Оба дерева закрываются до переименования каталога. Если два процесса создают один экземпляр, только один может занять конечное имя. Для уже существующей папки, в том числе пустой, метод выдаёт IOException. Для работы с имеющейся базой следуйте разделу ниже. Создание не запускает прикладной код и не открывает альтернативные каталоги.

**Границы.** Требуются права на создание и переименование папки в родительском каталоге. При прерывании до переименования может остаться временная папка .dbreeze- с уникальным именем. Убедитесь, что создание завершилось, и проверьте происхождение каталога перед очисткой. При неопределённом исходе проверьте основную папку и OpenRegistered. Не создавайте базу автоматически при отсутствии тома. Проверка не гарантирует сохранность при отказе накопителя. После установки включайте инкрементальное архивирование с полного согласованного снимка. Метод не записывает установку в старую цепочку архива.

**Проверки на Windows AMD64.** В [регрессионном тесте](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1122) обычный запуск с другими правилами отклонён до создания пользовательских таблиц. В каждом из 12 повторов с четырьмя одновременными создателями только один смог создать базу, его правила сохранились. 1.138 и 1.143 записали первые строки и обновили значения в новой схеме. Обновлённая DLL после них сохранила проверку правил. Прежние DLL её не выполняют. Изменения пользовательского формата и публичного API отсутствуют. Для прежних баз без сведений о размещении [№ 4.29](N023-placement.md#две-истории-с-одинаковыми-файлами) остаётся открытой.

[Замеры](../measurements.md#22-декабря-2026-года--429-создание-зарегистрированной-базы) · [Обмен файлами](../../../../../../DBreezeRust/.artifacts/net8-create-registered-20261222/cross/results.tsv) · [Одновременное создание](../../../../../../DBreezeRust/.artifacts/net8-create-registered-20261222/cross/races.tsv).

## Как включить

1. Проверьте происхождение основной папки и всех альтернативных таблиц по независимым настройкам развёртывания и содержимому. Завершите восстановление в исходном размещении. Закройте все экземпляры и сделайте согласованную резервную копию.
2. Включите в служебный проект с исправленной DBreeze.dll три исходника. Это [VerifiedDiskPlacement.cs](../../../../../DBreeze.Net8.Tests/VerifiedDiskPlacement.cs), [RegisteredDiskPlacement.cs](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs) и [DiskPlacementRecord.cs](../../../../../DBreeze.Net8/Engine/DiskPlacementRecord.cs). Типы внутренние. Публичный API библиотеки не изменился.
3. Один раз вызовите Register на закрытой базе с утверждёнными абсолютными путями. Не вызывайте его при каждом запуске. Для действующего архива примените [вариант с Backup](#-4295-регистрация-путей-при-инкрементальном-архивировании). Пример для отдельного экземпляра модуля без инкрементального архивирования.

~~~csharp
using DBreeze.Deployment;

var expected = new VerifiedDiskPlacement(
    @"D:\Data\Orders",
    new Dictionary<string, string>
    {
        ["archive*"] = @"E:\Archive\Orders",
        ["cache*"] = ""
    });
expected.Register();
~~~

4. Для обязательной проверки используйте [OpenRegistered](#-4297-обязательная-регистрация-при-запуске). Обычная конфигурация подходит, если вы допускаете работу без регистрации. Если есть риск перепутать саму основную папку, сохраните также [внешнюю проверку до создания движка](N023-placement.md#-429-сверка-с-правилами-развёртывания). Внешний эталон отличает самостоятельную базу в другом каталоге, даже если у неё действительна собственная регистрация.

[Проверка](../../../../../DBreeze.Net8/Engine/Scheme.cs#L460) выполняется после открытия схемы и до [создания журнала](../../../../../DBreeze.Net8/Engine/DBreezeEngine.cs#L300). Отсутствие служебной записи сохраняет обычную работу с изменяемым словарём. Если запись существует, сверяются нормализованная абсолютная основная папка, порядок, текст масок и адреса. Пустое назначение обозначает MEMORY. Пути разрешаются от рабочего каталога, закреплённого при запуске. На Windows регистр путей приводится к верхнему, регистр масок сохраняется.

При расхождении, неизвестной версии или неполной записи конструктор завершается с DBreezeException и исходной InvalidDataException. Исправьте настройки и повторите открытие. Подмена словаря после успешного старта зарегистрированного экземпляра не меняет размещение даже для ещё не открытых таблиц. Дополнительных проверок в Insert, Select, Commit и Rollback нет.

## № 4.29.7. Обязательная регистрация при запуске

**Когда нужен этот режим.** Приложение уже зарегистрировало локальную базу. При следующем запуске его папка может оказаться пустой или содержать резервную копию, сделанную до регистрации. Обычный Open сверяет настройки с эталоном, но допускает создание базы и работу со старыми схемами. В обоих случаях конфигурация может быть правильной.

Сохраните эталон отдельно от текущих настроек. Сначала [зарегистрируйте проверенную закрытую базу](#как-включить). Включите [VerifiedDiskPlacement.cs](../../../../../DBreeze.Net8.Tests/VerifiedDiskPlacement.cs#L52) в приложение .NET 8.

~~~csharp
using DBreeze.Deployment;

var expected = new VerifiedDiskPlacement(approvedFolder, approvedRules);
using var db = expected.OpenRegistered(configuredFolder, configuredRules);
~~~

Для новой базы используйте [CreateRegistered](#-429-создание-зарегистрированной-базы), для существующей проверьте происхождение данных и выполните регистрацию отдельно. При ошибке OpenRegistered не подменяйте его вызовами Open, Register или CreateRegistered. Сначала проверьте наличие тома, происхождение копии и настройки размещения.

| Состояние | Результат OpenRegistered |
|---|---|
| Основной каталог отсутствует | Отказ, каталог не создаётся. |
| Нет файла схемы или его .rol либо .rhp | Отказ без создания замены. |
| Нет регистрации или не совпадает размещение | Отказ до открытия журнала. |
| Нет журнала или его .rol либо .rhp | Отказ без создания замены. |
| Основной файл схемы или журнала короче корня в 64 байта | Отказ до начальной записи корня. |
| Регистрация совпадает, системные файлы доступны | Штатное восстановление. Впоследствии можно создавать новые пользовательские таблицы. |

[Конструктор](../../../../../DBreeze.Net8/Engine/DBreezeEngine.cs#L129) передаёт FileMode.Open в [схему](../../../../../DBreeze.Net8/Engine/Scheme.cs#L445) и [журнал](../../../../../DBreeze.Net8/Transactions/TransactionsJournal.cs#L97). [Проверка размера](../../../../../DBreeze.Net8/Storage/FSR.cs#L440) выполняется по уже открытому файлу. Отдельной предварительной проверки File.Exists нет. Вызов [проверки регистрации](../../../../../DBreeze.Net8/Engine/DBreezeEngine.cs#L300) происходит после открытия схемы. Открытие и штатное восстановление самой схемы могут изменить её файлы. Гарантия отсутствия любой записи при любой ошибке не даётся.

В проверенном случае в папку вернули прежние три файла схемы без регистрации, сохранив незавершённое решение журнала. При исключительной блокировке журнала приложение получило ошибку отсутствия регистрации. Файлы остались неизменны. После возврата зарегистрированной схемы журнал обработан, записи обеих таблиц доступны.

**Границы.** Для OpenRegistered обновите исходник VerifiedDiskPlacement и DBreeze.Net8 вместе. DLL без внутреннего конструктора для OpenRegistered вызывает MissingMethodException. Сборка № 4.29.7 поддерживает этот вызов, но для проверки пользовательских файлов нужна версия с № 4.29.8. Вызов использует .NET 8 UnsafeAccessor для внутреннего конструктора. Публичный API и формат хранения не изменились. Проверена обычная сборка Windows AMD64. Сборки с удалением неиспользуемого кода и NativeAOT не проверялись. Совпадающая регистрация подтверждает размещение. Она не устанавливает актуальность снимка, происхождение отдельных файлов или их наличие во всех пользовательских таблицах. Старая копия с той же регистрацией может открыться. Для контроля актуальности сверяйте независимую прикладную версию данных.

[Постоянный тест](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L588) · [16 обменов](../../../../../../DBreezeRust/.artifacts/net8-require-registration-20261222/cross/matrix.tsv) · [Скорость и выделения](../measurements.md#22-декабря-2026-года--4297-обязательная-регистрация-при-запуске).

## № 4.29.28. Неполный указатель ресурсов или очереди до обработки журнала

**Пример.** Движок должен завершить уже подтверждённое изменение таблиц a и b. После неполного копирования в папке есть все три файла ресурсов, но в _DBreezeResources.rhp остался один байт 80 в шестнадцатеричной записи. Он одинаков для нулевого указателя и для указателя на одиннадцать байтов отката.

~~~csharp
using var db = placement.OpenRegistered(main, []);
int edition = db.Resources.Select<int>("edition");
~~~

В обеих сборках выполнение останавливается на первой строке. До правки движок успевал завершить участников и очистить журнал. При повторном запуске после возврата файлов ресурсов у него уже не было первоначального решения. В опыте с двумя таблицами значения сохранились. Потеря строк в этом опыте не установлена.

**Причина.** При проверке [комплекта служебной таблицы](#-42926-неполные-файлы-ресурсов-и-очереди-при-openregistered) движок запрашивал длину .rhp, затем отбрасывал её. Ошибку выявлял лишь [открывавшийся позже слой хранения](../../../../../DBreeze.Net8/Storage/FSR.cs#L520). Ресурсы и очередь начинают работу после журнала.

**Исправление.** При строгом открытии DBreeze проверяет неполный указатель отката ресурсов и очереди WABI до завершения участников журнала. В [проверке комплекта](../../../../../DBreeze.Net8/Engine/Scheme.cs#L613) используется уже известная длина. Для очереди [при запуске](../../../../../DBreeze.Net8/Engine/DBreezeEngine.cs#L306) передаётся только путь неполного указателя, без сохранения в конфигурации. Чтение [пустого журнала](../../../../../DBreeze.Net8/Transactions/TransactionsJournal.cs#L170) и [всех его решений](../../../../../DBreeze.Net8/Transactions/TransactionsJournal.cs#L211) учитывает это условие до завершения первой таблицы.

| Длина .rhp | Что делает OpenRegistered или OpenPinned |
|---|---|
| 0 | Обычное открытие без отката |
| 1–7 у ресурсов | Отказ до открытия журнала |
| 1–7 у очереди, участие очереди не подтверждено | Отказ до завершения участников и очистки журнала |
| 1–7 у очереди, участие подтверждено | Завершение очереди по решению журнала и сброс указателя |
| От 8 | Обычная проверка содержимого при восстановлении |

**Действия приложения.** Если исходная причина исключения InvalidDataException указывает на неполный .rhp, верните согласованный комплект файлов из проверенной копии. Не дополняйте указатель нулями. Повторите открытие с теми же правилами.

**Границы.** Проверка действует для OpenRegistered и всех четырёх вариантов OpenPinned. Она не устанавливает происхождение старой базы. Во время запуска сама схема и журнал могут требовать собственного восстановления. Результат проверки короткого указателя не обещает неизменность всех файлов при любом отказе запуска. Обычный конструктор, Insert, Select, Commit и Rollback не менялись.

[Регрессия с отказом](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L2056) · [Решение для WABI](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L2084) · [Замеры и 460 исходов](../measurements.md#23-декабря-2026-года--42928-неполный-указатель-ресурсов-или-очереди-до-обработки-журнала).

## № 4.29.27. Общий файл после регистрации базы на Windows

**Случай.** Модули A и B хранят orders в разных папках, у каждого своя схема. В обеих таблицах записано 71. Модуль A сохранил эталон OpenPinned версии 4 и закрыл базу. При подготовке копии основной файл B сделали жёсткой ссылкой на файл A. Путь A и его идентификатор Windows остались прежними.

~~~csharp
using var db = placement.OpenPinned(main, [], reference);
using var tx = db.GetTransaction();
tx.Insert("orders", 1, 92);
tx.Commit();
~~~

До исправления оба модуля видели 92. Повторное открытие второго модуля обычным конструктором подтвердило изменение. После исправления OpenPinned отклонил запуск A, а файл и значение 71 в B остались прежними.

**Причина.** [Проверка при регистрации](#-42925-общий-файл-при-регистрации-старой-базы-на-windows) происходила до появления второго имени. Идентификатор Windows указывает на физический файл и остаётся прежним при добавлении жёсткой ссылки. Блокировка одного открытого файла не исключает последовательной работы двух модулей с ним.

**Решение.** На Windows OpenRegistered и OpenPinned при открытии существующего комплекта требуют, чтобы у основного файла, .rol и .rhp было по одной жёсткой ссылке. На уже открытом дескрипторе [FILE_STANDARD_INFO](../../../../../DBreeze.Net8/Storage/FSR.RestorePaths.cs#L150) возвращает размер и число ссылок. Проверка [основного файла](../../../../../DBreeze.Net8/Storage/FSR.cs#L435) и [обоих файлов отката](../../../../../DBreeze.Net8/Storage/FSR.cs#L465) завершается до применения отката или очистки. У неактивного .rol также должно быть одно имя, поскольку следующая запись может его использовать.

| Момент | Что проверяется |
|---|---|
| OpenRegistered | Каждый существующий комплект при фактическом открытии. Для пользовательской таблицы это может быть первый запрос |
| Сохранение эталона и запуск OpenPinned | Все файлы, идентификаторы которых входят в эту версию эталона. При фактическом открытии проверяются все три файла, включая отсутствующие в старом эталоне |
| Журнал с решением о фиксации | [Предварительная проверка](../../../../../DBreeze.Net8/Storage/FSR.cs#L263) комплектов обязательных дисковых участников до завершения первого из них |
| Открытая таблица | Дополнительных обращений к файловой системе на каждом Insert, Select или Commit нет |

**Эксплуатация.** При дополнительной жёсткой ссылке причина отказа — InvalidDataException. Ошибка чтения сведений о файле даёт IOException. Проверьте происхождение файлов в обоих каталогах. Подготовьте независимую согласованную копию закрытой базы и проверьте её перед повторным запуском. Движок не удаляет лишние имена. Не используйте обычный конструктор как автоматический повтор после такого отказа.

**Границы.** Проверка действует на момент чтения сведений о файле. Она не устанавливает историю старой базы без регистрации, не отслеживает последующие действия других программ и не различает два пути к одному каталогу. Обычный Open и чтение исходного комплекта при автономном CaptureClosedFileSet сохраняют прежнее поведение. Формат файлов, эталоны версий 1–4, обычный конструктор и публичный API сохранены. Единственное имя файла само по себе не подтверждает, какому модулю он принадлежит.

[Регрессии](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1661) · [Пример двух модулей](../../../../../../DBreezeRust/.artifacts/net8-open-shared-20261223/Shared.cs) · [Замеры](../measurements.md#23-декабря-2026-года--42927-общий-файл-после-регистрации-базы-на-windows)

## № 4.29.26. Неполные файлы ресурсов и очереди при OpenRegistered

**Пример.** База зарегистрирована. После обслуживания в папку вернули _DBreezeResources.rol и _DBreezeResources.rhp, но пропустили _DBreezeResources.

~~~csharp
using (var db = placement.OpenRegistered(main, []))
    db.Resources.Insert("edition", 71);

// После неполного копирования остались только .rol и .rhp ресурсов.
using var reopened = placement.OpenRegistered(main, []);
int edition = reopened.Resources.Select<int>("edition");
~~~

В сборке до этой правки вместо 71 приложение получало 0. Движок создавал пустой файл ресурсов. Если отсутствовала одна часть отката, он создавал и её. Аналогично могла исчезнуть работа, ожидающая обработки в _DBreezeTextIndexer. При таком запуске дальнейшая запись затрудняет восстановление исходного комплекта.

**Причина.** При [регистрации закрытой базы](#-42922-ресурсы-и-очередь-при-регистрации-закрытой-базы) комплект уже проверялся. При запуске файла могло не оказаться на прежнем месте. OpenRegistered и OpenPinned с эталонами 1–3 передавали OpenOrCreate отдельно каждому из трёх файлов. До появления этой проверки только эталон версии 4 требовал наличия обеих служебных таблиц целиком.

**Решение.** OpenRegistered проверяет файлы ресурсов и очереди WABI до обработки журнала. Если есть хотя бы один файл таблицы, требуются все три и полный корень. После сверки регистрации и до [создания журнала](../../../../../DBreeze.Net8/Engine/DBreezeEngine.cs#L307) движок [определяет режим](../../../../../DBreeze.Net8/Engine/Scheme.cs#L591) отдельно для каждой таблицы.

| Файлы одной служебной таблицы | Результат |
|---|---|
| Все три существуют, основной содержит минимум 64 байта | Учесть [длину .rhp](#-42928-неполный-указатель-ресурсов-или-очереди-до-обработки-журнала) и выполнить восстановление |
| Нет одного или двух файлов | Отказать с FileNotFoundException во внутренней причине |
| Основной файл есть, но корень короче 64 байт | Отказать с InvalidDataException во внутренней причине |
| Все три отсутствуют | Создать новые файлы через CreateNew, если эталон версии 4 не требует существующие |

Обе проверки заканчиваются до открытия очереди или ресурсов. Существующие файлы открываются только через Open. При первом создании [запись в архив](../../../../../DBreeze.Net8/Storage/FSR.cs#L430) сохраняет прежнюю последовательность без дополнительной команды сброса. Для участника зафиксированной транзакции остаются в силе требования журнала. Схема к моменту проверки уже открыта. Общая гарантия неизменности всех файлов при любом отказе запуска из этой проверки не следует.

**Действия приложения.** Если комплект неполон, остановите запуск, проверьте исходную папку и восстановите согласованную копию. Не создавайте пустые файлы взамен пропущенных. Обычный конструктор DBreezeEngine, Open, MEMORY и RemoteInstance сохраняют прежнее поведение. Для новой базы сохранено создание отсутствующих комплектов. Исчезновение всей тройки можно отличить от первого запуска по эталону OpenPinned версии 4. Формат файлов и публичный API сохранены. Комплектность включает наличие .rhp. [Чтение указателя](N002-recovery.md#-4161-неполный-указатель-отката-при-openregistered) проверяется при открытии самого хранилища.

[Тест с решением журнала](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L2021) · [Сценарии открытия](../../../../../../DBreezeRust/.artifacts/net8-registered-auxiliary-20261223/Cases.cs) · [Замеры](../measurements.md#23-декабря-2026-года--42926-неполные-файлы-ресурсов-и-очереди-при-openregistered)

## № 4.29.25. Общий файл при регистрации старой базы на Windows

**Пример.** Два модуля имеют разные папки. В обеих есть файл 10000001 таблицы orders. Файлы получены при подготовке копии с жёсткими ссылками. У файла таблицы два имени, а содержимое общее.

~~~csharp
var target = new VerifiedDiskPlacement(folderB, rulesB);
target.Register();  // Старая база закрыта. Прежде этот вызов проходил.
using var db = target.OpenRegistered(folderB, rulesB);
using var tx = db.GetTransaction();
tx.Insert("orders", 1, 92);
tx.Commit();
~~~

Если зарегистрировать B прежним помощником и записать 92, модуль A после открытия увидит 92 вместо 71. Когда общим оказывается _DBreezeSchema, уже сама запись регистрации изменяет схему другого модуля. При общей .rol схемы меняются байты журнала отката.

**Причина.** При первой регистрации или замене регистрации известен только проверяемый комплект. [Проверка](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L122) размера основного файла, наличия .rol и состояния .rhp не устанавливала, есть ли у файла второе имя. Сверка оригинала и копии в № 4.29.24 проводилась отдельно.

**Исправление.** На Windows Register и ReplaceRegistration требуют единственной жёсткой ссылки для каждого проверяемого файла. При Unregister это правило действует для схемы и журнала. На [открытом файле](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L490) один запрос FILE_STANDARD_INFO возвращает длину и число жёстких ссылок. Схема и журнал проверяются до открытия соответствующих деревьев. При первой регистрации и смене размещения проверка распространяется на имеющиеся ресурсы и очередь WABI, а также на каждую дисковую таблицу в предложенном размещении. Каждый комплект включает основной файл и обе части отката. Таблицы MEMORY пропускаются. Для снятия регистрации доступ к папкам пользовательских таблиц не требуется. Остаются прежние проверки RegisterCopyOf и RegisterMovedFileSet при чтении файлов. При CaptureClosedFileSet сохраняется возможность прочитать исходный комплект с несколькими именами.

**При отказе.** Дополнительная жёсткая ссылка приводит к InvalidDataException. Ошибка запроса сведений приводит к IOException. Проверьте происхождение данных и подготовьте независимую физическую копию закрытой базы. Если доступен оригинал, используйте [RegisterCopyOf](#-42919-сверка-копии-с-закрытым-оригиналом). Автоматического удаления имён или переноса данных нет.

**Границы.** Проверка действует во время обслуживания закрытой базы на Windows. Перед обслуживанием завершите восстановление по исходным путям, сохраните проверенную копию и остановите все обращения к файлам. Единственное имя файла не доказывает его принадлежность модулю. Два пути могут вести к одному каталогу. Происхождение файла и настройки по-прежнему проверяйте независимо. Обычное открытие и появление новых ссылок позднее эта проверка не охватывает. Для последующего строгого открытия см. [№ 4.29.27](#-42927-общий-файл-после-регистрации-базы-на-windows). Для применения пересоберите приложение с обновлённым RegisteredDiskPlacement.cs. Сама DLL, её API и файловый формат не изменились.

[Регрессии](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1710) · [Стенд](../../../../../../DBreezeRust/.artifacts/net8-registration-ownership-20261223/Register.cs) · [Проверки и измерения](../measurements.md#23-декабря-2026-года--42925-общий-файл-при-регистрации-старой-базы-на-windows)

## № 4.29.24. Файл копии с дополнительным именем на Windows

**Случай.** Модуль A остановлен. Из него подготовили две одинаковые копии B и C. В B таблица orders хранится под тем же номером, что в C. У файла B второе имя в C. Исходная A с ними не связана. При регистрации B сравнение с A проходило, проверка идентификаторов A и B тоже. Однако запись 92 в B заменила 71 в C. Если общим был файл _DBreezeSchema, уже сама регистрация B меняла схему C.

~~~csharp
// original и copy содержат проверенные настройки A и B.
// Оба экземпляра закрыты. Для B подготовлены независимые файлы.
copy.RegisterCopyOf(original);
using var db = copy.OpenRegistered(copyFolder, copyRules);
using var tx = db.GetTransaction();
tx.Insert("orders", 1, 92);
tx.Commit();
~~~

**Причина.** [Сравнение идентификаторов](#-42919-независимые-файлы-копии) находит пересечение между участниками проверки. Если другое имя файла находится за пределами проверяемого набора, внутри набора идентификатор встречается один раз. Сравнение содержимого с исходником или его снимком даёт точное совпадение байтов.

**Решение.** На Windows RegisterCopyOf и RegisterMovedFileSet отклоняют файл назначения с несколькими жёсткими ссылками до записи регистрации. [Проверка](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L485) запрашивает NumberOfLinks через FILE_STANDARD_INFO на том же открытом дескрипторе, с которым выполняется проверка FILE_ID_INFO. Для назначения требуется ровно одна жёсткая ссылка. Проверяются основной файл и обе части отката для схемы, журнала, присутствующих служебных таблиц и дисковых пользовательских таблиц. При частичном переносе неизменённые файлы в составе назначения также участвуют. Обход посторонних папок не нужен.

**Если получен отказ.** При нескольких именах возникает InvalidDataException. Ошибка получения сведений о файле даёт IOException. Проверьте происхождение файлов B и каждой остающейся копии. Подготовьте независимую физическую копию закрытого набора в отдельном месте и повторите проверку. Не удаляйте чужие имена автоматически. Для продолжения инкрементального архива используйте соответствующую перегрузку с backup.

**Границы.** У [исходного файла](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L440), который только читается и не входит в назначение, могут быть другие имена. [CaptureClosedFileSet](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L363) сохраняет прежний формат и не требует единственной ссылки у файла исходника. Сверка рассчитана на закрытые базы без одновременных изменений. Она не устанавливает происхождение исторического файла, не обнаруживает все виды перенаправления каталогов и не контролирует появление новых ссылок позднее. Для Register, ReplaceRegistration и Unregister см. [№ 4.29.25](#-42925-общий-файл-при-регистрации-старой-базы-на-windows). Обычный запуск движка число ссылок не проверяет. Для остальных платформ физическую независимость проверяйте отдельно. Для этого пересоберите приложение с обновлённым RegisteredDiskPlacement.cs. Формат базы, снимка и публичный API DLL сохранены.

[Тест](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1830) · [Пример с тремя папками](../../../../../../DBreezeRust/.artifacts/net8-copy-external-20261223/Third.cs) · [Проверки и измерения](../measurements.md#23-декабря-2026-года--42924-файл-копии-с-дополнительным-именем-на-windows)

## № 4.29.23. Проверка переноса без доступа к исходной папке

**Случай.** После переноса приложение читало из заказа 92 вместо 71. Файл имел тот же номер, ту же длину 93 байта и читаемый корень. Если пропустить всю тройку _DBreezeResources, первое открытие создаёт пустую таблицу и вместо edition = 71 возвращает 0. Прежняя операция ReplaceRegistration принимала оба варианта. В схеме хранится номер файла. Проверка расположения и размеров не подтверждает его содержимое. Отсутствие всех файлов ресурсов допустимо до первого запуска.

**Порядок действий.** Проверьте исходные пути и резервную копию. Завершите восстановление и штатно закройте базу. Остановите все процессы, использующие эти файлы, до завершения сверки. Включите обновлённый RegisteredDiskPlacement.cs вместе с VerifiedDiskPlacement.cs и DiskPlacementRecord.cs в приложение с соответствующей сборкой DBreeze.Net8.

~~~csharp
// На исходной машине. original содержит независимо проверенные пути и правила.
byte[] snapshot = original.CaptureClosedFileSet();
File.WriteAllBytes(manifestPath, snapshot); // Отдельно от каталога базы.

// Перенесите закрытые файлы, включая .rol и .rhp, без промежуточного запуска.
// На новой машине восстановите original из сохранённых настроек.
moved.RegisterMovedFileSet(original, File.ReadAllBytes(manifestPath));
// При продолжении архива передайте также backup третьим аргументом.
using var db = moved.OpenRegistered(newFolder, newRules);
~~~

**Что сверяется.** [Снимок](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L308) содержит байт версии и SHA-256. В расчёт входят исходное размещение с порядком правил, схема, журнал, имеющиеся ресурсы и очередь WABI, дисковые таблицы в порядке записей @ut. Для каждого основного файла, .rol и .rhp учитываются имя без папки, длина и [все байты](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L359). На Windows проверяется также отсутствие повторяющихся файлов внутри набора. Основная папка и альтернативные папки могут измениться. Данные MEMORY не переносятся. Смена режима хранения таблицы отклоняется. Существующая регистрация должна соответствовать исходным правилам. Можно перенести и проверенную старую базу до её первой регистрации.

**При расхождении.** [Проверка](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L225) завершается до изменения схемы. Расхождение с сохранённой суммой даёт InvalidDataException. Ошибки открытия файлов и незавершённое восстановление могут остановить проверку раньше. Восстановите точный набор из исходной копии и повторите проверку. Не создавайте новый снимок на непроверенном назначении. После успешной записи регистрация меняет схему, для следующего переноса снимок получают заново.

**Границы.** Храните снимок независимо и связывайте его с нужной базой и моментом остановки. Он не подтверждает, что исходная база была выбрана правильно, не содержит данных для восстановления и не проверяет посторонние файлы. Сверка рассчитана на физический перенос с выводом старой базы из работы. Для двух самостоятельных баз используйте [RegisterCopyOf](#-42919-сверка-копии-с-закрытым-оригиналом) с доступным оригиналом. Для логической выгрузки или восстановления из архива байты могут закономерно отличаться. Новый режим не меняет обычный запуск и прежние способы регистрации. Для проверки нужны исходные правила и заранее сохранённые 33 байта. По одной старой базе без этих сведений нельзя установить принадлежность файлов.

[Перенос и отказ без изменения файлов](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1942) · [Проверка архива](../../../../../DBreeze.Net8.Tests/BackupActionTests.cs#L195) · [Непустая очередь](../../../../../../DBreezeRust/.artifacts/net8-closed-move-20261223/pending.tsv) · [Расхождения](../../../../../../DBreezeRust/.artifacts/net8-closed-move-20261223/final-exchanges/cases.tsv) · [Время и выделения](../measurements.md#23-декабря-2026-года--42923-проверка-переноса-без-доступа-к-исходной-папке)

## № 4.29.22. Ресурсы и очередь при регистрации закрытой базы

**Случай.** На исходной базе сохранили ресурс edition со значением 71 и заказ 1 со значением 92. Базу закрыли и перенесли. В новой папке были _DBreezeResources.rol и _DBreezeResources.rhp, основной файл _DBreezeResources пропустили. Раньше смена регистрации проходила успешно. После OpenRegistered заказ читался, а запрос ресурса возвращал 0. Исходная копия в опыте оставалась целой.

~~~csharp
// original и moved описывают старую и новую папки. Все клиенты остановлены.
moved.ReplaceRegistration(original); // При отсутствии основного файла теперь FileNotFoundException.
// Только после успешной проверки открываем новую папку.
using var db = moved.OpenRegistered(newFolder, []);
int edition = db.Resources.Select<int>("edition");
~~~

**Причина.** Схему и журнал помощник проверял отдельно. Обход ключей @ut охватывал пользовательские таблицы. Ресурсы и очередь WABI не входят в этот список. Для них обычный запуск допускает создание файлов, поскольку новая база после CreateRegistered содержит только схему и журнал. Прежняя сверка двух разных папок через RegisterCopyOf уже обнаруживала пропуск. При общей основной папке она не проверяла состояние указателя отката этих двух таблиц.

**Решение.** [Проверка служебных таблиц](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L80) выполняется до активации архива и открытия деревьев. Register, ReplaceRegistration и RegisterCopyOf до изменения схемы проверяют комплект файлов ресурсов и очереди индексации. Если найден хотя бы один файл таблицы, требуются основной файл с корнем, .rol и .rhp без активного отката. Правило применяется независимо к _DBreezeResources и _DBreezeTextIndexer. Для каждой таблицы [проверяется состояние отката](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L122). При размере .rhp в ноль байт или нулевом указателе прежние байты в .rol допустимы. Неполный указатель даёт EndOfStreamException, активный указатель даёт InvalidOperationException. Завершите восстановление в исходном размещении и повторите перенос из проверенной копии. Unregister, первый запуск и обработка обычных транзакций сохранены.

**Предел проверки.** Полное отсутствие комплекта допустимо до первого запуска. При переносе без оригинала пропуск сразу трёх файлов по одной схеме обнаружить нельзя. Если исходная база доступна, для точной физической копии используйте [RegisterCopyOf](#-42919-сверка-копии-с-закрытым-оригиналом). Если известна только целевая папка, нужна независимая опись файлов. Пустая служебная таблица, созданная при прежнем открытии неполной копии, может выглядеть исправной. Проверка не восстанавливает утраченные данные.

**Проверки.** [Непустая очередь](../../../../../../DBreezeRust/.artifacts/net8-registration-system-20261223/pending.tsv) · [Пропуски, откат, перенос и первый запуск](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L2093) · [Инкрементальный архив](../../../../../DBreeze.Net8.Tests/BackupActionTests.cs#L151) · [Прежние результаты](../../../../../../DBreezeRust/.artifacts/net8-registration-system-20261223/old-pinned.tsv) · [Новые результаты](../../../../../../DBreezeRust/.artifacts/net8-registration-system-20261223/new-pinned.tsv) · [Сравнение сборок](../measurements.md#23-декабря-2026-года--42922-ресурсы-и-очередь-при-регистрации-закрытой-базы)

## № 4.29.21. Режим таблицы при смене регистрации

**Случай.** На диске в orders по ключу 1 записано 71. В правилах есть точное имя orders с путём main и маска ord* с пустой строкой. Действует первая подходящая запись. После перестановки правил прежний помощник принимал смену регистрации. При запуске через OpenRegistered приложение видело пустую таблицу в памяти. Файлы с заказом оставались на диске.

~~~csharp
// main — абсолютный путь к закрытой базе с зарегистрированной дисковой orders.
var oldRules = new Dictionary<string, string> { ["orders"] = main, ["ord*"] = "" };
var newRules = new Dictionary<string, string> { ["ord*"] = "", ["orders"] = main };
var previous = new VerifiedDiskPlacement(main, oldRules);
var next = new VerifiedDiskPlacement(main, newRules);
next.ReplaceRegistration(previous); // InvalidDataException, указано имя orders
~~~

В обратном направлении таблица была временной. Правило переключили на каталог, где другая база уже записала значение 92 под тем же номером таблицы. Файл, .rol и .rhp были полными. После смены регистрации приложение читало 92.

**Причина и решение.** Прежняя конфигурация передавалась для проверки записи в схеме. При обходе таблиц она была доступна лишь при RegisterCopyOf. Теперь [после совпадения записи](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L224) обе перегрузки ReplaceRegistration передают прежние правила тому же [коду сравнения](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L176). Для каждого имени берётся первое подходящее правило в каждом списке. При отсутствии совпадения используется основная папка. ReplaceRegistration сверяет режим каждой существующей таблицы по исходным и новым правилам. При переходе между DISK и MEMORY возникает InvalidDataException с именем таблицы до изменения регистрации. Старую папку открывать не требуется. Имена, которых ещё нет в схеме, этим условием не ограничены.

**Действия при отказе.** Проверьте порядок масок и пустые значения. Исправьте назначение и повторите перенос на закрытой базе. Смена папки сохраняет режим. Для намеренной смены носителя скопируйте данные в отдельную таблицу на уровне приложения, пока исходные строки доступны. У временной таблицы после закрытия движка прежних строк уже нет. При работе с инкрементальным архивом сохраните исходные настройки Backup. Пересоберите приложение, подключающее RegisteredDiskPlacement.cs.

**Границы.** При первой регистрации отсутствует прежний список правил для сравнения. Проверяйте его по независимым сведениям. Для двух дисковых каталогов этот тест не устанавливает принадлежность файла. При наличии доступного оригинала см. [сверку копии](#-42919-сверка-копии-с-закрытым-оригиналом). Обычный запуск старой базы без регистрации остаётся предметом № 4.29.

**Проверки.** [Регрессия с перестановкой масок](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L2164) проверяет обе стороны перехода и сохранность содержимого файлов. [Проверка с Backup](../../../../../DBreeze.Net8.Tests/BackupActionTests.cs#L173) сверяет размер архива и затем выполняет обычный перенос с восстановлением. [Прежние результаты](../../../../../../DBreezeRust/.artifacts/net8-registration-mode-20261223/old-pinned.tsv) · [Новые результаты](../../../../../../DBreezeRust/.artifacts/net8-registration-mode-20261223/new-pinned.tsv) · [Сравнение сборок](../measurements.md#23-декабря-2026-года--42921-режим-таблицы-при-смене-регистрации)

## № 4.29.20. Ресурсы и очередь при запуске OpenPinned

**Случай.** Заказ 1 и ресурс edition содержат 71. В закрытой базе файл _DBreezeResources заменили файлом из отдельной базы со значением 92. На следующем запуске с [эталоном версии 3](#-42917-журнал-другой-копии-при-восстановлении) заказ возвращал 71, а ресурс 92. Имена и идентификаторы схемы, журнала и пользовательских таблиц совпадали с эталоном. Файлы ресурсов и очереди не входили в проверяемый набор.

**Выбор режима.** Внешний эталон версии 4 для OpenPinned на Windows дополнительно проверяет ресурсы и очередь отложенной индексации вместе с их .rol и .rhp. Для этого нужны обновлённая DBreeze.Net8, подключаемый [VerifiedDiskPlacement.cs](../../../../../DBreeze.Net8.Tests/VerifiedDiskPlacement.cs#L110), поддержка FILE_ID_INFO и стабильный набор таблиц. Создавайте эталон только при обслуживании проверенной базы. Храните его отдельно. Не обновляйте автоматически после отказа.

~~~csharp
// Один раз при обслуживании уже зарегистрированной проверенной базы.
using (var maintenance = placement.OpenRegistered(main, rules))
{
    byte[] approved = VerifiedDiskPlacement.CaptureWindowsFileSetWithSystemTables(maintenance);
    using var output = File.Open(referencePath, FileMode.CreateNew, FileAccess.Write);
    output.Write(approved);
    output.Flush(true);
}
~~~

При штатном запуске используйте сохранённый эталон.

~~~csharp
using var db = placement.OpenPinned(main, rules, File.ReadAllBytes(referencePath));
~~~

**Порядок открытия.** До восстановления схемы проверяются идентификаторы указанных в эталоне служебных файлов. При открытии повторно сверяются [дескрипторы](../../../../../DBreeze.Net8/Storage/FSR.cs#L424) перед обработкой отката. Этот режим применяется и к [очереди как участнику решения журнала](../../../../../DBreeze.Net8/Engine/Scheme.cs#L799), и при [запуске обработчика](../../../../../DBreeze.Net8/TextSearch/TextDeferredIndexer.cs#L69), и при [открытии ресурсов](../../../../../DBreeze.Net8/Engine/DBreezeResources.cs#L62). Исчезнувшие файлы не создаются. При повторном использовании большого .rol идентификатор сохраняется. Обработчик по-прежнему очищает большую пустую очередь при запуске. Теперь при эталоне 4 движок фиксирует пустой корень до усечения хвоста и сохраняет три файла.

**Совместимость.** Версия 4 занимает 321 байт вне базы. После байта версии идут четыре группы по 72 байта в порядке схема, журнал, очередь, ресурсы. В каждой группе по 24 байта на основной файл, .rol и .rhp. Последние 32 байта соответствуют пользовательским таблицам. Версии 1–3 читаются с прежним охватом. Предыдущая сборка отвергает версию 4. При смене версии планируйте проверку идентичности файлов заново. Старые DLL могут пересоздавать системные файлы. Содержимое конкретного файла, записанное на прежнее место, такой эталон не проверяет. Он также не восстанавливает неизвестные прежние пути незарегистрированной базы.

**Проверки.** На трёх прежних DLL обычный запуск принимал замену каждого из шести файлов. Эталон 3 также принимал эти замены. В режиме 4 проверены исчезновение каждого файла и замена до проверки и после предварительной сверки. В шести опытах с остановкой сразу после journal.committed движок отказался от чужого файла до изменения содержимого базы. При возврате оригинала два последующих открытия подтвердили заказ 83 и документ 2 по слову strawberry. Отдельно проверены четыре точки остановки при очистке пустой очереди. [Восстановление](../../../../../../DBreezeRust/.artifacts/net8-system-files-20261223/pending/results.tsv) · [Очистка](../../../../../../DBreezeRust/.artifacts/net8-system-files-20261223/queue.tsv) · [Замеры](../measurements.md#23-декабря-2026-года--42920-ресурсы-и-очередь-при-запуске-openpinned)

## № 4.29.19. Независимые файлы копии

**Наблюдение.** В исходной orders значение ключа 1 равно 71. После копирования основной папки прежняя конфигурация альтернативной папки может указывать на оригинал. Тот же эффект даёт жёсткая ссылка из нового каталога на числовой файл оригинала. Содержимое совпадает при любой побайтовой проверке, потому что файл один. Прежняя версия RegisterCopyOf принимала оба варианта. После записи 92 через копию оригинал возвращал 92.

**Правило.** RegisterCopyOf отклоняет общую папку таблицы для двух разных баз. На Windows он также проверяет, не ссылаются ли разные имена на один файл. В пределах одной основной папки разрешено переместить часть таблиц и оставить остальные на месте. Путь оставленной таблицы учитывается один раз. Подменить файл перемещаемой таблицы ссылкой на него нельзя.

**Реализация.** На Windows проверяется пара из номера тома и 128-битного идентификатора файла. Одно множество на время вызова охватывает исходные и целевые файлы, включая .rol и .rhp, схему, журнал, имеющиеся ресурсы и очередь текстового индекса. Это позволяет заметить и совпадение между разными таблицами внутри копии. К примеру, у двух разных файлов .rhp может быть одинаковое содержимое. Для сверяемых файлов используется уже открытый дескриптор, для оставленных на месте открывается отдельный дескриптор без чтения содержимого.

**Границы.** Повтор идентификатора или общий путь таблицы у разных баз вызывает InvalidDataException до записи регистрации. Если Windows не возвращает пригодный FILE_ID_INFO, вызов завершится с IOException. На других системах проверка физических идентификаторов отсутствует. Файлы, которые не входят в проверяемый набор, остаются в ответственности владельца. Оба расположения должны оставаться закрытыми и неизменными во время сверки. Для старой базы без регистрации по-прежнему нужны исходные правила из независимого источника. Проверка не защищает от изменений файлов после её окончания. После отказа не переходите автоматически к менее строгой регистрации.

**Проверка.** Со старым исходником помощника на трёх DLL воспроизведены 75 ошибочных разрешений. С новым исходником каждая из четырёх DLL отклонила все 25 пересечений без изменения содержимого файлов. Во всех четырёх опытах с независимой копией запись 92 оставила в оригинале 71. Пройдены и прежние проверки различий по байтам. [Разбор сверки](#-42919-сверка-копии-с-закрытым-оригиналом) · [Замеры](../measurements.md#23-декабря-2026-года--42919-независимые-файлы-копии) · [До](../../../../../../DBreezeRust/.artifacts/net8-copy-fileids-20261223/links-before-archive.tsv) · [После](../../../../../../DBreezeRust/.artifacts/net8-copy-fileids-20261223/links-after-pinned.tsv)

## № 4.29.19. Сверка копии с закрытым оригиналом

**Случай.** В исходной orders записано 1 → 71. В каталоге другой базы нашёлся комплект с тем же номером и той же длиной основного файла, в котором записано 1 → 51. Проверка комплектности из № 4.29.18 допускает оба варианта. Если закрытый оригинал доступен, можно проверить именно физическую копию до записи новой регистрации.

~~~csharp
// После штатного закрытия всех экземпляров и копирования в выделенное место.
var source = new VerifiedDiskPlacement(oldMain, oldRules);
var target = new VerifiedDiskPlacement(newMain, newRules);
target.RegisterCopyOf(source);
using var db = target.OpenRegistered(newMain, newRules);
~~~

**Условия.** Используйте согласованную резервную копию. Подключите обновлённый RegisteredDiskPlacement.cs из [инструкции](#как-включить) и пересоберите приложение. [Метод](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L291) поддерживает первую регистрацию старой базы и перенос зарегистрированной базы. Во втором случае прежняя запись должна совпадать с правилами источника. При продолжении физического архива вызовите target.RegisterCopyOf(source, backup) с действующими настройками вместо вызова без Backup. Перед использованием проверьте, что назначение выделено данному экземпляру. Не используйте каталог другого работающего модуля.

**Порядок.** Если [основная папка меняется](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L73), до открытия деревьев сравниваются схема и журнал, а также имеющиеся таблицы ресурсов и очереди текстового индекса. Для каждого имени @ut [правила исходной и целевой папок](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L165) применяются в порядке перечисления. DISK и MEMORY должны совпасть с обеих сторон. Таблица MEMORY не переносится. Для нового пути дисковой таблицы сравниваются основной файл, .rol и .rhp, включая свободный хвост. Для неизменившегося пути отдельной копии нет. Проводится обычная проверка комплекта. [Сравнение](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L411) работает последовательно с блоками до 64 КиБ на сторону. Буфер арендуется на одну операцию и возвращается с очисткой. Запись в схему происходит после проверки всех таблиц.

**Границы.** Источник и назначение должны быть правильно выбраны и закрыты. Одинаковое содержимое не устанавливает владельца файлов. Сверка не копирует и не переносит файлы. Подмена уже проверенного файла во время обслуживания исключается организационно. Для независимой копии нужны раздельные файлы. См. [проверку общих файлов](#-42919-независимые-файлы-копии). У исходной базы без регистрации старые правила должны быть известны из развёртывания. Одинаковые логические данные после восстановления архива могут иметь другое физическое представление. При отключённом исходном томе или логическом восстановлении проверяйте происхождение отдельно и пользуйтесь [обычной регистрацией](#-42918-регистрация-неполного-переноса). Не переходите на неё автоматически после ошибки сравнения.

**Проверки.** До изменения во всех 12 опытах с другими данными читалось 51. С RegisterCopyOf на четырёх DLL отклонены все 16 расхождений, приняты 16 точных копий. Отдельно проверены 38 изменений в комплектах пользовательских и служебных файлов. При отказах в этих опытах побайтно сохранились все файлы. При успешном переносе в отдельную папку изменение строки в копии сохранило 71 в оригинале. Зарегистрированная база требует актуальной DLL для контроля при последующих запусках. Старые DLL использованы для проверки совместимости данных.

[Тест](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1574) · [Архив](../../../../../DBreeze.Net8.Tests/BackupActionTests.cs#L181) · [До](../../../../../../DBreezeRust/.artifacts/net8-copy-compare-20261223/baseline-archive.tsv) · [После](../../../../../../DBreezeRust/.artifacts/net8-copy-compare-20261223/post-pinned.tsv) · [Обмен](../../../../../../DBreezeRust/.artifacts/net8-copy-compare-20261223/exchanges/matrix.tsv) · [Замеры](../measurements.md#23-декабря-2026-года--42919-сверка-копии-с-закрытым-оригиналом)

## № 4.29.18. Регистрация неполного переноса

**Случай.** Приложение переносит таблицу orders со строкой 1 → 71. Новое правило готово, но файлы таблицы ещё не скопированы. Прежний помощник принимал и первую регистрацию, и смену регистрации. При чтении через OpenRegistered выяснялось, что файла нет. При обычном Open появлялась пустая таблица. Исходная строка оставалась в прежней папке.

~~~csharp
// После штатного закрытия всех экземпляров и проверки согласованной копии.
var next = new VerifiedDiskPlacement(mainFolder, rulesAfterMove);
next.ReplaceRegistration(previous);
using var db = next.OpenRegistered(mainFolder, rulesAfterMove);
~~~

**Что изменилось.** Register и ReplaceRegistration сверяют комплект каждой дисковой таблицы по новым правилам до записи в схему. Проверка выполняется и с аргументом Backup. После проверки системных файлов, отсутствия решений журнала и совпадения прежней записи [помощник](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L208) перечисляет строки @ut. Для имени берётся первое подходящее правило. Без совпадения используется основная папка. При смене регистрации [сначала сопоставляются режимы](#-42921-режим-таблицы-при-смене-регистрации). Для MEMORY файлы не требуются. Для дискового назначения номер читается из записи схемы протокола 1. Прежняя папка при переносе может быть отключена.

| Состояние в целевой папке | Результат |
|---|---|
| Нет каталога, основного файла, .rol или .rhp | Ошибка ввода-вывода. Папка и файлы не создаются |
| Основной файл короче 64 байт | InvalidDataException |
| В .rhp от 1 до 7 байт | EndOfStreamException |
| Ненулевой указатель отката | InvalidOperationException. Завершите восстановление в исходном размещении |
| Пустой .rhp или нулевой указатель | Продолжение проверки |

[Проверка комплекта](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L122) читает длины файлов данных и .rol, открывает .rhp только для чтения. Деревья пользовательских таблиц не открываются. При отказе прежняя регистрация остаётся в силе. Сначала восстановите или завершите копирование согласованного комплекта и повторите обслуживание. После RestoreTableFromTheOtherFile в схеме может остаться имя донора без файлов. В [отдельной проверке](../../../../../../DBreezeRust/.artifacts/net8-registration-files-20261223/Donor.cs) помощник отказал без изменения файлов, а в таблице назначения сохранилось значение 71. Разберите это имя в исходном размещении до регистрации. Не создавайте пустые файлы взамен отсутствующих.

**Границы.** Полный комплект от другой базы требует независимой проверки происхождения. Старые DLL могут игнорировать саму регистрацию. Проверка не сопоставляет строки, не удерживает файлы на время переноса и не заменяет резервную копию. Остановите все экземпляры до начала работ. Unregister по-прежнему проверяет служебные таблицы и прежнюю запись без обращения к пользовательским таблицам. CreateRegistered создаёт пустую базу. В движке нет новых проверок при запуске, чтении или записи. Для обновления пересоберите приложение с исправленным RegisteredDiskPlacement.cs.

**Результат.** В двух способах регистрации проверено по шесть состояний. Все десять неполных вариантов ранее принимались. Теперь при каждом отказе сохранены байты файлов, по прежней конфигурации прочитано 71. Обе полные копии приняты. [Регрессия](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1517) дополнительно включает короткий и активный указатели, MEMORY, порядок масок и отключённое старое расположение. [Проверка архива](../../../../../DBreeze.Net8.Tests/BackupActionTests.cs#L162) сверяет общий размер файлов архива при отказе и восстановление после повторного переноса.

[До](../../../../../../DBreezeRust/.artifacts/net8-registration-files-20261223/before-move.tsv) · [После](../../../../../../DBreezeRust/.artifacts/net8-registration-files-20261223/after-move.tsv) · [Обмен](../../../../../../DBreezeRust/.artifacts/net8-registration-files-20261223/final-exchanges/matrix.tsv) · [Стоимость проверки](../measurements.md#23-декабря-2026-года--42918-регистрация-неполного-переноса)

## № 4.29.17. Журнал другой копии при восстановлении

**Сценарий.** Транзакция меняет две строки с 71 и 31 на 92 и 47. Сначала участники сохраняют сведения для отката. Решение Commit уже попало в _DBreezeTranJrnl, но до снятия всех признаков отката процесс завершается. В рабочий каталог попадает журнал из другого комплекта с теми же именами файлов и без решения. В прежних эталонах проверялись схема и файлы таблиц. После [очистки на месте](#-42916-очистка-журнала-зарегистрированной-базы) можно сохранить в эталоне и идентификаторы журнала.

| Состояние после остановки | Исходный журнал | Чужой журнал с эталоном v2 | Чужой журнал с эталоном v3 |
|---|---|---|---|
| Оба участника ожидают завершения | 92 и 47 | 71 и 31 | Отказ до отката |
| Первый участник завершён | 92 и 47 | 92 и 31 | Отказ до отката |

В обоих сценариях хватило замены одного основного файла журнала. После второго открытия прежнее расхождение сохранялось. С версией 3 после возврата исходного комплекта движок оба раза прочитал 92 и 47. Состояние после записи решения до возврата из Commit проверялось остановкой отдельного процесса.

**Как применять.** Для локальной зарегистрированной базы в Windows с поддержкой FILE_ID_INFO обновите [VerifiedDiskPlacement.cs](../../../../../DBreeze.Net8.Tests/VerifiedDiskPlacement.cs#L100) вместе с DLL. На остановленном приложении независимо проверьте происхождение всех файлов и согласованность состояния. Только затем один раз откройте проверенную базу в режиме обслуживания. Пример предполагает, что main, rules и placement уже определены, а referencePath расположен отдельно от базы.

~~~csharp
using (var maintenance = placement.OpenRegistered(main, rules))
{
    byte[] approved = VerifiedDiskPlacement.CaptureWindowsFileSetWithJournal(maintenance);
    using var output = File.Open(referencePath, FileMode.CreateNew, FileAccess.Write);
    output.Write(approved);
    output.Flush(true);
}
~~~

При каждом штатном запуске используйте уже сохранённые байты. Не открывайте базу через OpenRegistered для автоматического обновления эталона после отказа. Открытие само может запустить восстановление.

~~~csharp
using var db = placement.OpenPinned(main, rules, File.ReadAllBytes(referencePath));
~~~

| Версия | Размер | Какие идентификаторы сверяются |
|---|---:|---|
| 1 | 57 Б | Основные файлы схемы и локальных пользовательских таблиц |
| 2 | 105 Б | Те же файлы и их .rol и .rhp |
| 3 | 177 Б | Дополнительно _DBreezeTranJrnl, его .rol и .rhp |

У версии 3 после байта версии идут три идентификатора схемы, три идентификатора журнала по 24 байта и прежние 32 байта контрольной суммы описаний таблиц. [Предварительная сверка](../../../../../DBreeze.Net8/Engine/Scheme.cs#L511) выполняется до открытия схемы. Сразу после получения [эксклюзивных дескрипторов](../../../../../DBreeze.Net8/Storage/FSR.RestorePaths.cs#L215) движок повторно сверяет сам открытый комплект до использования данных отката. Это относится к схеме во всех трёх версиях и к журналу в версии 3. Состав и порядок операций Insert, Select и Commit не менялись.

**Совместимость.** Версия 3 добровольна. Старые эталоны сохраняют прежний охват. Прежняя DLL № 4.29.16 не принимает эталон 3. Обычные 1.138 и 1.143 читают файлы базы, но их запуск может инвалидировать сохранённый эталон 3. Учитывайте это при планировании перехода между версиями. Не исключайте журнал из проверки автоматически. При несовпадении убедитесь в согласованности копии перед обслуживанием. Эталон не определяет, какая из двух копий актуальна. Старые версии могут пересоздать журнал даже при чтении базы. Изменение содержимого в прежних файлах с сохранением их идентификаторов остаётся за пределами проверки. База без независимого эталона остаётся общей темой № 4.29.

[Исходный случай](../../../../../../DBreezeRust/.artifacts/net8-journal-identity-20261222/repro/before.tsv) · [Наборы файлов](../../../../../../DBreezeRust/.artifacts/net8-journal-identity-20261222/recovery/exchange.tsv) · [Незавершённое изменение схемы](../../../../../../DBreezeRust/.artifacts/net8-journal-identity-20261222/schema-markers/cases.tsv) · [Замеры](../measurements.md#22-декабря-2026-года--42917-журнал-другой-копии-при-восстановлении).

## № 4.29.16. Очистка журнала зарегистрированной базы

**Сценарий.** Владелец передал проверенные папки и зарегистрировал размещение. В обеих таблицах уже есть подтверждённые записи. Даже при отсутствии решений в журнале приложение может не запуститься второй раз, если предыдущий запуск прерван в ходе очистки журнала.

~~~csharp
using var db = placement.OpenRegistered(main, rules);
using var tx = db.GetTransaction();
var a = tx.Select<int, int>("a", 1);
var b = tx.Select<int, int>("b", 1);
~~~

**Причина.** После проверки схемы движок открывает _DBreezeTranJrnl, .rol и .rhp в режиме FileMode.Open. Затем прежняя реализация при нулевом числе решений вызывала RemoveAll(true), закрывала три файла и по одному удаляла их. При завершении процесса между этими операциями следующий строгий запуск получал FileNotFoundException. На копии № 5.10.4 с дополнительными точками остановки воспроизведены [три состояния](../../../../../../DBreezeRust/.artifacts/net8-registered-journal-20261222/prior-cuts/results.tsv).

| Последний удалённый файл | Что осталось | Повторный запуск в обоих строгих режимах |
|---|---|---|
| _DBreezeTranJrnl | .rol и .rhp | Отказ |
| .rol | .rhp | Отказ |
| .rhp | Ни одного из трёх файлов | Отказ |

**Как работает сейчас.** Пустой по числу решений [журнал до 10 МиБ включительно](../../../../../DBreeze.Net8/Transactions/TransactionsJournal.cs#L170) пригоден для дальнейшей записи. После обычного Commit в нём могут оставаться неиспользуемые байты. При запуске больше нет обязательного обнуления хвоста. После завершения всех участников восстановления, а также при превышении лимита пустым журналом выполняется [очистка на открытых файлах](../../../../../DBreeze.Net8/Storage/FSR.cs#L1112). Она проходит и в обычном локальном движке с зарегистрированной схемой. Отдельный случай — [достижение лимита во время работы](../../../../../DBreeze.Net8/Transactions/TransactionsJournal.cs#L432). Движок проверяет отсутствие других решений под блокировкой журнала.

1. Записать пустой корень через штатный протокол отката. Пока указатель .rhp активен, прежний корень и данные решения доступны для повторного восстановления.
2. Завершить Commit корня с подтверждённой записью данных и нулевого указателя отката. После этой точки пустой корень не ссылается на прежний хвост.
3. Оставить первые 64 байта основного файла и сократить оба вспомогательных файла до нуля. Сбросить буферы и обновить границы записи. На протяжении всей операции движок удерживает дескрипторы.
4. Если прерванное сокращение оставило старый хвост при уже пустом корне, повторный запуск может использовать такой журнал в пределах лимита.

**Граница исправления.** Если файл уже отсутствует, OpenRegistered и OpenPinned сохраняют отказ. По оставшимся файлам нельзя установить, были ли в утраченном журнале решения о фиксации. Восстанавливайте согласованный комплект по правилам обслуживания. Не создавайте пустой журнал вручную. Идентификаторы журнала по-прежнему не входят в эталоны OpenPinned версий 1 и 2. Незарегистрированная база, MEMORY и RemoteInstance сохраняют прежний путь. Поведение пользовательского RemoveAllKeys не менялось. Основная № 4.29 остаётся открытой для старой базы без независимых сведений о размещении.

[Тест](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1371) · [Остановки при запуске](../../../../../../DBreezeRust/.artifacts/net8-registered-journal-20261222/cases/stops.tsv) · [Остановки во время работы](../../../../../../DBreezeRust/.artifacts/net8-registered-journal-20261222/live/results.tsv) · [Сравнение с прежними версиями](../measurements.md#22-декабря-2026-года--42916-очистка-журнала-зарегистрированной-базы).

## № 4.29.15. Очистка большого файла отката при проверке размещения

У зарегистрированной базы есть сохранённый эталон версии 2. Приложение успешно заменяет значение размером 256 КиБ и закрывается. При последующем чтении через OpenRegistered из таблицы возвращается правильное значение, но следующий OpenPinned с неизменённым эталоном в предыдущей DLL завершается ошибкой. Такой же отказ можно получить, если один раз запустить движок с ошибочной папкой при большом неактивном _DBreezeSchema.rol.

```csharp
// Эталон получен до штатного обновления значения, состав таблиц не менялся.
using (var db = expected.OpenRegistered(main, rules))
using (var tx = db.GetTransaction())
{
    var value = tx.Select<int, byte[]>("orders", 1).Value;
}
// Теперь обычная очистка большого .rol не меняет идентификатор файла.
using var next = expected.OpenPinned(main, rules, reference);
```

**Причина.** При длине .rol от 131 072 байт прежняя сборка удаляла его и создавала заново, если этот конкретный запуск не использовал полный эталон. Это меняло идентификатор файла. В случае схемы очистка также предшествовала проверке регистрации. При несовпадении настроек база уже успевала изменить файл, хотя в откате не было необходимости.

**Порядок работы.**

1. Если указатель активен, движок [завершает восстановление](../../../../../DBreeze.Net8/Storage/FSR.cs#L507). Читать регистрацию из незавершённой схемы нельзя.
2. Для схемы движок [откладывает очистку](../../../../../DBreeze.Net8/Storage/FSR.cs#L554) до [проверки размещения и эталона](../../../../../DBreeze.Net8/Engine/DBreezeEngine.cs#L299). Ошибка проверки не приводит к очистке неактивного журнала.
3. В зарегистрированной локальной базе схема и [пользовательские дисковые таблицы](../../../../../DBreeze.Net8/Storage/StorageLayer.cs#L54) сохраняют идентификатор .rol при [обнулении длины](../../../../../DBreeze.Net8/Storage/FSR.cs#L571). Это работает и при обычном открытии такой базы. Для незарегистрированной базы при успешном запуске сохранено прежнее пересоздание.
4. При прямом открытии через публичный конструктор StorageLayer без движка для зарезервированных имён _DBreezeSchema и _DBreezeTranJrnl необязательная очистка остаётся движку. Так повторный Register или ошибочный Unregister не очищает старый журнал в ходе проверки. Это не меняет обработки активного указателя или операций записи при успешной регистрации.

**Проверка.** [Контроль](../../../../../../DBreezeRust/.artifacts/net8-schema-recycle-20261222/baseline.tsv) и [результат](../../../../../../DBreezeRust/.artifacts/net8-schema-recycle-20261222/actual.tsv) охватывают 18 вариантов при длинах 131 071, 131 072 и 150 000 байт. При 26 из 54 попыток продолжения работы прежняя DLL больше не принимала исходный полный эталон. После правки ни одного такого отказа. В 30 сценариях отклонения проверяемой операции содержимое всех файлов осталось прежним. Из них три сценария касаются незарегистрированной базы, для которой последующее чтение проверено обычным запуском.

| [Опыты с реальными записями](../../../../../../DBreezeRust/.artifacts/net8-schema-recycle-20261222/large/results.tsv) | Результат |
|---|---|
| 16 обновлений строки в 256 КиБ четырьмя DLL, основная и альтернативная папки | После Commit получено 92. Повторный запуск с исходным эталоном успешен в исправленной DLL. |
| 8 остановок тестового процесса после сброса файла данных до завершения Commit | Указатель .rhp был ненулевым. Восстановлены все 262 144 байта со значением 71, указатель сброшен. |
| 8 остановок в процессе записи схемы | Неопубликованное имя отсутствует. Для проверки границы неиспользуемый хвост .rol увеличен до 150 000 байт. При первом запуске с ошибочным размещением схема восстановилась, указатель сброшен, необязательная очистка дождалась принятия правильного эталона. |

**Ограничения.** Активный откат схемы может изменить её файлы и при последующем отказе. Старые DLL могут пересоздавать .rol. Сохранение идентификатора не проверяет содержимое файла. Происхождение данных старой базы без внешнего свидетельства по-прежнему нельзя вывести из одного номера. См. [№ 4.29](N023-placement.md), [тест](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1316) и [стоимость открытия](../measurements.md#22-декабря-2026-года--42915-очистка-большого-файла-отката-при-проверке-размещения).

## № 4.29.14. Новые таблицы в открытом сеансе OpenPinned

Приложение открыло зарегистрированную базу, добавило строку в новую таблицу и переименовало её. Переименование сохраняет номер и закрывает файлы. Если по тому же пути теперь оказалась таблица другого модуля, предыдущая DLL читала из неё 51 вместо 71. В отдельных запусках Insert менял файл второго модуля, а DeleteTable удалял его.

```csharp
using var db = expected.OpenPinned(main, rules, reference);
using (var tx = db.GetTransaction())
{
    tx.Insert("draft", 1, 71);
    tx.Commit();
}
db.Scheme.RenameTable("draft", "orders");
// Здесь orders закрыта. При следующем обращении важен файл, созданный в этом сеансе.
using var reader = db.GetTransaction();
var row = reader.Select<int, int>("orders", 1);
```

**Причина.** При проверке перед запуском у новой таблицы ещё нет номера. Предыдущая сборка использовала обычные настройки для всех новых имён. Даже если приложение позднее запросило эталон, этот вызов только возвращал байты вызывающему коду. У работающего движка не оставалось исходного идентификатора для повторного открытия.

**Исправление.** В OpenPinned [новой дисковой таблице](../../../../../DBreeze.Net8/Engine/Scheme.cs#L656) выделяется место для 24 байт идентификатора основного файла или 72 байт полного набора. Уже имеющийся [путь CreateNew](../../../../../DBreeze.Net8/Storage/FSR.cs#L421) получает идентификаторы из эксклюзивно открытых потоков до первой записи. Движок [добавляет номер в словарь](../../../../../DBreeze.Net8/Engine/Scheme.cs#L1320) под той же блокировкой, что и запись имени. Если запись схемы не удалась, временная запись удаляется. При переименовании номер остаётся за исходной таблицей. [Удаление и замена назначения](../../../../../DBreeze.Net8/Engine/Scheme.cs#L1509) освобождают прежние идентификаторы.

| Проверка | Результат |
|---|---|
| [До](../../../../../../DBreezeRust/.artifacts/net8-new-table-files-20261222/baseline.tsv) и [после](../../../../../../DBreezeRust/.artifacts/net8-new-table-files-20261222/fresh.tsv) | 256 пар. Перенос всего комплекта, основного файла, .rol или .rhp, две папки, восемь действий и четыре режима запуска. При 96 заменах, входящих в проверку, отказ сохранил оба имени и байты всех трёх файлов. После возврата исходных файлов проверены значения 71 и 81. Остальные 160 результатов совпали. |
| [Существующие таблицы](../../../../../../DBreezeRust/.artifacts/net8-new-table-files-20261222/existing.tsv) и [простой](../../../../../../DBreezeRust/.artifacts/net8-new-table-files-20261222/idle.log) | Сохранились 256 результатов № 4.29.13, восемь отказов после простоя и четыре штатных цикла обслуживания. |
| [Срок хранения](../../../../../../DBreezeRust/.artifacts/net8-new-table-files-20261222/creation/counts.tsv) | При двух исходных таблицах добавлены 20 дисковых и одна в памяти. После замены десяти имён и удаления всех остальных число записей в словаре прошло через 2 → 22 → 12 → 2 → 0. У обычного запуска словарь отсутствует. |
| [Сбой записи схемы](../../../../../../DBreezeRust/.artifacts/net8-new-table-files-20261222/failure.tsv) | Для каждого из двух эталонов вызвано исключение после сброса активного указателя отката, записи данных или их сброса. Во всех шести случаях число записей вернулось с 3 до 2. При следующем запуске нового имени нет, доступны обе прежние строки. |

[Тест в репозитории](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1261) начинает с пустой регистрации и без повторного получения эталона проверяет замену каждого файла идентичной копией. Проверка не добавляет запросов метаданных в Insert или Select при уже открытой таблице. [Стоимость создания и сравнение с 1.138 и 1.143](../measurements.md#22-декабря-2026-года--42914-новые-таблицы-в-открытом-сеансе-openpinned).

**Для приложения.** Эталон на следующем старте по-прежнему должен отражать актуальный состав таблиц. После обслуживания проверьте результат и сохраните его явно. Движок не заменяет эталон на диске. Проверка не определяет изменение содержимого внутри того же файла и не устанавливает происхождение старой незарегистрированной базы. Вопрос о такой базе остаётся в [№ 4.29](N023-placement.md).

## № 4.29.13. Замена файлов после OpenPinned

В orders модуля A хранится 71, в invoices модуля B хранится 51. При запуске A эталон верен. До первого обращения к orders на её пути оказывается файл B. Прежняя рабочая сборка читает 51, а вставка меняет данные B. Та же ситуация возможна после автоматического закрытия таблицы при простое. Обычный запуск 1.138 и 1.143 не поддерживает OpenPinned.

Причина в сроке действия проверки. Движок считал общий отпечаток при запуске и затем открывал таблицы по мере необходимости. После сверки у него не оставалось данных для проверки конкретного открытого файла.

| Когда | Что делает движок |
|---|---|
| Успешный OpenPinned | [Сохраняет](../../../../../DBreeze.Net8/Engine/Scheme.cs#L563) идентификаторы дисковых таблиц по их номеру во время прежнего обхода схемы. |
| Первое открытие, повтор после простоя, открытие для восстановления | Сверяет [дескрипторы потоков](../../../../../DBreeze.Net8/Storage/FSR.RestorePaths.cs#L204) [до обработки отката](../../../../../DBreeze.Net8/Storage/FSR.cs#L421). Причиной отказа при несовпадении служит InvalidDataException. Внешний тип ошибки зависит от вызывающего метода. |
| DeleteTable или RenameTable | Проверяет файлы [при удалении](../../../../../DBreeze.Net8/Engine/Scheme.cs#L1685) и [с обеих сторон переименования](../../../../../DBreeze.Net8/Engine/Scheme.cs#L1837) до изменения схемы. |
| [Успешная замена](../../../../../DBreeze.Net8/Storage/FSR.RestorePublication.cs#L47) или RemoveAllKeys с пересозданием | Обновляет идентификаторы в открытом движке. Внешний эталон остаётся у приложения. |
| [Повторное формирование эталона](../../../../../DBreeze.Net8/Engine/Scheme.cs#L694) | Сверяет исходный набор и отказывается включать файл на месте использованного донора. Даже если при переходе с версии 2 на 1 там уже появился новый файл, обращение к прежнему донору даёт FileNotFoundException. Удалите ненужное имя после проверки результата Restore либо штатно создайте таблицу заново на свободном пути. |

[Тест](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1171) заменяет по одному файлу побайтово совпадающей копией. Регистрируются изменения самого файла, даже если его имя и байты совпали. При возврате оригинала доступны исходные строки. В [прежней сборке](../../../../../../DBreezeRust/.artifacts/net8-live-file-set-20261222/baseline.tsv) и [текущей](../../../../../../DBreezeRust/.artifacts/net8-live-file-set-20261222/live2.tsv) выполнены все 256 сочетаний четырёх режимов запуска, двух папок, четырёх вариантов замены и восьми действий. В 96 случаях, охваченных эталоном, получен отказ без изменения файлов и имён. Все 160 контрольных результатов совпали. [После простоя](../../../../../../DBreezeRust/.artifacts/net8-live-file-set-20261222/idle2.log) отдельно проверены восемь замен и четыре штатных цикла обслуживания. [Замеры и обмен файлами](../measurements.md#22-декабря-2026-года--42913-замена-файлов-после-openpinned).

**Границы проверки.** Эталон версии 1 занимает 57 байт и проверяет основной файл, версия 2 занимает 105 байт и дополнительно проверяет .rol и .rhp. Открытая таблица использует прежние дескрипторы. Повторный запрос строки не требует обращения за идентификатором. Для новых таблиц в работающем движке действует [№ 4.29.14](#-42914-новые-таблицы-в-открытом-сеансе-openpinned). Обновляйте его только после независимой проверки всех папок и результатов обслуживания.

Перезапись в том же файле сохраняет идентификатор. Проверка не определяет актуальность содержимого. Не допускайте внешних перемещений во время обслуживания. Проверка пути и последующая операция с ним не образуют атомарного действия. Для старой базы без подтверждённого размещения [№ 4.29](N023-placement.md) остаётся открытой.

## № 4.29.10. Проверка файлов отката на Windows

**Причина.** В первом модуле записали 71. Второй модуль записал 51 и начал замену на 92. Его процесс остановили после сброса данных при активном указателе отката. На закрытой тестовой базе первого модуля заменили только .rol и .rhp парой из второго. Путь, схема и основной файл совпадали с эталоном. При открытии таблицы DBreeze применила чужие старые байты к первому файлу. После возврата исходной пары осталось 51.

| Способ открытия | Первый результат | После возврата своих файлов |
|---|---|---|
| Обычный, 1.138, 1.143 и обе рабочие сборки | 51 | 51 |
| OpenRegistered или OpenPinned с эталоном версии 1, обе рабочие сборки | 51 | 51 |
| OpenPinned с эталоном версии 2, № 4.29.10 | Причина отказа InvalidDataException, все файлы сохранены | 71 |

**Как включить.** Для зарегистрированной локальной базы в Windows можно включить сверку идентификаторов .rol и .rhp вместе с основными файлами схемы и таблиц DISK. При несовпадении открытие останавливается до обработки журнала транзакций. Нужны FILE_ID_INFO, обновлённые [вспомогательный класс](../../../../../DBreeze.Net8.Tests/VerifiedDiskPlacement.cs#L79) в проекте приложения и DBreeze.Net8. Объект expected содержит ранее проверенные параметры размещения. Сначала остановите запись и независимо проверьте исходную базу, включая альтернативные папки и файлы отката. Само первое открытие OpenRegistered может выполнить восстановление. Не создавайте эталон из подозрительного комплекта.

```csharp
// При обслуживании, после независимой проверки базы и всех её папок.
// Путь approvalPath находится вне базы. Для первого сохранения выберите новое имя.
using (var known = expected.OpenRegistered(main, rules))
{
    byte[] files = VerifiedDiskPlacement.CaptureWindowsFileSetWithRollback(known);
    using var output = new FileStream(approvalPath, FileMode.CreateNew, FileAccess.Write);
    output.Write(files);
}

// При последующих запусках.
byte[] approved = File.ReadAllBytes(approvalPath);
using var db = expected.OpenPinned(main, rules, approved);
```

Эталон хранится отдельно от базы. Версия 1 занимает 57 байт и по-прежнему создаётся через CaptureWindowsFileSet. Версия 2 занимает 105 байт. За номером версии идут три идентификатора схемы по 24 байта и 32 байта контрольной суммы упорядоченных записей с именем, номером и тремя идентификаторами каждой таблицы DISK. [Сбор идентификаторов](../../../../../DBreeze.Net8/Engine/Scheme.cs#L490) пропускает MEMORY. [Порядок запуска](../../../../../DBreeze.Net8/Engine/DBreezeEngine.cs#L294) позволяет проверить схему до её собственного отката, затем все пользовательские таблицы до создания объекта журнала. При отказе проверяйте GetBaseException(). Отсутствие файла также может дать FileNotFoundException.

**Обслуживание.** В режиме версии 2 [очистка большого .rol](../../../../../DBreeze.Net8/Storage/FSR.cs#L554) при открытии уже существующего файла сохраняет идентификатор. После завершения отката либо при неактивном указателе движок обнуляет длину через открытый дескриптор. С [№ 4.29.15](#-42915-очистка-большого-файла-отката-при-проверке-размещения) идентификатор сохраняется и при обычном запуске зарегистрированной базы, OpenRegistered и эталоне версии 1. Старая DLL может пересоздать .rol при обслуживании. После изменения состава таблиц, восстановления копии или пересоздания файлов сначала проверьте новое состояние и только затем явно утвердите новый эталон. При отказе автоматически обновлять его нельзя.

**Границы.** Содержимое, перезаписанное в тех же файлах, может измениться при сохранении идентификаторов. Для открытия таблиц после старта см. [№ 4.29.13](#-42913-замена-файлов-после-openpinned). [Файл журнала транзакций](../../../../../DBreeze.Net8/Transactions/TransactionsJournal.cs#L132) исключён из эталонов 1 и 2. Чтобы сверять и его, используйте [версию 3](#-42917-журнал-другой-копии-при-восстановлении). Для зарегистрированной базы см. [очистку без удаления](#-42916-очистка-журнала-зарегистрированной-базы). Проверка не гарантирует актуальность резервной копии. В опытах с записью поверх основной таблицы или поверх пары без замены файлов прочитано 51. Общая № 4.29 остаётся открытой.

[Регрессия с девятью заменами](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L1073) · [До изменения](../../../../../../DBreezeRust/.artifacts/net8-recovery-file-set-20261222/prior/results.tsv) · [После](../../../../../../DBreezeRust/.artifacts/net8-recovery-file-set-20261222/fixed/results.tsv) · [Штатный откат](../../../../../../DBreezeRust/.artifacts/net8-recovery-file-set-20261222/recovery/valid.tsv) · [Границы проверки](../../../../../../DBreezeRust/.artifacts/net8-recovery-file-set-20261222/scope/limits.tsv) · [Замеры](../measurements.md#22-декабря-2026-года--42910-проверка-файлов-отката-на-windows).

## № 4.29.9. Проверка файлов Windows перед восстановлением

**Когда применять.** Для двух экземпляров в разных модулях файл orders может иметь одинаковый номер 10000001. Если после остановки на том же пути появился чужой комплект, совпадение правил, наличие трёх файлов и исправный корень не устанавливают принадлежность таблицы. В опыте с OpenRegistered вместо 71 было прочитано чужое 51. Запись и удаление тоже выполнялись в чужом каталоге.

Для зарегистрированной локальной базы на Windows приложение может сохранить эталон через CaptureWindowsFileSet и передать его в OpenPinned. Движок проверяет файл схемы до открытия схемы и основные файлы пользовательских таблиц DISK до открытия журнала.

**Подключение.** Обновите [VerifiedDiskPlacement.cs](../../../../../DBreeze.Net8.Tests/VerifiedDiskPlacement.cs#L68) в приложении и DBreeze.Net8 вместе. Методы вспомогательного класса внутренние для приложения. Публичный API DBreeze.dll, формат таблиц и служебные записи схемы сохранены.

1. Зарегистрируйте проверенную закрытую базу один раз по инструкции выше. Убедитесь в принадлежности файлов до первой регистрации и до снятия эталона. Первая проверка не может восстановить историю файлов.
2. Во время обслуживания остановите прикладные изменения и операции со схемой. Откройте заведомо правильную базу, дождитесь завершения её восстановления. Сохраните 57 байт рядом с настройками конкретного экземпляра, отдельно от каталогов базы и их резервных копий. Для нескольких модулей используйте отдельные эталоны. В примере approvalPath указывает на новый файл в заранее подготовленном каталоге приложения.
3. При штатном запуске передайте сохранённые байты. Не обновляйте их автоматически при ошибке. Проверьте подключённый том, согласованность копии и журнал обслуживания.

~~~csharp
// Один раз при обслуживании, после независимой проверки файлов.
using (var known = expected.OpenRegistered(main, rules))
{
    byte[] files = VerifiedDiskPlacement.CaptureWindowsFileSet(known);
    File.WriteAllBytes(approvalPath, files);
}

// При следующих запусках модуля.
byte[] approved = File.ReadAllBytes(approvalPath);
using var db = expected.OpenPinned(main, rules, approved);
~~~

**Что сравнивается.** В эталоне один байт версии, 24 байта идентификатора схемы и 32 байта контрольной суммы упорядоченных записей. [Проверка схемы](../../../../../DBreeze.Net8/Engine/Scheme.cs#L490) выполняется до её открытия. После штатного восстановления самой схемы и проверки зарегистрированных путей [движок](../../../../../DBreeze.Net8/Engine/DBreezeEngine.cs#L292) сверяет [дисковые таблицы](../../../../../DBreeze.Net8/Engine/Scheme.cs#L511). Для каждой учитываются длина и байты ключа схемы, номер таблицы, серийный номер тома и 128-битный [идентификатор основного файла](../../../../../DBreeze.Net8/Storage/FSR.RestorePaths.cs#L91). Порядок задаёт обход дерева. Содержимое строк не читается. На обычное чтение и запись дополнительная проверка не ставится.

| Изменение | Результат при следующем OpenPinned |
|---|---|
| Обычные Insert, Commit, изменение существующей строки | Эталон остаётся пригодным, пока основные файлы сохраняют идентичность |
| Появилась только таблица MEMORY | Эталон остаётся пригодным |
| Основной файл заменён отдельной копией с теми же байтами | Отказ до открытия журнала |
| Изменились имена или состав таблиц DISK | Требуется независимо подтвердить новое состояние |
| Файлы перенесены, восстановлены из копии или пересозданы | Сверить новые идентификаторы при обслуживании. Если они изменились, явно утвердить новый эталон |
| Содержимое существующего файла перезаписано без смены идентификатора | Проверка идентичности такого изменения не обнаруживает |

**Эксплуатационные ограничения.** Используйте режим при контролируемых изменениях состава базы. Перед сменой состава, включая автоматическое создание таблиц приложением, предусмотрите явное обновление эталона. Если приложение прервалось в этот период, вернитесь к подтверждённой копии либо вручную проверьте состояние. До записи нового эталона не запускайте модуль автоматически. После внутреннего переноса имя отсутствующего донора необходимо обработать согласно [правилам обслуживания](N026-missing-donor.md). Отсутствующий основной файл препятствует получению эталона.

Для проверки требуется Windows с поддержкой FILE_ID_INFO. В эталон версии 1 не входят .rol, .rhp, файл журнала и содержимое таблиц. Для проверки идентификаторов файлов отката см. [№ 4.29.10](#-42910-проверка-файлов-отката-на-windows). Проверка требует одного обхода схемы и запроса метаданных каждого пользовательского файла DISK при старте. Движок не удерживает все файлы открытыми. Исключите внешнюю замену файлов во время запуска и работы. Эта проверка не определяет актуальность снимка, не устанавливает происхождение данных при первом подключении и не гарантирует неизменность идентификаторов на других томах. При различии эталона причина отказа в GetBaseException() равна InvalidDataException. При отсутствии файла возможна FileNotFoundException. Старые DLL не реализуют новые методы. Обычное открытие существующих баз остаётся доступным.

[Регрессии](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L909) · [До изменения](../../../../../../DBreezeRust/.artifacts/net8-windows-file-set-20261222/prior/results.tsv) · [После изменения](../../../../../../DBreezeRust/.artifacts/net8-windows-file-set-20261222/fixed/results.tsv) · [Пределы проверки](../../../../../../DBreezeRust/.artifacts/net8-windows-file-set-20261222/limits.log) · [Скорость и выделения](../measurements.md#22-декабря-2026-года--4299-проверка-файлов-windows-перед-восстановлением).

## № 4.29.8. Файлы существующей таблицы при OpenRegistered

**Случай.** Таблица orders находится на отдельном томе. После перезапуска путь в правилах прежний, а папка недоступна. Схема и журнал доступны. Приложение выполняет обычный поиск.

~~~csharp
// В закрытой базе уже зарегистрированы main и rules.
// В таблице orders ранее подтверждена строка 1 → 71.
using var db = expected.OpenRegistered(main, rules);
using var tx = db.GetTransaction();
var row = tx.Select<int, int>("orders", 1);
~~~

В сборке до исправления [открытие существующего имени](../../../../../../DBreezeRust/.artifacts/net8-registered-user-files-20261222/before/DBreeze.Net8/Engine/Scheme.cs#L997) создавало папку и пустую таблицу даже в режиме OpenRegistered. Поиск возвращал отсутствие строки. В независимой проверке Insert второго ключа и Commit оставляли видимой только вторую строку. После возврата исходного тома приложение могло увидеть уже другой набор данных.

**Изменение.** В режиме OpenRegistered первое открытие существующей пользовательской таблицы DISK требует основной файл с полным корнем, .rol и .rhp. При исчезновении папки или файла движок сообщает об ошибке и не создаёт пустую замену. [Выбор режима](../../../../../DBreeze.Net8/Engine/Scheme.cs#L1201) происходит при открытии дерева. Для существующего имени он передаёт FileMode.Open в [файловое хранилище](../../../../../DBreeze.Net8/Storage/FSR.cs#L421). Размер проверяется на открытом файле. Перебора пользовательских таблиц при запуске нет. Доступ к уже открытому дереву не требует новой проверки.

| Условие | Результат в OpenRegistered |
|---|---|
| Папка недоступна из-за отсутствия каталога | DirectoryNotFoundException |
| В существующей папке нет основного файла, .rol либо .rhp | FileNotFoundException |
| Основной файл короче корня в 64 байта | InvalidDataException |
| Неизвестное имя, чтение | Строка отсутствует |
| Новое имя, первая запись | Обычное создание таблицы |
| Временная таблица MEMORY | Новая пустая таблица после перезапуска |

В таблице приведены причины из GetBaseException(). DBreeze может обернуть ошибку своим исключением. При отказе сначала проверьте доступность тома и согласованность копии. Не повторяйте открытие автоматически через Open. Прерывание обслуживания тоже может оставить неполный комплект, в том числе без .rol. По одному отсутствующему файлу причина неизвестна.

**Восстановление.** При незавершённом решении журнала [проверка всех участников](../../../../../DBreeze.Net8/Transactions/TransactionsJournal.cs#L210) включает [наличие файлов отката](../../../../../DBreeze.Net8/Storage/FSR.cs#L253) у пользовательских таблиц DISK до сброса первого указателя. При отсутствии второго .rol тест сохраняет активный указатель первого участника. Проверка не удерживает все файлы до конца восстановления. Во время работы нельзя подменять каталоги и файлы извне. Открытие самой схемы может выполнить штатное восстановление.

**Перенос из другой таблицы.** Пока экземпляр помнит успешный RestoreTableFromTheOtherFile, чтение исходного имени возвращает отсутствие строки. Повторная запись создаёт новый комплект через CreateNew. Если по исходному пути уже появился файл, запись завершается ошибкой. После перезапуска прежний формат схемы не позволяет отличить перенесённый источник от потерянной таблицы. В режиме OpenRegistered отсутствие файлов останавливает обращение к этому имени, в том числе при старом решении журнала без отметки носителя. Назначение остаётся доступным после завершённого переноса. См. [жизненный цикл источника](N026-missing-donor.md).

**Границы.** Обычный Open и создание новых таблиц сохраняют прежнее поведение. Полный комплект от другой таблицы по тому же пути по-прежнему может открыться. Проверка требует обновлённую DBreeze.Net8. Обновления одного VerifiedDiskPlacement.cs недостаточно. Публичный API и формат файлов сохранены.

[Регрессия](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L665) · [До исправления](../../../../../../DBreezeRust/.artifacts/net8-registered-user-files-20261222/prior/matrix.tsv) · [После исправления](../../../../../../DBreezeRust/.artifacts/net8-registered-user-files-20261222/fixed/matrix.tsv) · [Замеры](../measurements.md#22-декабря-2026-года--4298-файлы-существующей-таблицы-при-openregistered).

## Перенос и возврат

После штатного закрытия перенесите согласованную копию, включая служебные таблицы и файлы отката. Проверьте назначение каждой таблицы самостоятельно. Создайте новый VerifiedDiskPlacement с проверенными новыми папками. Вызовите moved.ReplaceRegistration(expected) на копии. Для возврата к свободному выбору папок вызовите moved.Unregister() на закрытой копии. Оба вызова сверяют прежнюю запись. Ни один вызов не перемещает пользовательские файлы.

[Средство обслуживания](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L30) требует существующие файлы схемы и журнала с их .rol и .rhp, чистые указатели отката и отсутствие решений в журнале. Повторная регистрация поверх существующей запрещена. Если восстановление не завершено, верните исходные папки и сначала закончите его штатным движком. При вызове без Backup архив не получает изменения схемы. Чтобы затем продолжить архивирование, потребуется новая полная согласованная копия и новая цепочка. При восстановлении в один каталог отдельно проверьте размещение всех альтернативных таблиц.

## № 4.29.5. Регистрация путей при инкрементальном архивировании

**Когда это важно.** Для закрытой базы с действующим инкрементальным архивом передавайте прежние настройки Backup в Register, ReplaceRegistration и Unregister. Изменения схемы тогда попадают в архив в том же порядке, что при обычной работе движка. Изменены исходники средства обслуживания, включаемого в приложение. Обновите [RegisteredDiskPlacement.cs](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L47) и пересоберите служебный проект.

В первом опыте архив содержал таблицу orders со значением 71 до регистрации. После неё обычная транзакция записала 93. Восстановленная копия вернула 93, но открылась без проверки размещения. [В трёх опытах](../../../../../../DBreezeRust/.artifacts/net8-placement-backup-20261222/before.log) размер архива при регистрации не изменился. После создания ещё 1 и 16 таблиц размеры восстановленной и исходной схем совпали, а содержимое различалось. Одной проверки значений и размеров недостаточно.

**Причина.** При обслуживании схема открывалась через отдельную DBreezeConfiguration с выключенным Backup. [FSR](../../../../../DBreeze.Net8/Storage/FSR.cs#L236) запоминает активность архива при создании. Последующие физические изменения не включают пропущенную запись автоматически. Теперь [средство регистрации](../../../../../DBreeze.Net8.Tests/RegisteredDiskPlacement.cs#L85) копирует абсолютную папку и интервал в собственную конфигурацию до создания StorageLayer. Оно не использует поток вызывающего кода. Передавать следует настройки того же архива после штатного закрытия движка. Папка должна существовать. Если при запуске использовался относительный путь, для обслуживания заранее сохраните проверенный абсолютный путь и исходный интервал.

~~~csharp
// Движок закрыт. Папка архива и интервал проверены по настройкам этого экземпляра.
using var backup = new DBreeze.Storage.Backup
{
    BackupFolderName = archiveFolder,
    IncrementalBackupFileIntervalMin = originalIntervalMinutes
};
expected.Register(backup);
~~~

После намеренного переноса файлов на закрытой базе для продолжения этой же цепочки вызовите moved.ReplaceRegistration(expected, backup). Для снятия проверки используйте moved.Unregister(backup). Каждый вызов относится к отдельному этапу обслуживания. Для обычного запуска повторять их не нужно.

**Восстановление на другом диске.** BackupRestorer раскладывает файлы в одну папку. Выполните полное восстановление в отдельную папку, включая все нужные интервалы. Самостоятельно проверьте, что это верные архив и экземпляр. Для чистой закрытой копии создайте новый эталон под фактическую раскладку и замените исходную регистрацию. Пример для двух дисковых таблиц без таблиц в памяти.

~~~csharp
var copy = new VerifiedDiskPlacement(absoluteRestoredFolder, []);
copy.ReplaceRegistration(expected);
using var restored = copy.Open(absoluteRestoredFolder, []);
~~~

Здесь expected — последний зарегистрированный эталон источника в момент снимка. Не подключайте к копии архив или альтернативные папки действующей базы. После изменения копии начните для неё отдельную цепочку от нового полного снимка. Если в журнале есть незавершённое решение, сначала требуется его восстановление в исходном размещении на изолированной копии. Средство регистрации откажется менять такую схему.

**Границы.** Передача Backup не исправляет задним числом архив с пропущенными изменениями. Сохраните исходные файлы и начните от проверенного полного снимка. Путь и интервал задаёт приложение, принадлежность архива по одному имени файла установить нельзя. Старые DLL читают схему и пропускают условие размещения. Проверку выполняет исправленная DBreeze.Net8. Общее ограничение № 4.29 для баз без утверждённого эталона сохраняется.

[Постоянный тест](../../../../../DBreeze.Net8.Tests/BackupActionTests.cs#L62) · [36 восстановлений и 108 чтений](../../../../../../DBreezeRust/.artifacts/net8-placement-backup-20261222/data/matrix2/matrix.tsv) · [Скорость и выделения](../measurements.md#22-декабря-2026-года--4295-регистрация-путей-при-инкрементальном-архивировании).

## № 4.29.6. Локальная регистрация и RemoteInstance

**Когда проявляется.** В папке db закрытой локальной базы сохранилась прежняя копия заказа 51. Действующая копия со значением 71 находится в папке other. У обеих один номер 10000001. Путь other утверждён в схеме. Приложение обращается к db через DBreezeRemoteEngine.

**До исправления.** При запуске проверка выполнялась только для DISK. Удалённый клиент использовал номер из схемы по своему маршруту, получал 51 и записывал 92 в старую копию. Согласованное локальное размещение по-прежнему возвращало 71. Ошибка возможна при обращении к закрытой локальной базе или её копии через удалённый обработчик. Регистрация дискового размещения появилась в рабочем варианте .NET 8. Результаты для 1.138 и 1.143 относятся к чтению такой схемы старым клиентом.

**Изменение.** В [начале работы](../../../../../DBreeze.Net8/Engine/DBreezeEngine.cs#L298) с дисковой или удалённой схемой клиент проверяет наличие служебной записи. [Если она существует](../../../../../DBreeze.Net8/Engine/Scheme.cs#L460), удалённый доступ прекращается с DBreezeException и исходной InvalidDataException. Ошибка возникает при ленивой инициализации через GetTransaction или Scheme. Схема закрывается. Журнал и пользовательские таблицы не открываются. Само открытие схемы по-прежнему может потребовать её штатного восстановления. Формат данных сохранён. При вставке или поиске проверка не повторяется.

**Почему обычно нет лишнего обращения к серверу.** При открытии схемы клиент сначала получает счётчик номеров. Ключи счётчика и размещения начинаются с четырёх одинаковых байтов. Если на этом общем участке [в уже загруженном узле есть прямая ссылка на значение](../../../../../DBreeze.Net8/LianaTrie/LTrieRootNode.cs#L1468), найденный счётчик занимает её один. Другого ключа на том же участке быть не может. При ветвлении, незагруженном пути или отсутствии счётчика выполняется обычное чтение ключа регистрации. Проверена и зарегистрированная схема, в которой ещё нет пользовательских таблиц и счётчика.

**Действия после отказа.** Если база должна работать локально, откройте её с утверждёнными правилами. Для переноса на сервер сначала завершите восстановление в исходном размещении. Закройте движок, сделайте согласованную копию и проверьте, где окажется каждая таблица. Удалённый движок без специальных правил читает нумерованные файлы в папке сервера. Для примера выше перед запуском ему нужен комплект со значением 71. Одна лишь отмена регистрации оставит там 51. Если папка изменилась, сначала [подтвердите новые пути на закрытой копии](#перенос-и-возврат). Снимайте регистрацию через Unregister только с проверенной копии, подготовленной для сервера. При активном архивировании учитывайте [порядок работы с Backup](#-4295-регистрация-путей-при-инкрементальном-архивировании). Отмена регистрации не переносит файлы. Для отказа при несовместимом размещении требуется исправленная клиентская DLL. Старые клиенты игнорируют условие даже с обновлённым обработчиком на сервере.

[Регрессия](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L530) · [версии создателя и клиента](../../../../../../DBreezeRust/.artifacts/net8-placement-route-20261222/checked/matrix.tsv) · [версии сервера и клиента](../../../../../../DBreezeRust/.artifacts/net8-placement-route-20261222/traffic/rows.tsv) · [замеры](../measurements.md#22-декабря-2026-года--4296-локальная-регистрация-и-remoteinstance).

## Совместимость и ограничения

[Служебный ключ](../../../../../DBreeze.Net8/Engine/DiskPlacementRecord.cs#L13) @@@@DiskPlacement хранит байт версии 1 и 32 байта SHA-256 от последовательности строк с длинами. В записи нет путей для последующего открытия. Записи @ut остаются десятибайтовыми. Нет дополнительного файла и записи при обычном чтении. Старые DLL игнорируют условие размещения. Не полагайтесь на эту проверку при работе старого клиента. Защита от подмены файлов по тому же пути, изменения целей ссылок и выбора неверного исходного эталона отсутствует. Регистрация предназначена для локальной DISK. Чистая MEMORY работает без неё. При наличии локальной регистрации исправленный удалённый клиент прекращает открытие схемы.

[Регрессии](../../../../../DBreeze.Net8.Tests/PlacementApprovalTests.cs#L96) проверяют чужую папку, перестановку правил, замену словаря, закрытую копию, неизвестную версию, незавершённое решение, активный указатель отката и явный перенос. В [16 обменах](../../../../../../DBreezeRust/.artifacts/net8-placement-schema-20261222/trials/registered.tsv) проверены четыре поколения DLL вместе с открытием базы после снятия регистрации. [Скорость и память](../measurements.md#22-декабря-2026-года--429-закрепление-проверенных-путей-при-перезапуске).
