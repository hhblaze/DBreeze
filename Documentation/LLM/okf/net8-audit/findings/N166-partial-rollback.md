---
type: Audit Finding
title: "N166. Откат одной таблицы после ошибки InsertPart"
description: "Ранее ошибка одного аргумента откатывала предшествующие записи только в затронутой таблице."
sources:
  - id: trie
    resource: "../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs"
  - id: root
    resource: "../../../../../DBreeze.Net8/LianaTrie/LTrieRootNode.cs"
  - id: tests
    resource: "../../../../../DBreeze.Net8.Tests/WriteValidationTests.cs"
  - id: evidence
    resource: "DBreezeRust, _docs/okf/net8-observations.md 1692–1704, tools/oracle/KeyTypes.cs 61–93, 1.143.2026.1203"
---

# № 4.59. Ошибка одной записи и предшествующие изменения

**Исправлено в рабочей копии DBreeze.Net8.** Владелец решил сохранить изменения обеих таблиц при отказе одной операции из-за неверного аргумента. Типы исключений сохранены. Явный Rollback и закрытие без Commit отменяют все незавершённые изменения.

## Как воспроизвести на 1.138 и 1.143

```csharp
using var tx = db.GetTransaction();
tx.SynchronizeTables("part", "side");
tx.Insert("part", 1, "abc");
tx.Insert("side", 1, 123);
tx.Commit();

tx.Insert("part", 1, "def");
tx.Insert("part", 9, 900);
tx.Insert("side", 1, 456);
try { tx.InsertPart("part", 1, (int?)null, 1); }
catch (DBreeze.Exceptions.DBreezeException) { /* только для опыта */ }
tx.Insert("part", 10, 1000);
tx.Commit();
```

| После повторного открытия | 1.138 и 1.143 | С исправлением |
| --- | --- | --- |
| part[1] | abc | def |
| part[9] | нет записи | 900 |
| part[10] | 1000 | 1000 |
| side[1] | 456 | 456 |
| Если после ошибки записать байт X в part[1] по смещению 1 | aXc | dXf |

В старых версиях обработчик исключений LTrie вызывал RollBack только для дерева part. У side сохранялись незавершённые данные. Смещение уже проверялось до входа в этот обработчик. Теперь [Insert](../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs#L541), [InsertPart](../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs#L642) и [RemoveKey](../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs#L712) проверяют длину ключа заранее. Для частичной записи сохраняется порядок ошибок по смещению, длине ключа и отсутствию значения. [Проверки корня](../../../../../DBreeze.Net8/LianaTrie/LTrieRootNode.cs#L395) общие для вызовов из дерева и его прямого API. Внутренние ошибки модификации по-прежнему запускают откат.

При [ChangeKey](N099-change-key.md) длина назначения проверяется до удаления найденного источника. Если исходного ключа нет, сохранён ответ false для слишком длинного назначения. Вопрос о null при переименовании имеет отдельное решение № 4.56. Для null вместо ключа в Insert и InsertPart принято [отдельное решение № 4.59.1](N166-null-key.md).

В [тестах](../../../../../DBreeze.Net8.Tests/WriteValidationTests.cs) проверены обе таблицы, вложенные операции, прямой вызов корня, длины 65 535 и 65 536 байт, отсутствие источника, повторная запись после исключения, Commit, Rollback, закрытие без фиксации и повторное открытие диска. В изолированном опыте проверены 18 вариантов в MEMORY и DISK на 1.143 и рабочей сборке. На 1.138 пропущены два варианта с предельным смещением. Материалы в DBreezeRust, `.artifacts/net8-459-20261220-2302/probe/Program.cs` и `obs-*.txt`. Проверки можно повторить через `DBreeze.Net8.Tests --write-validation` в отдельном тестовом каталоге.

[Измерения](../measurements.md) · [Реестр](../decisions.md) · [Опросник](../questionnaire.md) · [Разборы](index.md)
