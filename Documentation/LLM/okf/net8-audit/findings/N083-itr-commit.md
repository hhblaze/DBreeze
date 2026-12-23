---
type: Audit Finding
title: "№ 4.57. Порядок подготовки и завершения ITRCommit"
description: "Ручной двухфазный вызов для LTrie сохраняет черновик при ошибке порядка и допускает повтор соответствующей фазы."
sources:
  - id: interface
    resource: "../../../../../DBreeze.Net8/Transactions/ITransactable.cs"
  - id: tree
    resource: "../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs"
  - id: coordinator
    resource: "../../../../../DBreeze.Net8/Transactions/TransactionsCoordinator.cs"
  - id: journal
    resource: "../../../../../DBreeze.Net8/Transactions/TransactionsJournal.cs"
  - id: disk
    resource: "../../../../../DBreeze.Net8/Storage/FSR.cs"
  - id: baseline
    resource: "DBreezeRust, _docs/okf/net8-observations.md, исходная строка 814"
---

# № 4.57. Порядок подготовки и завершения ITRCommit

В 1.143 ручной вызов `ITRCommitFinished()` у изменённого дерева мог сбросить признак правки без подготовки. Например, после фиксации `63` следующий `Add` менял байт на `01`. Вызовы `ITRCommitFinished()` и затем `SingleCommit()` оставляли `01` в черновом чтении, а подтверждённое чтение и повторное открытие диска давали `63`. На прежней сборке повторный `ITRCommit()` на дереве с двумя ключами мог также поменять подтверждённый `Count` до завершения. Штатный публичный вызов для приложения — `Transaction.Commit()`. Он передаёт подготовку и завершение координатору. [Исторический сценарий](../../../../../../DBreezeRust/_docs/okf/net8-observations.md#itrcommitfinished-без-itrcommit-скрывает-незаписанные-изменения-ltrie) · [Координатор](../../../../../DBreeze.Net8/Transactions/TransactionsCoordinator.cs#L681).

## Ручная фиксация LTrie

| Состояние | Допустимое действие |
| --- | --- |
| Дерево без правок | `ITRCommit()` и `ITRCommitFinished()` возвращаются без фиксации. Повтор завершения также допустим. |
| Есть правки, успешной подготовки ещё не было | `ITRCommitFinished()` выбрасывает `InvalidOperationException` до побочных действий. Подготовьте дерево или откатите черновик. |
| Подготовка завершена | Повторный `ITRCommit()` возвращается, сохраняя прежний корень подтверждённого чтения. Допустимы `ITRCommitFinished()` и методы отката `RollBack()`, `SingleRollback()` и `ITRRollBack()`. Новая запись и `SingleCommit()` отклоняются. |
| Ошибка при подготовке | Выполните откат перед новой попыткой. Подготовка могла уже сохранить прежний корень или начать сброс данных. |
| Ошибка после начала завершения | Повторите `ITRCommitFinished()`. Откат запрещён, поскольку часть изменений уже могла стать долговечной. При неопределённом исходе на удалённом сервере действует порядок повторного открытия базы. |

Дерево отслеживает фазы записи и признак незавершённых правок. Запись через ранее открытое вложенное дерево проверяет состояние родительского дерева, чьё хранилище оно использует, даже если собственный корень потомка ещё не подготавливался. Подготовка сохраняет старый корень для подтверждённого чтения. Завершение публикует новую версию. [Фазы и проверка порядка](../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs#L1824) · [Проверка вложенного дерева](../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs#L206) · [Неопределённый ответ сервера](N169-remote-commit.md).

Для нескольких таблиц журнал проверяет встроенные `LTrie` до записи решения группы. Пользовательские реализации `ITransactable` продолжают получать вызовы по прежнему контракту. На DISK признак снятия маркера отката в памяти меняется после записи и сброса файла маркера и, при активном Backup, после передачи маркера в резервную копию. Ошибка на этих шагах оставляет возможность повторить завершение. [Проверка участников](../../../../../DBreeze.Net8/Transactions/TransactionsJournal.cs#L335) · [Запись маркера](../../../../../DBreeze.Net8/Storage/FSR.cs#L2402) · [Повтор завершения группы](N070-journal-finish.md).

## Проверки исходного поведения

На Windows эталонный стенд выполнил 1 374 строки проверок для 1.138, 1.143 и рабочей сборки до исправления № 4.57. Сборка с № 7.1.3 совпала с 1.143 во всех 458 строках. Материалы находятся в DBreezeRust, `.artifacts/net8-itr-test-20261221`. С окончательной сборкой сравнительный прогон дал 2 072 строки по четырём DLL и 48 явных проверок нового контракта. Постоянная группа тестов проверяет в том числе запись через чистого вложенного участника, отказ до записи решения группы, откат после сбоя подготовки и повтор записи и сброса маркера DISK. Регрессия на прежней рабочей сборке падает при первом завершении без подготовки. [Скорость, память и совместимость](../measurements.md#21-декабря-2026-года--457-двухфазная-фиксация-ltrie).

## Как проверить

Передайте пустой каталог в args[0]. Ожидается вывод «11», в том числе после повторного открытия файла.

~~~csharp
using DBreeze;
using DBreeze.LianaTrie;
using DBreeze.Storage;

string directory = Directory.CreateDirectory(args[0]).FullName;
using var config = new DBreezeConfiguration { DBreezeDataFolderName = directory };
string file = Path.Combine(directory, "10000001");
var key = new byte[] { 1 };

using (var tree = new LTrie(new StorageLayer(file, new TrieSettings(), config)))
{
    tree.Add(key, new byte[] { 11 });
    bool rejected = false;
    try
    {
        tree.ITRCommitFinished();
    }
    catch (InvalidOperationException)
    {
        rejected = true;
    }

    if (!rejected)
        throw new Exception("ITRCommitFinished accepted a draft without prepare.");

    tree.ITRCommit();
    tree.ITRCommitFinished();
}
using (var reopened = new LTrie(new StorageLayer(file, new TrieSettings(), config)))
    Console.WriteLine(reopened.GetKey(key, true, false).GetFullValue(true)[0]);
~~~
