---
type: Audit Finding
title: "№ 4.59.1. Null вместо ключа Insert и InsertPart"
description: "Проверка ключа до записи предупреждает откат прежних изменений одной таблицы при недопустимом аргументе."
sources:
  - id: transaction
    resource: "../../../../../DBreeze.Net8/Transactions/Transaction.cs"
  - id: nested
    resource: "../../../../../DBreeze/LianaTrie/NestedTables/NestedTable.cs"
  - id: trie
    resource: "../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs"
  - id: coordinator
    resource: "../../../../../DBreeze.Net8/LianaTrie/NestedTables/NestedTablesCoordinator.cs"
  - id: tests
    resource: "../../../../../DBreeze.Net8.Tests/WriteValidationTests.cs"
  - id: owner
    resource: "Решение владельца от 20 декабря 2026 года по вопросу № 4.59.1"
---

# № 4.59.1. Null вместо ключа при вставке

**Исправлено в рабочей копии DBreeze.Net8.** Владелец установил правило для последующих карточек. У записываемой строки должен быть ключ. Пустая строка и массив длины ноль являются ключами, null ключом быть не может. Отдельно рассматривать отсутствие границы обхода и значение null в самой записи.

## Как проявлялась ошибка

```csharp
using var tx = db.GetTransaction();
tx.SynchronizeTables("t", "side");
tx.Insert("t", "prior", 14);
tx.Insert("side", 1, 2);
try { tx.Insert<string, int>("t", null, 77); }
catch (Exception) { /* перехват для воспроизведения */ }
tx.Commit();
```

В 1.138 и 1.143 после перехвата строка prior пропадала, а в side сохранялась 2. Такой же результат давал `tx.InsertPart<string, int>("t", null, 77, 1)`. С исправлением оба вызова выдают DBreezeException с причиной KEY_CANT_BE_NULL. При последующем Commit обе предыдущие записи сохраняются. Явный Rollback по-прежнему отменяет незавершённые изменения.

| Вызов с null вместо ключа | До исправления | Причина |
| --- | --- | --- |
| Insert | ArgumentNullException | Корень пропускал вставку. [Очистка дочерних записей](../../../../../DBreeze.Net8/LianaTrie/NestedTables/NestedTablesCoordinator.cs#L916) получала null для поиска в словаре. |
| InsertPart | NullReferenceException | Корень возвращал null вместо ссылки. [Обновление смещения](../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs#L651) читало отсутствующий адрес. |

Обе операции попадали в обработчик внутренней ошибки, и дерево отменяло предыдущую запись. В обычной транзакции ключ теперь проверяется до открытия таблицы в [Insert](../../../../../DBreeze.Net8/Transactions/Transaction.cs#L1358) и [InsertPart](../../../../../DBreeze.Net8/Transactions/Transaction.cs#L1470). В [Add](../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs#L539) и [AddPartially](../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs#L636) проверяется фактический ключ до изменения дерева, в том числе при вставке через записываемый объект NestedTable. Общий ConvertKey, прямые методы корня AddKey и AddKeyPartially, Select и RemoveKey оставлены с прежним поведением. Контракт пустой и отсутствующей границ обхода рассматривается в [№ 4.45](N082-empty-key.md).

## Проверки

- На теге 1.138, эталонной 1.143 и рабочей сборке проверены восемь сценариев в памяти и на диске, в том числе после повторного открытия. В отдельной базе проверены два варианта Insert, InsertPart, Select, RemoveKey и три вызова во вложенной таблице.
- [WriteValidationTests](../../../../../DBreeze.Net8.Tests/WriteValidationTests.cs) проверяет отсутствие новой таблицы в схеме при отказе, ссылочные и nullable-ключи, пустые ключи, null как значение обычной записи, сохранность правок обеих таблиц и вложенного слота, Commit, Rollback и повторное открытие диска.
- Стенд в DBreezeRust, `.artifacts/net8-459-20261220-2302/more/Program.cs`, ответы `obs-more-tag.txt`, `obs-more-v143.txt`, `obs-more-patch.txt` до изменения и `obs-more-fixed-patch.txt` после.

[Родительский вопрос № 4.59](N166-partial-rollback.md) · [ChangeKey](N099-change-key.md) · [Измерения](../measurements.md) · [Разборы](index.md)
