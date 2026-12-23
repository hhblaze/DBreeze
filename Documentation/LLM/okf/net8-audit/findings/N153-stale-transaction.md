---
type: Audit Finding
title: "№ 4.3, N153. Фиксация, откат и поздний Dispose прежней транзакции"
description: "Как связаны старый кеш таблиц, потеря записи при успешном Commit и повторное использование номера потока."
sources:
  - id: tests
    resource: "../../../../../DBreeze.Net8.Tests/TransactionOwnerTests.cs"
  - id: owners
    resource: "../measurements.md"
  - id: transactions
    resource: "../../../../../DBreeze.Net8/Transactions/Transaction.cs"
  - id: coordinator
    resource: "../../../../../DBreeze.Net8/Transactions/TransactionsCoordinator.cs"
  - id: unit
    resource: "../../../../../DBreeze.Net8/Transactions/TransactionUnit.cs"
  - id: runner
    resource: "../../../../../DBreeze.Net8.Tests/Program.cs"
  - id: history
    resource: "История Git проекта DBreeze от 92a1356 до 9cf5f3a, включая тег v1.138"
  - id: report
    resource: "Снимок отчёта net8-observations.md в DBreezeRust, версия DLL 1.143.2026.1203"
  - id: oracle
    resource: "Исходники Oracle и сопутствующие сценарии из DBreezeRust на момент передачи"
---

# № 4.3. Старая транзакция могла подтвердить или отменить записи следующей

21 декабря 2026 года. Исправлено в рабочей сборке DBreeze.Net8. Первоначальный пример N153 показывал поздний Dispose. Дополнительная проверка выявила также успешный Commit с отсутствующей строкой и запись, пережившую явный Rollback. Случай воспроизводится в 1.138 и 1.143. Изменять публичные поля для него не требуется.

## Порядок вызовов

Один экземпляр DBreeze, один поток. Параметр NotifyAhead_WhenWriteTablePossibleDeadlock включён. Первая запись A резервирует таблицу a. Перед записью во вторую таблицу движок обнаруживает отсутствие SynchronizeTables и прекращает A. Её объект всё ещё доступен в обработчике ошибки.

```csharp
using var a = db.GetTransaction();
a.Insert("a", 1, 11);
try
{
    a.Insert("b", 2, 22);
}
catch (DBreeze.Exceptions.DBreezeException)
{
    using var b = db.GetTransaction();
    b.Insert("c", 3, 33);
    a.Rollback();  // В старых версиях откатит запись b.
    b.Commit();
}
```

Этот код воспроизводит старый дефект. В исправленной версии вызов a.Rollback() выдаёт исключение. Для повтора завершите using у A и выполняйте операции только через B. В контрольных опытах ошибку устаревшего вызова перехватывали отдельно, чтобы проверить результат B.

| После вставки в B | 1.138 и 1.143 | Рабочая .NET 8 |
| --- | --- | --- |
| A.Dispose(), B.Commit() | Commit B выдаёт ошибку, ключа 3 нет | Ключ 3 сохранён |
| A.Rollback(), B.Commit() | Commit B успешен, ключа 3 нет | Отказ A, ключ 3 сохранён |
| A.Commit(), B.Rollback() | Оба вызова успешны, ключ 3 остался | Отказ A, ключа 3 нет |
| A вставляет 4 в ту же таблицу, B.Commit() | В B попадают 3 и 4 | Отказ A, только 3 |

Проверены MEMORY и DISK, для DISK также повторное открытие движка. В отдельной серии A уже прошла Dispose, прежде чем открыли B. Сохранилась та же проблема записи через старую ссылку. Повторный Dispose в этом случае уже был безопасен.

## Причина

Реестр использует номер потока как ключ. После принудительного завершения A у потока снова есть право открыть транзакцию. В этот момент номер тот же, а TransactionUnit уже другой. Повторный поиск по номеру не определяет, какая транзакция вызвала Commit, Rollback или Dispose. Отдельно в кеше A могла оставаться ссылка на общее дерево. Проверки только в Dispose недостаточно.

- [Координатор](../../../../../DBreeze.Net8/Transactions/TransactionsCoordinator.cs#L158) проверяет принадлежность регистрации перед освобождением и помечает её завершённой до снятия. Пока освобождаются деревья писателя, его резервирования остаются видны согласно [№ 4.1](N013-writer-handoff.md).
- [TransactionUnit](../../../../../DBreeze.Net8/Transactions/TransactionUnit.cs#L23) хранит признак завершения. Его проверяют [перед записью](../../../../../DBreeze.Net8/Transactions/Transaction.cs#L96) и [до получения таблицы из кеша](../../../../../DBreeze.Net8/Transactions/Transaction.cs#L475). Старая ссылка отклоняется через штатный DBreezeException с TRANSACTION_DOESNT_EXIST.
- [Commit](../../../../../DBreeze.Net8/Transactions/TransactionsCoordinator.cs#L667) и [Rollback](../../../../../DBreeze.Net8/Transactions/TransactionsCoordinator.cs#L767) получают исходный TransactionUnit напрямую. При резервировании проверяется совпадение с текущей регистрацией. Обычный Commit и обычный Rollback оставляют транзакцию активной для следующего цикла.
- Для сеанса с блокировкой срок владения заканчивается при Dispose. Повторная попытка открыть блокируемый сеанс на этом потоке до освобождения первого выдаёт TRANSACTION_NESTED_NOT_ALLOWED, включая случай, когда прежняя запись уже снята после ошибки. Это исключает ожидание своей блокировки. Поздний Dispose по-прежнему допустим из другого потока. Одновременная работа с объектом во время его освобождения не предусмотрена.

## Проверки

[StaleTransaction и FailedSession](../../../../../DBreeze.Net8.Tests/TransactionOwnerTests.cs#L170), режим `--transaction-owners`. Отдельно проверены удаление, вставка, очередь, чтение через прежний кеш, блокировка, два независимых потока и открытие после ошибки. Сравнение со старыми версиями и дополнительные наблюдения сохранены в [замерах](../measurements.md). Смежные случаи с изменяемыми полями и входными масками разобраны в [№ 4.37 и № 4.39](N032-transaction-owner.md).

[Решения](../decisions.md) · [Все разборы](index.md)
