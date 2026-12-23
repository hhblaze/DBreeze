---
type: report
title: "№ 7.4. Исходная причина ошибки и сообщение DBreezeException"
description: "N096 и N175. Почему обработка ошибки регистрации скрывала первичную причину и какие сообщения изменились в .NET 8."
sources:
  - id: factory
    resource: "../../../../../DBreeze/Exceptions/DBreezeException.cs"
  - id: coordinator
    resource: "../../../../../DBreeze.Net8/Transactions/TransactionsCoordinator.cs"
  - id: merge
    resource: "../../../../../DBreeze.Net8/Transactions/Transaction.Net8.cs"
  - id: tests
    resource: "../../../../../DBreeze.Net8.Tests/ExceptionFactoryTests.cs"
  - id: reference
    resource: "../../../../../../DBreezeRust/tools/oracle/ErrorsProbe.cs"
---

# № 7.4. Исходная причина ошибки и сообщение DBreezeException

## Как воспроизвести на обычной записи

При включённом NotifyAhead_WhenWriteTablePossibleDeadlock в новой MEMORY-базе выполните две записи в разные таблицы без предварительного резервирования.

```csharp
using var tx = db.GetTransaction();
tx.Insert("left", "a", 9);
tx.Insert("right{0}", "b", 9);
```

[Координатор](../../../../../DBreeze.Net8/Transactions/TransactionsCoordinator.cs#L373) сообщает, какую вторую таблицу следовало указать в SynchronizeTables. Историческая [ветвь регистрации](../../../../../DBreeze/Exceptions/DBreezeException.cs#L302) передавала в String.Format уже готовое описание исключения с именем таблицы. Для {0} нет аргумента, поэтому приложение видело FormatException. Удвоенные скобки превращались в одиночные. При прямом вызове фабрики без причины происходил NullReferenceException.

[Исправленная ветвь](../../../../../DBreeze/Exceptions/DBreezeException.cs#L297) добавляет описание причины один раз. В обработчике доступен исходный объект через InnerException. Если пользовательский ToString сам завершился с ошибкой, в сообщение попадает имя типа причины. Вызывать ToString на всей цепочке по-прежнему может быть небезопасно для такого пользовательского класса. Для диагностики достаточно Message и типа InnerException. Сам отказ в резервировании завершает данную транзакцию. Для повторной попытки откройте новую и вызовите SynchronizeTables перед первой записью.

## Что увидит приложение

| Вызов | Поведение исправленной DLL |
|---|---|
| Throw(ex) и GENERAL_EXCEPTION_DB_OPERABLE | Database operation failed! либо переданное непустое сообщение |
| TABLE_IS_NOT_OPEARABLE | В сообщении указана недоступность таблицы и её имя, если оно передано |
| KEYS_IN_TABLES_HAVE_DIFFERENT_SIZE | Keys in tables have different sizes! |
| UNKNOWN и неименованные коды | Сохранён текст Unknown mistake occured и переданная причина |
| TRANSACTION_TABLE_WRITE_REGISTRATION_FAILED | Сохранён прежний префикс, причина необязательна |

[Слияние таблиц](../../../../../DBreeze.Net8/Transactions/Transaction.Net8.cs#L34) больше не создаёт фиктивную причину. Исключение возникает на том же элементе при несовпадении длин сериализованных ключей. В прямом и обратном направлениях до ошибки возвращаются те же строки. Транзакция остаётся работоспособной после такой ошибки чтения. При [двойной ошибке подготовки и отката](../../../../../DBreeze.Net8/Transactions/TransactionsCoordinator.cs#L742) сохраняется тип внешнего исключения и разделитель в тексте. В InnerException доступна первичная ошибка, в описании второй при сбое форматирования остаётся её тип.

## Совместимость и проверка

Рабочая ветвь включена символом DBREEZE_EXCEPTION_FACTORY только в DBreeze.Net8. Обработчики, ожидающие FormatException или NullReferenceException от регистрации, должны учитывать DBreezeException. Проверки полного текста Unknown mistake occured для трёх известных кодов нуждаются в пересмотре. Сигнатуры, состав перечисления, порядок записи и формат базы сохранены.

[Регрессия](../../../../../DBreeze.Net8.Tests/ExceptionFactoryTests.cs#L20) проверяет все 50 кодов, два неименованных значения, null, скобки, отказ ToString, резервирование таблиц и оба направления слияния. В [выводе 1.138](../../../../../../DBreezeRust/.artifacts/net8-exceptions-20261222/files/1.138.txt) 151 результат. Все совпадают с соответствующими строками [1.143](../../../../../../DBreezeRust/.artifacts/net8-exceptions-20261222/files/1.143.txt). В [рабочей DLL](../../../../../../DBreezeRust/.artifacts/net8-exceptions-20261222/files/exceptions.txt) изменилось 13 из 157 результатов. Во всех [семи отдельных вызовах](../../../../../../DBreezeRust/.artifacts/net8-exceptions-20261222/files/exceptions.special) сохранены причина и исходный текст. См. [замеры](../measurements.md#22-декабря-2026-года--74-исходная-причина-ошибки-и-сообщение-dbreezeexception) и [изменения для пользователей](../release-notes.md).
