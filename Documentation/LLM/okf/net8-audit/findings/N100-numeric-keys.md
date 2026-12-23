---
type: report
title: "№ 5.10. Различимость и порядок числовых ключей"
description: "Открытый вопрос. Одинаковые байты для соседних чисел и пропуски в диапазонах в 1.138, 1.143 и рабочей .NET 8."
sources:
  - id: smallCoefficient
    resource: "../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L2557"
  - id: digitPowers
    resource: "../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L1404"
  - id: digitAllocations
    resource: "../../../../../../DBreezeRust/.artifacts/net8-decimal-count-20261223/DigitAlloc.cs"
  - id: digitBoundaries
    resource: "../../../../../DBreeze.Net8.Tests/NumericKeyTests.cs#L92"
  - id: checkEveryCoefficient
    resource: "../../../../../../DBreezeRust/.artifacts/net8-decimal-count-20261223/DigitCheck.cs"
  - id: decimalMerge
    resource: "../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L239"
  - id: decimalMergeTest
    resource: "../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L398"
  - id: decimalMergeEvidence
    resource: "../../../../../../DBreezeRust/.artifacts/net8-number-key-path-20261223/PointCost.cs"
  - id: decimalPoint
    resource: "../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L291"
  - id: decimalSuffix
    resource: "../../../../../DBreeze.Net8/LianaTrie/LTrieRootNode.cs#L1338"
  - id: decimalPointTest
    resource: "../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L330"
  - id: decimalPointEvidence
    resource: "../../../../../../DBreezeRust/.artifacts/net8-decimal-point-20261223/DecimalMatrix.cs"
  - id: binaryNumericPoint
    resource: "../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L201"
  - id: binaryNumericPointTest
    resource: "../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L142"
  - id: binaryNumericPointResults
    resource: "../../../../../../DBreezeRust/.artifacts/net8-numeric-point-root-20261223/diff-pinned.tsv"
  - id: pendingNumbers
    resource: "../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L32"
  - id: pendingNumbersSorter
    resource: "../../../../../DBreeze.Net8/Transactions/RandomKeySorter.cs#L187"
  - id: pendingNumbersLegacy
    resource: "../../../../../DBreeze.Net8.Tests/LegacyNumericInsert.cs#L41"
  - id: pendingNumbersTest
    resource: "../../../../../DBreeze.Net8.Tests/LegacyNumericInsertTests.cs#L187"
  - id: pendingNumbersCases
    resource: "../../../../../../DBreezeRust/.artifacts/net8-numeric-batches-20261223/Pending.cs"
  - id: decimalScaleFactors
    resource: "../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L1399"
  - id: decimalScaleBytes
    resource: "../../../../../DBreeze.Net8.Tests/NumericKeyTests.cs#L118"
  - id: conversionTimes
    resource: "../../../../../../DBreezeRust/.artifacts/net8-decimal-powers-20261223/final.tsv"
  - id: digitTransitions
    resource: "../../../../../../DBreezeRust/.artifacts/net8-decimal-powers-20261223/edges-pinned.tsv"
  - id: copyStoredNumericKey
    resource: "../../../../../DBreeze.Net8.Tests/NumericRanges.cs#L48"
  - id: storedNumericRegression
    resource: "../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L374"
  - id: physicalDecimalExchange
    resource: "../../../../../../DBreezeRust/.artifacts/net8-numeric-link-20261223/exchanges/matrix.tsv"
  - id: writerBranches
    resource: "../../../../../DBreeze.Net8.Tests/LegacyNumericInsertTests.cs#L96"
  - id: writerRequests
    resource: "../../../../../../DBreezeRust/.artifacts/net8-decimal-writer-20261222/perf/remote.tsv"
  - id: decimalInsert
    resource: "../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L15"
  - id: decimalInsertHelper
    resource: "../../../../../DBreeze.Net8.Tests/LegacyNumericInsert.cs#L59"
  - id: decimalInsertPath
    resource: "../../../../../DBreeze.Net8/LianaTrie/LTrieRootNode.cs#L1420"
  - id: decimalInsertTests
    resource: "../../../../../DBreeze.Net8.Tests/LegacyNumericInsertTests.cs#L59"
  - id: decimalInsertExchange
    resource: "../../../../../../DBreezeRust/.artifacts/net8-decimal-insert-20261222/cross/matrix.tsv"
  - id: lastDecimalBranch
    resource: "../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L316"
  - id: decimalCuts
    resource: "../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L419"
  - id: decimalLastStreamTest
    resource: "../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L291"
  - id: decimalWholeStream
    resource: "../../../../../../DBreezeRust/.artifacts/net8-decimal-merge-final-20261222/narrow/medians.tsv"
  - id: zeroOrder
    resource: "../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L345"
  - id: firstNode
    resource: "../../../../../DBreeze.Net8/LianaTrie/LTrieRootNode.cs#L1484"
  - id: zeroVisibility
    resource: "../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L243"
  - id: measuredZero
    resource: "../../../../../../DBreezeRust/.artifacts/net8-decimal-zero-order-20261222/exact/medians.tsv"
  - id: decimalPrefix
    resource: "../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L255"
  - id: decimalRoot
    resource: "../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs#L1999"
  - id: decimalBranches
    resource: "../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L192"
  - id: decimalExchange
    resource: "../../../../../../DBreezeRust/.artifacts/net8-decimal-prefixes-20261222/cross/matrix.tsv"
  - id: checkedInsert
    resource: "../../../../../DBreeze.Net8.Tests/LegacyNumericInsert.cs"
  - id: checkedInsertTests
    resource: "../../../../../DBreeze.Net8.Tests/LegacyNumericInsertTests.cs"
  - id: checkedInsertCompatibility
    resource: "../../../../../../DBreezeRust/.artifacts/net8-numeric-insert-20261222/cross/matrix.tsv"
  - id: numericRange
    resource: "../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs"
  - id: numericClient
    resource: "../../../../../DBreeze.Net8.Tests/NumericRanges.cs"
  - id: numericTests
    resource: "../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs"
  - id: writerRead
    resource: "../../../../../DBreeze.Net8/LianaTrie/LTrieWriteCache.cs"
  - id: rangeExchange
    resource: "../../../../../../DBreezeRust/.artifacts/net8-numeric-ranges-20261222/cross/matrix.tsv"
  - id: exactNumericKeys
    resource: "../../../../../DBreeze.Net8.Tests/ExactNumericKeys.cs"
  - id: exactNumericIndexes
    resource: "../../../../../DBreeze.Net8.Tests/ExactNumericIndexes.cs"
  - id: exactNumericTests
    resource: "../../../../../DBreeze.Net8.Tests/ExactNumericTests.cs"
  - id: migrationChecks
    resource: "../../../../../../DBreezeRust/.artifacts/net8-exact-numbers-20261222/migrate1/matrix.tsv"
  - id: exactDecimalTrial
    resource: "../../../../../../DBreezeRust/.artifacts/net8-decimal-exact-20261222/ExactDecimal.cs"
  - id: exactDecimalMatrix
    resource: "../../../../../../DBreezeRust/.artifacts/net8-decimal-exact-20261222/cross2/matrix.tsv"
  - id: numericKeyTests
    resource: "../../../../../DBreeze.Net8.Tests/NumericKeyTests.cs"
  - id: edgeExchange
    resource: "../../../../../../DBreezeRust/.artifacts/net8-number-roundtrip-20261222/cross1.log"
  - id: exactIndex
    resource: "../../../../../../DBreezeRust/.artifacts/net8-verified-placement-20261222/AlternateKeys.cs"
  - id: exactCheck
    resource: "../../../../../../DBreezeRust/.artifacts/net8-verified-placement-20261222/exact1.log"
  - id: thresholds
    resource: "../../../../../../DBreezeRust/tools/oracle/DecimalFields.cs"
  - id: exchange
    resource: "../../../../../../DBreezeRust/.artifacts/net8-wabi-frame-20261222/numeric/round1.log"
  - id: converter
    resource: "../../../../../DBreeze.Net8/Utils/BytesProcessing.cs"
  - id: numeric
    resource: "../../../../../../DBreezeRust/tools/oracle/NumericProbe.cs"
  - id: record
    resource: "../../../../../../DBreezeRust/.artifacts/net8-biser-cursor-20261222/numeric1.log"
---

# № 5.10. Различимость и порядок числовых ключей

**Решение от 23 декабря 2026 года.** № 5.10 согласована с ограничением совместимости. Обычный Insert сохраняет сравнение по историческим байтам. Для добавления без замены доступен InsertNumericIfAbsent. Чтобы одновременно хранить соседние числа, нужен отдельный точный индекс. [Сверка файлов](../acceptance.md#файлы-и-повторное-открытие). Ранние записи ниже отражают состояние на момент соответствующего опыта.

## № 5.10.2. Объединение результатов точного поиска decimal

**Пример.** Если сохранены 3m, 3.0m и 3.00m, [запрос с равными включёнными границами](#-5102-поиск-одного-ненулевого-decimal) возвращает три строки в порядке исходных ключей. Для всех трёх достаточно одной ветви. Раньше даже поиск отсутствующего значения создавал очередь, а первое совпадение требовало ещё и массива для элементов очереди.

**Почему нельзя остановиться на первой ветви.** В историческом индексе 9999999999999960065m встречается с разными показателями. Значение одинаковое, а байты и адреса разные. Приложение вправе получить обе строки и в прямом, и в обратном порядке.

**Решение.** При поиске одного ненулевого decimal числовой диапазон создаёт очередь слияния только при совпадении в нескольких ветвях. [Первый непустой курсор](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L296) остаётся открытым, пока проверяются остальные подходящие показатели. Если найден второй, оба участвуют в прежнем слиянии. Если первый остался единственным, [записи выдаются в порядке самого курсора](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L310). При выходе через First(), исключении и полном чтении [освобождаются открытые курсоры](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L333). Отдельный путь нуля, запросы с разными границами и обычный Select сохраняют прежние правила.

[Досрочный выход и повтор](../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L358) · [Два исторических представления](../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L398) · [Замеры](../measurements.md#23-декабря-2026-года--5102-объединение-результатов-точного-поиска-decimal). Изменение не восстанавливает перезаписанные значения float и double из основной карточки № 5.10.

## № 5.10.2. Поиск одного ненулевого decimal

**Пример.** Цена 100,00 сохранена с двумя десятичными знаками. Аргумент 100m в обычном Select даёт другой ключ. В таблице могут одновременно находиться 100m, 100.0m и 100.00m.

~~~csharp
using DBreeze.Deployment;

using var tx = db.GetTransaction();
foreach (var row in tx.SelectNumericForwardFromTo<decimal, int>(
    "prices", 100m, true, 100m, true))
{
    Console.WriteLine(row.Value);
}
~~~

Для этого запроса подключите [NumericRanges.cs](../../../../../DBreeze.Net8.Tests/NumericRanges.cs) к приложению .NET 8 с соответствующей DLL. Обе границы включены. Совпадающие числа возвращаются в порядке сохранённых байтов, при обратном поиске в обратном порядке. Если нужна конкретная запись, используйте [CopyStoredNumericKey](#-5105-исходный-ключ-выбранной-строки). Метод Single подходит только при гарантии одной записи на число.

**Причина затрат.** В общем случае приходится объединять выборки из разных ветвей, поскольку историческая оценка числа цифр может отнести равные значения к соседним показателям. Для каждого показателя проверялся диапазон от нижней до верхней границы, включая пустые ветви. Для равных аргументов у ключей в каждой подходящей ветви одна значащая часть. Только два последних байта содержат меняющиеся данные о масштабе и числе цифр.

**Изменение.** При равных ненулевых границах decimal числовой запрос в подтверждённом дереве пропускает пустые ветви и использует общий путь к разным представлениям числа. [Проверка первого байта](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L253) исключает отсутствующие показатели. Для каждого оставшегося диапазона [обход](../../../../../DBreeze.Net8/LianaTrie/LTrieRootNode.cs#L1338) использует неизменяемые узлы корня чтения. Если ветвь заканчивается раньше, у неё возможна единственная строка. Движок проверяет полный ключ по обеим границам. Если ветвь продолжается, сначала собираются адреса подходящих записей в порядке последних двух байтов. В обратном направлении меняется порядок адресов. При выдаче читаются ключ и, если приложение отключило отложенную загрузку, значение. Объединение разных показателей и проверка размера ключа сохранены.

**Границы.** Для рабочего дерева писателя, отсутствующего кеша узлов или структуры, требующей обхода ключей переменной длины, остаётся [общий обход](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L294). Нулевые, широкие и исключающие одну из равных границ запросы сохраняют прежние правила. Обычный Select по байтам не менялся. Файлы с данными, записанными 1.138 и 1.143, можно читать этим способом после обновления DLL. Старые DLL не реализуют числовой диапазон.

[Регрессии по всем масштабам](../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L330) · [Сопоставление с полным обходом](../../../../../../DBreezeRust/.artifacts/net8-decimal-point-20261223/DecimalMatrix.cs) · [Удаление части представлений](../../../../../../DBreezeRust/.artifacts/net8-decimal-point-20261223/Scales.cs) · [Замеры](../measurements.md#23-декабря-2026-года--5102-поиск-одного-ненулевого-decimal)

## № 5.10.2. Точечный поиск float и double

**Случай.** Записано число 1,5. У ближайших соседей double и float тот же физический ключ, что у самого числа. Обычный Select находит строку и по соседу. Если приложение выбирает запись для обновления по прочитанному числу, оно может задать включительный числовой диапазон с равными границами. Прежняя реализация давала правильный результат, но дважды кодировала одну границу и создавала обход дерева.

~~~csharp
using DBreeze.Deployment;

using var tx = db.GetTransaction();
tx.SynchronizeTables("prices");
const double price = 1.5d;
var selected = tx.SelectNumericForwardFromTo<double, int>(
    "prices", price, true, price, true).SingleOrDefault();
if (selected != null)
{
    tx.Insert("prices", selected.CopyStoredNumericKey(), 83);
    tx.Commit();
}
~~~

Если в исходном приложении допустимы только числа, которые сохраняются точно, применяйте [условную вставку](#-5103-вставка-без-округления-и-замены-ключа) ко всем новым ключам. Пример меняет строку по текущему прочитанному числу. По нему нельзя установить, какое из соседних значений было аргументом последней записи.

**Алгоритм.** При равных границах [кодирование выполняется один раз](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L116). Пустые интервалы отсеиваются как прежде. При одинаковых байтах границ SelectNumericForwardFromTo и SelectNumericBackwardFromTo для float и double выполняют один поиск по ключу и проверяют сохранённое число по обеим исходным границам. [Поиск в том же корне](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L122) учитывает asReadVisibilityScope и отложенное чтение. Если у писателя нет неподтверждённых изменений, возможен поиск в кеше подтверждённых узлов. Операция сохраняет правила отложенного чтения для писателя. Открытый интервал от Math.BitDecrement(1.5d) до Math.BitIncrement(1.5d) включает 1.5d. Точный запрос только по верхнему соседу строку не выдаёт. Для разных физических границ остаётся обход. У decimal одному числу могут соответствовать несколько физических записей, для них этот приём не применяется.

**Проверки.** [Регрессии с обновлением, удалением и откатом](../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L142) · [Сравнение с полным обходом](../../../../../../DBreezeRust/.artifacts/net8-numeric-point-root-20261223/Diff.cs) · [Границы и выделения](../measurements.md#23-декабря-2026-года--5102-точечный-поиск-float-и-double)

## № 5.10.6. Очередь перед условной вставкой числа

**Случай.** В пустой таблице отложено удаление числа 1d. Условная вставка возвращала Inserted. До Commit в таблице была строка 1 → 92, после Commit и повторного открытия строк не было.

~~~csharp
tx.RemoveRandomKeySorter("orders", 1d);
var result = tx.InsertNumericIfAbsent("orders", 1d, 92);
tx.Commit();
// Теперь result == NumericInsertResult.Inserted, в таблице 1 → 92.
~~~

В другом случае в очередь помещали 1.00m → 71. Вызов с 1m → 92 принимал решение по пустому дереву. После Commit в таблице оказывались два равных числа с разными байтами.

~~~csharp
tx.InsertRandomKeySorter("prices", 1.00m, 71);
var again = tx.InsertNumericIfAbsent("prices", 1m, 92);
tx.Commit();
// Теперь again == NumericInsertResult.Exists, в таблице одна строка 1.00m → 71.
~~~

**Причина.** При проверке ключа были видны только изменения в дереве писателя. Более раннее изменение из RandomKeySorter выполнялось позже, при Commit. У decimal сравнение только по байтам не находит другие масштабы и знаки нуля. По одному значению из очереди нельзя отличить удаление от записи null.

**Порядок операций.** Перед проверкой наличия InsertNumericIfAbsent применяет накопленные операции RandomKeySorter по указанной таблице в текущей транзакции. [Получив таблицу писателя](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L32), движок использует исходную очередь владельца. Он применяет последнюю операцию для каждого ключа по обычным правилам Flush этой таблицы, затем проверяет число в обновлённом дереве. [Пустая очередь](../../../../../DBreeze.Net8/Transactions/RandomKeySorter.cs#L187) не требует создания словаря. Для неточного float или double результат InexactKey оставляет очередь нетронутой. До Commit изменения можно откатить.

| До условной вставки | Результат | После Commit без дальнейших правок |
|---|---|---|
| Вставка того же числа в очереди | Exists | Сохраняется значение из очереди, в том числе null |
| Удаление единственной строки с этим числом | Inserted | Сохраняется новое значение |
| Отложенная вставка другого ключа этой таблицы | По состоянию обновлённой таблицы | Обе операции выполнены |
| Записи другой таблицы | Без влияния | Другая очередь обрабатывается при явном Flush или Commit |

**Когда учитывать изменение.** После условной вставки обычное чтение в режиме писателя уже видит применённую порцию этой таблицы, даже при результате Exists. Обработка большой порции или ошибка записи могут произойти раньше Commit. Операции, добавленные позже, по-прежнему могут заменить или удалить строку. Для больших пакетов группируйте записи. Обычный Insert не применяет очередь автоматически.

**Обновление.** Используйте соответствующую DBreeze.Net8 и пересоберите приложение с [LegacyNumericInsert.cs](../../../../../DBreeze.Net8.Tests/LegacyNumericInsert.cs#L27). При наличии нового метода помощник выбирает его один раз. Для старых DLL условная запись float и double выполняется через Flush указанной таблицы и Insert с запретом замены. Предыдущая рабочая DLL умеет записывать decimal и нуждается в том же предварительном Flush. В этих вариантах оставляйте исходное поле RandomKeySorter. При отсутствующей или чужой очереди помощник прекращает вызов. В 1.138 и 1.143 InsertNumericIfAbsent для decimal по-прежнему недоступен. Полный порядок встроенных числовых ключей и их точность остаются вопросом № 5.10.

[Регрессии](../../../../../DBreeze.Net8.Tests/LegacyNumericInsertTests.cs#L187) · [Прежняя рабочая сборка](../../../../../../DBreezeRust/.artifacts/net8-numeric-batches-20261223/prior-archive.tsv) · [Новая сборка](../../../../../../DBreezeRust/.artifacts/net8-numeric-batches-20261223/latest-pinned.tsv) · [Сравнение и методика](../measurements.md#23-декабря-2026-года--5106-очередь-перед-условной-вставкой-числа)

## № 5.10. Коэффициенты decimal до 32 бит

**Пример.** У 1234.56m целый коэффициент 123456 и масштаб 2. У −1234.56m тот же коэффициент. Для обоих раньше приходилось переводить коэффициент в double и вычислять десятичный логарифм. Преобразование выполняется и при вставке, и при поиске по числовому ключу.

**Изменение.** При записи decimal с коэффициентом до 32 бит включительно DBreeze.Net8 вычисляет число цифр целочисленно. [Проверка двух старших слов](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L2577) отделяет этот случай от больших значений. [Подсчёт](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L2557) использует длину двоичной записи и одно сравнение с соответствующей степенью десяти. Для длины k от 1 до 32 индекс floor(k × 1233 / 4096) равен floor(log10(2ᵏ)). Для 123456 длина равна 17, индекс равен 5. Сравнение с 100000 даёт шесть цифр. Для нулевого коэффициента получается ноль цифр. Знак и масштаб по-прежнему кодируются отдельно.

**Память.** [Десять степеней](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L1404) хранятся в одном статическом массиве UInt32, 40 байт данных без учёта заголовка. В пробной реализации локальный литерал ReadOnlySpan при включённой многоуровневой компиляции приводил к выделению 64 Б на вызов до оптимизации. [Прямое измерение](../../../../../../DBreezeRust/.artifacts/net8-decimal-count-20261223/DigitAlloc.cs) показало 0 Б за вызов в окончательной версии после инициализации при обеих настройках.

**Совместимость.** [Стенд](../../../../../../DBreezeRust/.artifacts/net8-decimal-count-20261223/DigitCheck.cs) сверил подсчёт для каждого из 4 294 967 296 коэффициентов UInt32 с исторической формулой на .NET 8 Windows AMD64. [Итог](../../../../../../DBreezeRust/.artifacts/net8-decimal-count-20261223/digits.log) содержит количество значений каждой длины. Эта проверка касается поля числа цифр. Байты и чтение файлов проверены независимо на выбранных наборах.

Для больших коэффициентов остался [Math.Log10](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L2579). Например, у 999999999999998m в историческом ключе закодировано 16 цифр, хотя десятичная запись содержит 15. Изменение такого ключа нарушило бы поиск по сохранённым байтам. Ускорение не разделяет соседние float и double, записанные в один ключ. Основной вопрос № 5.10 остаётся открытым.

[Границы в регрессионных тестах](../../../../../DBreeze.Net8.Tests/NumericKeyTests.cs#L92) · [Обмен файлами](../../../../../../DBreezeRust/.artifacts/net8-decimal-count-20261223/small-cross/matrix.tsv) · [Замеры](../measurements.md#23-декабря-2026-года--510-коэффициенты-decimal-до-32-бит).

## № 5.10. Множители при записи и чтении decimal

**Наблюдение.** В [замерах № 4.29.20](../measurements.md#23-декабря-2026-года--42920-ресурсы-и-очередь-при-запуске-openpinned) вставка decimal в MEMORY заняла на 1,87% больше времени по медиане 40 пар. На отдельном стенде с более длинным прогревом за 16 пар получилось −0,01% для вставки и +0,19% для кодирования. Причина прежнего расхождения остаётся неизвестной.

**Изменение.** Для коэффициента с числом цифр от 0 до 27 прежний код каждый раз вычислял степень десятки и переводил double в decimal. В [DecimalScale](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L1399) те же выражения вычисляются однократно при инициализации вложенного типа. [Чтение](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L1435) делит на готовый множитель, [запись](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L2588) умножает на него. Для коэффициентов длиной 28 и 29 цифр сохранены отдельные правила. Массив содержит 448 байт данных на тип без учёта заголовка массива.

**Почему сохранён Log10.** В 1.138 при переходе от 999999999999997 к 999999999999998 поле числа цифр меняется с 15 на 16. Точный целочисленный расчёт дал бы для второго числа другие байты. Поиск по вновь вычисленному ключу мог пропустить старую строку. [Условие](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L2579) и способ получения множителей сохранены. Различия в порядке численно равных ключей с разными масштабами по-прежнему относятся к открытому № 5.10.

**Проверка.** [Постоянный тест](../../../../../DBreeze.Net8.Tests/NumericKeyTests.cs#L118) сверяет эталонные байты единицы и нуля для обоих знаков и всех масштабов. В четырёх сборках совпали 105 162 представления и ещё 5 046 вариантов около переходов числа цифр. Для шести цифр парное изменение времени кодирования составило -41,29%, чтения из байтов -54,81%. Для MEMORY Insert получили -9,88% без многоуровневой компиляции и -4,20% с ней. Медианы выделений на операцию совпали с № 4.29.20 во всех трёх сериях. [Методика, файлы и результаты](../measurements.md#23-декабря-2026-года--510-множители-при-записи-и-чтении-decimal).

## № 5.10.5. Исходный ключ выбранной строки

**Случай.** В prices есть две записи со значениями 71 и 92. [Ключ 0.40.0](../../../../../../DBreezeRust/tools/oracle/DecimalFields.cs#L45) первой строки внесён как массив F1033B2E3C9FD07C9B18D9E1000014. Вторую записали по числу 9999999999999960065m. Обход возвращает это число в обеих строках. Если выбрать первую и вызвать RemoveKey по row.Key, удаляется вторая запись. При обновлении таким же способом меняется значение 92. Если второй записи нет, Insert по числу создаёт её рядом с первой.

**Причина.** При чтении decimal из ключа восстанавливаются число и масштаб. При кодировании заново вычисляется количество цифр. Исторический порог Log10 может отличаться. После декодирования у приложения нет способа вывести конкретный старый ключ только из числа. Исходные байты уже находятся в [прочитанной строке](../../../../../DBreeze/DataTypes/Row.cs#L74).

**Применение.** Включите [NumericRanges.cs](../../../../../DBreeze.Net8.Tests/NumericRanges.cs#L48) в проект .NET 8 и импортируйте DBreeze.Deployment. Метод row.CopyStoredNumericKey() возвращает отдельный массив с исходным ключом выбранной строки для чтения, изменения или удаления по байтам. Используйте те же таблицу и транзакцию. Перед выборкой для изменения зарезервируйте таблицу. Копия ключа не фиксирует версию значения.

~~~csharp
const decimal n = 9999999999999960065m;
using var tx = db.GetTransaction();
tx.SynchronizeTables("prices");
var selected = tx.SelectNumericForwardFromTo<decimal, int>("prices", n, true, n, true)
    .Single(r => r.Value == 71);
byte[] stored = selected.CopyStoredNumericKey();
tx.Insert("prices", stored, 83);
tx.Commit();
~~~

Для удаления этой строки используйте tx.RemoveKey("prices", stored) вместо Insert. Обход закончен до изменения дерева. Выбор по значению 71 в примере однозначен. Приложение задаёт свой критерий выбора записи. Для обычного значения достаточно row.Value.

**Границы.** Поддерживаются однородные таблицы встроенных decimal, float и double. Запрос отсутствующей строки даёт InvalidOperationException, неверной длины ключа — InvalidDataException. В 1.138 и 1.143 нет требуемого внутреннего свойства, вызов на существующей строке даёт MissingMethodException. Сохранённые файлы доступны старым версиям. Сами Insert, RemoveKey и Select по числу сохраняют прежнюю семантику. Копия не восстанавливает разные исходные числа, когда два аргумента float или double уже записаны одними байтами.

**Проверка.** Три DLL воспроизвели исходное поведение в 96 случаях, включая прямой и обратный обход, MEMORY и DISK, одну и две строки, оба режима загрузки значения, изменение и удаление. Повтор с новой функцией на обеих совместимых сборках дал 64 корректных исхода. В 16 цепочках после повторного открытия выбранная строка менялась с 71 на 83 и удалялась. Соседняя оставалась равна 92. Отдельно проверены откат, видимость и независимость скопированного массива. [Стенд масштабов](../../../../../../DBreezeRust/.artifacts/net8-numeric-link-20261223/Scales.cs) с помощью каждой DLL записал по 116 вариантов трёх значений (−1, 0, 1) для всех 29 масштабов, включая оба знака нуля. Результат 3 712 побайтовых сравнений совпал с исходными ключами. [Стенд](../../../../../../DBreezeRust/.artifacts/net8-numeric-link-20261223/Identity.cs) · [Обмен](../../../../../../DBreezeRust/.artifacts/net8-numeric-link-20261223/exchanges/matrix.tsv) · [Замеры](../measurements.md#23-декабря-2026-года--5105-исходный-ключ-выбранной-строки)

## № 5.10.4. Одно чтение ключа decimal

Если в таблице есть 1000.01m, метод InsertNumericIfAbsent для 1000.010m возвращает Exists. Раньше точечный поиск считывал сохранённый ключ и отбрасывал его из-за отличия масштаба. Проверка числового префикса снова проходила тот же путь и читала тот же ключ.

Теперь [MatchWriterPrefix](../../../../../DBreeze.Net8/LianaTrie/LTrieRootNode.cs#L1420) на пути к сжатому листу сразу сопоставляет первые 109 бит. Лист содержит единственный возможный ключ. Объект строки здесь не нужен. При смене ветви метод сначала сохраняет изменённые узлы писателя. При неоднозначном префиксе остаётся проверка точного ключа и при необходимости ограниченный обход. Пустая ветвь после удаления по-прежнему не считается строкой. Ноль проверяется отдельно.

При 12 288 повторах с другим масштабом в таблице из 4 096 строк RemoteInstance получил 12 393 запроса вместо 24 681. Для точных совпадений осталось 12 393. Те же 105 дополнительных запросов в этом опыте есть и при точном совпадении. С одной строкой число запросов на повторы с другим масштабом упало с 24 576 до 12 288. Измерялся локальный обработчик. Задержка реальной сети зависит от транспорта.

[Ветви, Commit и Rollback](../../../../../DBreeze.Net8.Tests/LegacyNumericInsertTests.cs#L96) · [Счётчик запросов](../../../../../../DBreezeRust/.artifacts/net8-decimal-writer-20261222/Remote.cs) · [Время и выделения](../measurements.md#22-декабря-2026-года--5104-одно-чтение-ключа-decimal)

## № 5.10.4. Вставка численно равных decimal

**Причина.** Старый ключ из 15 байт сохраняет масштаб. У 1m и 1.0m различаются метаданные в конце. У нуля также сохраняется знак. В 1.138, 1.143 и сборке № 4.29.15 обычная вставка с dontUpdateIfExists сохранила четыре записи для двух числовых значений. Это позволяет прежним приложениям независимо читать каждое представление. Изменять это правило у существующего API нельзя без пересмотра совместимости.

**Когда нужна одна строка на число.** Подключите [LegacyNumericInsert.cs](../../../../../DBreeze.Net8.Tests/LegacyNumericInsert.cs) к проекту .NET 8 и используйте в одной таблице только ключи decimal. Для decimal нужны обновлённый LegacyNumericInsert.cs и соответствующая DLL. Обычные Insert и Select сохраняют сравнение по байтам. Уже записанные дубликаты остаются на месте. При сочетании нового исходника и старой DLL вызов для decimal завершается MissingMethodException до изменения таблицы.

~~~csharp
using DBreeze.Deployment;

using var tx = db.GetTransaction();
var first = tx.InsertNumericIfAbsent("prices", 1.00m, 71);
var again = tx.InsertNumericIfAbsent("prices", 1m, 92);
tx.Commit();
// В изначально пустой таблице first == Inserted, again == Exists.
// Исходный ключ 1.00m и значение 71 сохранены.
~~~

После получения права записи [метод транзакции](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L15) ищет в текущем дереве писателя, включая его неподтверждённые записи. Он проверяет заголовки всех 58 представлений нуля. Для ненулевого числа масштаб и число цифр занимают последние 11 бит. В пределах одного показателя первые 109 бит определяют числовое значение. [Поиск в дереве](../../../../../DBreeze.Net8/LianaTrie/LTrieRootNode.cs#L1420) различает пустой путь, единственный ключ и ветвь с несколькими возможными вариантами. Для последней нужно убедиться в наличии строки, поскольку узел после удаления ещё может быть пустым. Исторический Log10 на границе степени десяти может завысить число цифр на единицу. Для соседних показателей проверяется возможность представить ровно тот же коэффициент после пересчёта.

Если приложению нужен прежний ключ независимо от масштаба, используйте SelectNumericForwardFromTo с одинаковыми включёнными концами. Обычный Select по 1m может не найти 1.00m. Для отложенных записей см. [№ 5.10.6](#-5106-очередь-перед-условной-вставкой-числа). Смешанные типы в одной таблице и автоматическое устранение старых дублей в этот контракт не входят. Для новых индексов см. [отдельное представление](#-510-точные-индексы-и-проверка-переноса).

[Тесты](../../../../../DBreeze.Net8.Tests/LegacyNumericInsertTests.cs#L59) · [Обмен файлами](../../../../../../DBreezeRust/.artifacts/net8-decimal-insert-20261222/cross/matrix.tsv) · [Стоимость проверки](../measurements.md#22-декабря-2026-года--5104-вставка-численно-равных-decimal).

## № 5.10.3. Вставка без округления и замены ключа

**Когда применять.** Для существующих таблиц с ключами float или double метод InsertNumericIfAbsent проверяет точность числа до обращения к таблице и добавляет строку только на свободное место. Подключите [LegacyNumericInsert.cs](../../../../../DBreeze.Net8.Tests/LegacyNumericInsert.cs) в проект приложения .NET 8 и импортируйте DBreeze.Deployment. Пример показывает три результата на новой таблице.

~~~csharp
using DBreeze.Deployment;

using var tx = db.GetTransaction();
var first = tx.InsertNumericIfAbsent("prices", 1d, 6);
var second = tx.InsertNumericIfAbsent("prices", Math.BitIncrement(1d), 7);
var third = tx.InsertNumericIfAbsent("prices", 1d, 8);
tx.Commit();
// Для изначально пустой таблицы результаты по порядку
// Inserted, InexactKey, Exists. Сохранено 1 → 6.
~~~

| Результат | Что произошло |
|---|---|
| NumericInsertResult.Inserted | Движок добавил строку в текущую транзакцию. Для сохранения нужен Commit |
| NumericInsertResult.InexactKey | Прежний формат не даёт прочитать исходное число точно во всех трёх версиях. Таблица не открывается и не создаётся |
| NumericInsertResult.Exists | Эти байты уже заняты. Значение осталось прежним, включая null и пустой массив |

**Почему недостаточно одного dontUpdateIfExists.** У 1d и Math.BitIncrement(1d) один ключ. Если первым пришло второе число со значением 7, запрет обновления оставляет после повторного открытия строку 1 → 7. Обратный порядок вставки даёт 1 → 6. В 1.138, 1.143 и рабочей DLL это воспроизводится для обоих типов как в одной транзакции до Commit, так и с промежуточным Commit.

[Проверка точности](../../../../../DBreeze.Net8.Tests/LegacyNumericInsert.cs#L74) один раз получает байты штатного преобразователя и сравнивает прочитанное число с исходным. Сами крайние double тоже возвращают InexactKey, поскольку 1.138 и 1.143 читают их как бесконечность. Плюс и минус ноль равны. NaN и бесконечности по-прежнему вызывают исключение преобразователя. Для прошедшего проверку ключа используется [вставка без замены в дереве писателя](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L25). Прежние DLL используют [Insert с dontUpdateIfExists](../../../../../DBreeze.Net8/Transactions/Transaction.cs#L1358). Проверка занятости и вставка выполняются в одной операции писателя без отдельного Select.

**Ограничения.** Обычный Insert сохраняет прежнюю семантику замены. По байтам старой строки нельзя отличить точное число от округлённого соседа. Используйте один тип ключа в таблице и один способ записи у всех писателей. Метод предназначен для непосредственной вставки в Transaction. Порядок применения операций RandomKeySorter описан в [№ 5.10.6](#-5106-очередь-перед-условной-вставкой-числа). Чтение, удаление, обновление и порядок обхода сохраняют свои правила. Уточняйте результат вызова до Commit. Не заменяйте отказ обычной вставкой. Если приложение обязано принять оба соседних числа, используйте [отдельный точный индекс](#-510-точные-индексы-и-проверка-переноса). Для существующих диапазонов есть [числовой обход](#-5102-числовые-диапазоны-в-существующих-таблицах). Общий вопрос № 5.10 остаётся открытым.

**Стоимость.** В рабочей DLL [преобразование ключа](../../../../../DBreeze.Net8/DataTypes/DataTypesConvertor.cs#L231) и [декодирование](../../../../../DBreeze.Net8/DataTypes/DataTypesConvertor.cs#L327) для float, double и decimal обращаются к прежним функциям напрямую. В Release для этих типов исчезают упаковка числа и поиск делегата по типу. Обычные Insert и Select не вызывают проверку точности.

[Регрессии](../../../../../DBreeze.Net8.Tests/LegacyNumericInsertTests.cs#L14) · [Порядок записи](../../../../../../DBreezeRust/.artifacts/net8-numeric-insert-20261222/Probe.cs) · [Обмен файлами](../../../../../../DBreezeRust/.artifacts/net8-numeric-insert-20261222/cross/matrix.tsv) · [Измерения](../measurements.md#22-декабря-2026-года--5103-вставка-без-округления-и-замены-ключа).

## № 5.10.2. Числовые диапазоны в существующих таблицах

**Когда применять.** Если в обычной таблице с ключами double есть 0, 0,5 и 1, отбор по байтам от 0 до 1 пропускает 0,5. Открывать таблицу для перезаписи не требуется. Подключите [NumericRanges.cs](../../../../../DBreeze.Net8.Tests/NumericRanges.cs) в проект приложения с исправленной DBreeze.Net8. Таблица должна содержать один встроенный тип ключа без дополнительных префиксов и суффиксов.

~~~csharp
using DBreeze.Deployment;

using var tx = db.GetTransaction();
foreach (var row in tx.SelectNumericForwardFromTo<double, int>(
    "prices", 0d, true, 1d, true))
    Console.WriteLine($"{row.Key} = {row.Value}");
~~~

Этот вызов вернёт все три строки в числовом порядке. Для обратного направления используйте tx.SelectNumericBackwardFromTo<double, int>("prices", 1d, true, 0d, true). Флаг после каждой границы определяет её включение. Переставленные границы дают пустой результат. Для decimal диапазон от 1m до 1m с обеими границами включает строки 1m, 1.0m и 1.00m, если все они записаны. Равные ключи идут в порядке байтов, при обратном запросе в обратном порядке. Метод не объединяет строки. При необходимости сохранить масштаб исходного числа используйте row.Key.

**Семантика.** Сравнение идёт по числам, которые читаются из сохранённых ключей. Если из-за округления вторая запись уже заменила первую, прежнее значение вернуть таким способом нельзя. Обычный SelectForwardFromTo сохраняет порядок байтов. Например, сохранённый ключ 1d не попадёт в диапазон с нижней границей Math.BitIncrement(1d), даже если точечный поиск по ней находит 1d. Числа NaN и бесконечности как границы отклоняются тем же преобразователем, что при записи. Новые методы поддерживают обычные таблицы Transaction. Для NestedTable, межтабличного обхода, составных ключей и индексов ExactNumericKeys они не предназначены.

**Чтение.** В [начале перечисления](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L100) запрашивается один корень с тем же asReadVisibilityScope, который запрашивает обычный обход. Это сохраняет выбор между текущими правками писателя и видимостью до них. Действуют обычные ограничения времени жизни транзакции и отложенного чтения. Во время перечисления не меняйте саму таблицу. Метод не создаёт независимую копию данных.

- В float и double ноль лежит между положительными дробями и единицей. Отрицательную и положительную части читаем отдельно. Если ноль входит в диапазон, запрашиваем его по ключу и пропускаем его физическую позицию в положительной части. Значение границы при кодировании может округлиться в любую сторону, поэтому проверяем декодированное число.
- В decimal первый байт хранит знак и разность количества цифр и масштаба. Внутри одного такого участка порядок чисел монотонен. В разных участках он может нарушаться из-за исторического вычисления числа цифр через Log10. Для каждого участка [вычисляем физические границы](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L416) целочисленной арифметикой. Если r обозначает хранимую разность, M обозначает 96-битный коэффициент, а d последнюю цифру, модуль числа равен (10M + d) × 10^(r−29). Служебные биты масштаба включены в границу целиком. При одном лишь нуле в участке достаточно точечного поиска.
- [Объединение](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L235) держит текущую строку каждого непустого участка в очереди. Максимум 116 сочетаний знака и разности от −28 до 29. Курсоры освобождаются и при досрочном завершении обхода. Для короткой таблицы накладные расходы нескольких поисков могут превысить пользу. Сортировать всю таблицу в памяти не требуется.

**Совместимость.** Расширения доступны в приложении через подключаемый исходник. Он привязывает внутренний метод DLL по имени один раз на пару типов. При вызове со старой DLL возникает MissingMethodException. Проверена обычная сборка Windows AMD64, без NativeAOT и удаления неиспользуемого кода. Открытие и обычные методы со старыми версиями сохраняют исходную семантику. Ни типы в файле, ни публичные сигнатуры DLL не изменены.

### № 5.10.2. Последняя ветвь диапазона decimal

Для проверки замедления в запросе от 0,5 до 2112/4096 выбраны 65 строк с шагом 1/4096. В старом цикле при любой длине очереди каждая следующая строка возвращалась в очередь с приоритетом. В очередь попадают только фактически непустые ветви. Когда после извлечения очередной строки очередь пуста, её обход остаётся единственным. Другие ветви уже исчерпаны. [Теперь цикл](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L316) читает остаток этого обхода напрямую. Проверка [длины ключа](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L365) сохранена и на последней ветви. Порядок равных значений в ней определяется теми же байтами, что и ранее.

**Вычисление границ.** По мере роста хранимого порядка верхняя граница коэффициента может только уменьшаться. Если до первого ненулевого коэффициента она уже не доходит и нулей в оставшихся ветвях нет, дальнейший перебор избыточен. При разрешённом нуле его возможные масштабы проходят проверку до конца. В [вычислении границы](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L419) предельный множимый коэффициент для каждого сдвига рассчитан один раз. Дополнительная статическая таблица содержит 30 значений UInt128, 480 Б полезных данных без заголовка массива. Эти затраты при первой инициализации не входят в замеры после прогрева.

**Срок жизни обходов.** Во время MoveNext и выдачи строки текущий обход хранится в одном поле. Остальными активными обходами владеет очередь. Исчерпанный обход освобождается сразу, при досрочном выходе или исключении блок finally освобождает текущий и оставшиеся в очереди. В [первом варианте](../../../../../../DBreezeRust/.artifacts/net8-decimal-merge-tail-20261222/ranges-bounds.txt) перечислитель удерживал отдельное поле для последней ветви и список всех обходов. В [итоговом варианте](../../../../../../DBreezeRust/.artifacts/net8-decimal-merge-final-20261222/ranges-bounds.txt) такого списка нет.

**Проверка работы алгоритма.** [Две отдельные диагностические сборки](../../../../../../DBreezeRust/.artifacts/net8-decimal-merge-final-20261222/steps.ps1) считают проверенные порядки, вызовы Cut, открытия диапазонов и добавления в очередь. Числа ниже относятся к [базе из 8 192 строк](../../../../../../DBreezeRust/.artifacts/net8-decimal-merge-final-20261222/Counts.cs). Для замеров времени использованы обычные DLL без счётчиков.

| Запрос | Направление | Вызовы Cut до и после | Открыто диапазонов | Добавлений в очередь до и после |
|---|---|---:|---:|---:|
| 65 строк от 0,5 | Оба | 116 → 62 | 3 | 65 → 1 |
| 65 строк от нуля | Прямое | 4 → 4 | 4 | 65 → 42 |
| 65 строк от нуля | Обратное | 4 → 4 | 4 | 65 → 65 |
| 8 192 строки | Прямое | 9 → 9 | 9 | 8 192 → 4 507 |
| 8 192 строки | Обратное | 9 → 9 | 9 | 8 192 → 8 192 |

Счётчики объясняют разницу в объёме работы нового и прежнего алгоритмов. Они не доказывают, что именно очередь была причиной ранее зафиксированной разницы времени между двумя старыми DLL. [Результаты до](../../../../../../DBreezeRust/.artifacts/net8-decimal-merge-final-20261222/cost-before/results.txt) · [После](../../../../../../DBreezeRust/.artifacts/net8-decimal-merge-final-20261222/cost-after/results.txt).

**Границы и совместимость.** [Проверка BigInteger](../../../../../../DBreezeRust/.artifacts/net8-decimal-merge-final-20261222/Bounds.cs) сопоставляет вычисление границ в каждой из двух DLL с целочисленным делением. В проверку входят 174 коэффициента, 29 масштабов, 58 порядков и оба вида границы. Итого 585 336 сравнений на DLL. [Регрессионные тесты](../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L291) проверяют выход при наличии других ветвей и внутри последнего обхода, повторное перечисление, равные числа с разными масштабами, обратный порядок и ошибку длины ключа при чтении второй строки. Формат ключа и поведение обычных диапазонов по байтам не менялись. [Время и выделения](../measurements.md#22-декабря-2026-года--5102-последняя-ветвь-диапазона-decimal).

### № 5.10.2. Точный поиск нуля в диапазоне decimal

Если нужны все сохранённые представления нуля, запросите включительный диапазон от 0m до 0m. У обычного Select по ключу остаётся одно точное байтовое представление. Для исключённой границы результат пуст.

**Причина дополнительных затрат.** Предыдущая оптимизация каждый раз загружала дочерние ветви в отдельный узел. Следом точечный поиск шёл от своего корня. Если в таблице были все 58 представлений нуля, первый шаг ничего не отсеивал и добавлял 2 976 Б на запрос. В этом случае очередь с приоритетом ещё и упорядочивала численно равные ключи.

**Что изменилось.** [Проверка первого байта](../../../../../DBreeze.Net8/LianaTrie/LTrieRootNode.cs#L1484) использует тот же узел, с которого начнётся точечный поиск. Писатель сначала [сохраняет ожидающие правки узлов](../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs#L1999). При чтении подтверждённых данных локальный движок берёт неизменяемый узел своей версии. Без такого кеша используется карта узлов выбранного корня. При первой загрузке узел попадает в карту после успешного чтения. Отдельных данных о присутствии нулей в таблице нет.

[Для включительного диапазона из одного нуля](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L345) порядок уже известен. Сначала идёт отрицательный знак с масштабом от 0 до 28, затем положительный от 28 до 0. При обратном обходе обе части идут в обратном порядке. До выдачи первой строки запрос собирает найденные ссылки. Значение читается согласно ValuesLazyLoadingIsOn. Общий первый байт у дроби и нуля возможен, поэтому остаётся сравнение всего ключа. Для интервалов, где возможны и другие числа, сохраняется слияние отсортированных ветвей.

[Регрессионные тесты](../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L243) проверяют дроби ±0,5 без нуля, четыре разных нуля до фиксации, выбор по адресу, исключённые границы и удаление с откатом. Проверены оба режима загрузки на MEMORY и DISK. Отдельно проверены все 58 ключей в прямом и обратном порядке. Обычные Insert, Select и формат файлов остались прежними.

Число вызовов локального обработчика RemoteInstance при **повторном** чтении после отката, включая значения, совпало для обоих направлений. В таблице из четырёх строк ключи равны −1, 0, 0,125 и 1. Первый запрос после открытия базы включает загрузку. Например, для 58 представлений первый проход писателя потребовал 117 обращений, следующий 116. Время сети здесь не моделировалось.

| Запрос | Предыдущая DLL | Текущая DLL |
|---|---:|---:|
| От 0 до 1, текущие данные | 11 | 10 |
| От 0 до 1, подтверждённые данные | 14 | 13 |
| Ровно ноль, 58 представлений | 117 | 116 |
| От −1 до 1, пустая таблица | 1 | 0 |

[Замеры](../measurements.md#22-декабря-2026-года--5102-точный-поиск-нуля-в-диапазоне-decimal) · [Сценарий](../../../../../../DBreezeRust/.artifacts/net8-decimal-zero-order-20261222/Remote.cs) · [До](../../../../../../DBreezeRust/.artifacts/net8-decimal-zero-order-20261222/prior-remote.tsv) · [После](../../../../../../DBreezeRust/.artifacts/net8-decimal-zero-order-20261222/ranges-remote.tsv). Следующий раздел описывает предыдущую реализацию.

### № 5.10.2. Диапазон decimal с границей у нуля

**Причина.** Ноль с двумя знаками и 29 масштабами даёт 58 разных ключей. Положительные и отрицательные дроби могут располагаться между ними. Для диапазона, который пересекает ноль или касается его, движок раньше открывал множество отдельных обходов и выполнял точечные чтения даже при отсутствии таких ключей. Пустая таблица в проверке RemoteInstance после прогрева требовала 62 обращения за запрос.

**Изменение в .NET 8.** При начале перечисления [NumericRanges](../../../../../DBreeze.Net8/Transactions/Transaction.NumericRanges.cs#L255) читает [дочерние ветви корня](../../../../../DBreeze.Net8/LianaTrie/LianaTrie.cs#L1999) один раз. Для писателя перед чтением сохраняются накопленные изменения узлов, как в обычном диапазоне. Для чтения с заданной видимостью используется соответствующий корень. Если нет ветви с нужным первым байтом, запрос не создаёт для неё границы и перечислитель. В этой версии отдельный узел для проверки ветвей создавался заново при каждом запросе. Для границ строго одного знака предварительного чтения нет.

Для проверки в таблицу внесены −1, 0, 0,125 и 1. В ожидаемом ответе от 0 до 1 три строки. После изменения и отката выполнен повторный запрос. Числа ниже показывают вызовы локального обработчика RemoteInstance, включая получение значений. Сетевой задержки в стенде нет.

| Условия | До | После |
|---|---:|---:|
| Прямое направление, текущие данные | 39 | 11 |
| Обратное направление, текущие данные | 68 | 11 |
| Прямое направление, AsReadVisibilityScope | 42 | 14 |
| Обратное направление, AsReadVisibilityScope | 71 | 14 |
| Пустая таблица, от −1 до 1 | 62 | 1 |
| Ровно ноль, все 58 представлений | 116 | 117 |

Когда заняты все запрошенные ветви, предварительное чтение стоит одного дополнительного обращения. [Постоянные тесты](../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L192) сверяют также равные числа с разными масштабами, появление и удаление ветвей, границы с исключённым нулём и откат полной очистки. У типизированного запроса сохранены возвращаемые значения и порядок, у обычного SelectForwardFromTo сохраняется порядок байтов. Ограничения различимости исходных чисел в № 5.10 остаются.

[Замеры](../measurements.md#22-декабря-2026-года--5102-диапазон-decimal-с-границей-у-нуля) · [Стенд](../../../../../../DBreezeRust/.artifacts/net8-decimal-prefixes-20261222/Remote.cs) · [До изменения](../../../../../../DBreezeRust/.artifacts/net8-decimal-prefixes-20261222/prior-remote.tsv) · [После изменения](../../../../../../DBreezeRust/.artifacts/net8-decimal-prefixes-20261222/ranges-remote.tsv).

### Размер запроса при ленивом обходе писателя

При ленивом обходе из пишущей транзакции короткие записи повторно читаются с начальным запросом 111 байт вместо 4 КиБ. Первое обращение к Value по-прежнему перечитывает заголовок. Во время чтения ключа [сохраняем подсказку о размере](../../../../../DBreeze.Net8/LianaTrie/LTrieWriteCache.cs#L1259) только при сумме длин ключа и значения до 100 байт, оставляя 11 байт на заголовок. Если запись успела увеличиться на том же месте, дочитываем значение нужного размера. При смене адреса через LinkToValue подсказка сбрасывается. Пути удаления, обычных точечных операций и чтения уже загруженных значений сохранены.

[Регрессии](../../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L55) · [Независимая сверка](../../../../../../DBreezeRust/.artifacts/net8-numeric-ranges-20261222/proof.log) · [Обмен старыми файлами](../../../../../../DBreezeRust/.artifacts/net8-numeric-ranges-20261222/cross/matrix.tsv) · [Замеры](../measurements.md#22-декабря-2026-года--5102-числовые-диапазоны-в-существующих-таблицах).

## № 5.10.1. Длина ключа при проверке числового индекса

**Результат.** Раньше Verify мог одобрить индекс, в котором точечный запрос не находит строку. Эту ошибку удалось повторить в одном и том же исходнике средства переноса с 1.138, 1.143 и обеими рабочими сборками. В подключаемом ExactNumericIndexes.cs методы Verify и BuildNew проверяют длину полного ключа перед преобразованием в число. Для обновления пересоберите приложение с новым исходником. Изменений в преобразователях DLL и существующих индексах нет.

**Пример.** Отдельному индексу double соответствует восьмибайтовый ключ типа long. Если к правильному ключу для 1d добавить байт 05, получится другая строка. Обход с типом long извлекал число из первых восьми байтов. Число, значение 77 и количество строк совпадали с эталоном. Verify завершался успешно, но поиск по исходному восьмибайтовому ключу возвращал Exists = false. Для float воспроизведено совпадение первых четырёх байтов.

[Теперь проверка](../../../../../DBreeze.Net8.Tests/ExactNumericIndexes.cs#L97) запрашивает у обхода исходный byte[] и требует ровно 8 байт для double, 4 для float или 13 для decimal. При лишнем, недостающем или пустом ключе возникает InvalidDataException с номером строки. Если индекс не прошёл проверку, не переключайте на него приложение. Найдите причину расхождения и соберите отдельный индекс из проверенного снимка. Повторите Verify после открытия новой транзакции. Проверка не изменяет сохранённые строки.

[Регрессии](../../../../../DBreeze.Net8.Tests/ExactNumericTests.cs#L106) · [воспроизведение](../../../../../../DBreezeRust/.artifacts/net8-index-key-width-20261222/numeric.log) · [после исправления](../../../../../../DBreezeRust/.artifacts/net8-index-key-width-20261222/fixed.log) · [межверсионный перенос и цена проверки](../measurements.md#22-декабря-2026-года--5101-длина-ключа-при-проверке-числового-индекса). Ограничения встроенных ключей № 5.10 остаются в силе.

## № 5.10. Точные индексы и проверка переноса

У 1d и Math.BitIncrement(1d) один ключ в историческом формате. При второй вставке первая строка замещается. Встроенный decimal может менять порядок соседних чисел при переходе через границу числа цифр. Выбор другого формата для новых записей в той же таблице нарушит поиск прежних записей и порядок обхода. Утерянные данные нельзя вычислить по оставшейся строке.

Для отдельного индекса подключить к проекту приложения .NET 8 два файла [ExactNumericKeys.cs](../../../../../DBreeze.Net8.Tests/ExactNumericKeys.cs) и [ExactNumericIndexes.cs](../../../../../DBreeze.Net8.Tests/ExactNumericIndexes.cs). Они собраны с тестами. В пакет и публичный API DBreeze.dll эти классы не входят. Для каждого типа нужна отдельная таблица с одним способом кодирования на весь срок её жизни.

| Ключ приложения | Ключ DBreeze | Правило |
|---|---|---|
| decimal | byte[] | 13 байт. У равных сумм один ключ, включая 1m и 1.00m. Для сохранения масштаба записать его в значении |
| double | long | DoubleKey сохраняет порядок всех конечных значений и различает соседние числа |
| float | int | SingleKey делает то же для одинарной точности |

У двух знаков нуля один ключ. NaN и бесконечности отклоняются. Для отрицательных float и double преобразователь меняет порядок битов величины на обратный. При чтении использовать ReadSingle, ReadDouble или ReadDecimal. В decimal декодер снимает конечные нули группами по девять цифр. Деление 97-битной мантиссы выполняется по частям. Верхние 63 бита и остаток, дополненный нижними 34 битами, помещаются в ulong.

### Порядок переноса

1. Остановить параллельные изменения и проверить размещение таблиц. Подготовить независимый, неизменный набор исходных чисел и значений с заведомо известным числом записей. Старая таблица с совпавшими ключами сама по себе для этого недостаточна. Устранить повторы по правилам приложения.
2. Передать строго возрастающую непустую последовательность KeyValuePair<decimal, byte[]?>. Она должна допускать повторный обход. В новом имени нельзя использовать уже зарегистрированную таблицу, даже пустую.
3. BuildNew выполняет вставки и повторно сравнивает всю выборку с источником до Commit. Проверяются количество, порядок, ключи, содержимое и различие между null и пустым массивом. При отказе может остаться пустое имя в схеме. Автоматического удаления нет.
4. После закрытия и повторного открытия вызвать Verify с тем же независимым набором. Проверить требуемые приложению границы диапазонов. Лишь затем переключать все пути чтения и записи приложения. Старая таблица остаётся на месте. После новых записей простой возврат имени не перенесёт эти изменения обратно.

```csharp
using DBreeze.Deployment;

// В окне обслуживания. snapshot и expected получены из независимого источника.
ExactNumericIndexes.Decimal.BuildNew(db, "prices-v2", expected, snapshot);

// На заново открытом экземпляре с тем же размещением.
ExactNumericIndexes.Decimal.Verify(reopened, "prices-v2", expected, snapshot);
using var tx = reopened.GetTransaction();
var price = tx.Select<byte[], byte[]>("prices-v2", ExactNumericKeys.DecimalKey(1m));
```

[Тесты](../../../../../DBreeze.Net8.Tests/ExactNumericTests.cs) включают дубли, изменение источника между проходами, короткий и длинный ввод, пустые значения и повторное открытие. В [девяти парах сборок](../../../../../../DBreezeRust/.artifacts/net8-exact-numbers-20261222/migrate1/matrix.tsv) сохранены исходный файл и его .rol и .rhp. Файлы новой таблицы прочитаны обеими сторонами. [Время и выделения](../measurements.md#22-декабря-2026-года--510-точные-индексы-и-проверка-переноса) включают отдельную стоимость обслуживания. № 5.10 открыта для встроенного формата.

## Чтение крайних double в .NET 8 от 22 декабря 2026 года

**Исправлена часть N125.** В старых и новых файлах ключи `82780662FE0CB7F7F0` и `0000F99D01F348080F` теперь читаются как `double.MaxValue` и `double.MinValue`. Правило распространяется на значения, nullable и прямое преобразование массива. Формат новых записей сохранён.

```csharp
tx.Insert("prices", double.MaxValue, 7);
tx.Commit();
var key = tx.SelectForward<double, int>("prices").Single().Key;
var row = tx.Select<double, int>("prices", key);
```

В примере таблица изначально пуста. В 1.138, 1.143 и № 4.26 обход возвращал бесконечность, а последний вызов прерывался при кодировании ключа. В исправленной сборке ключ конечен, строка найдена и её значение равно 7.

### Почему исчезала возможность повторного поиска

[Запись](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L2659) округляет число до 15 значащих цифр. Значение 1,7976931348623157 × 10³⁰⁸ превращается в 1,79769313486232 × 10³⁰⁸. Результат выше конечного предела double. Те же байты получаются для трёх следующих представимых чисел по направлению к нулю. Отрицательная граница симметрична.

При [чтении](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L1529) после извлечения знака проверяются точный десятичный показатель 308 и мантисса 1 797 693 134 862 320 с добавленным при записи нулём. Выбрано конечное значение, которое при повторном кодировании даёт те же девять байтов. Восстановить исходные биты каждого из четырёх чисел невозможно. Для соседних нестандартных мантисс оставлена прежняя интерпретация. Запись бесконечности как double по-прежнему запрещена.

### Расход памяти decimal

Раньше кодирование decimal и decimal? дублировало сборку полей. Для чтения выделялись три массива int, для записи дополнительно создавался промежуточный результат. Общие [запись](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L2567) и [чтение](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L1423) используют четыре слова в стеке. Выполняются прежние операции масштабирования и вычисления числа цифр. Изменение порогов Math.Log10 лишило бы часть существующих ключей точечного поиска.

Проверены знак и масштаб нуля, все масштабы 0–28, соседние коэффициенты у степеней десяти, пределы decimal и 100 000 воспроизводимых сочетаний битов. У 105 162 чисел сравнивались обе записи, по 15 и 16 байт, и четыре исходных слова после чтения. Полученные 3 260 022 байта одинаковы у всех четырёх сборок.

### Что остаётся открытым

Старые читатели продолжат выдавать бесконечность на крайних ключах. В историческом формате разные числа могут обозначать один ключ. Описанные ниже коллизии и пропуски диапазонов сохраняются. Ранее замещённые строки восстановить из одного индекса нельзя. Карточка № 5.10 остаётся открытой.

[Регрессии](../../../../../DBreeze.Net8.Tests/NumericKeyTests.cs) · [Числовой стенд](../../../../../../DBreezeRust/.artifacts/net8-number-roundtrip-20261222/Values.cs) · [Межверсионная проверка](../../../../../../DBreezeRust/.artifacts/net8-number-roundtrip-20261222/cross1.log)

NumericKeyTests и Values. Для 16 пар писателя и читателя сверены исходные байты, чтение двойных пределов, обновление по полученным из обхода ключам и повторное открытие обеими сторонами. Для DecimalFields проверено по 1 569 и 1 221 строк до и после правки на пару. [Замеры и проверка совместимости](../measurements.md#22-декабря-2026-года--510-повторное-чтение-крайних-double-и-выделения-decimal).

## Почему это важно

```csharp
tx.Insert("prices", 1d, 6);
tx.Insert("prices", Math.BitIncrement(1d), 7);
tx.Commit();
```

У двух разных ключей получается одна последовательность байтов 8144038D7EA4C68000. По ключу 1d читается 7. То же происходит для 1f и MathF.BitIncrement(1f), байты AD0F4240. В каждой из двух таблиц [стенда](../../../../../../DBreezeRust/tools/oracle/NumericProbe.cs) девять вставок оставляют восемь строк. В базе после второй записи уже нет информации, по которой можно восстановить прежнее значение 6 без внешнего источника.

## N125. Причина и проверка

[Преобразователь double](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L2636) использует 15 значащих цифр, [float](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L2735) использует 7. Совпадение возникает до обращения к дереву. Дополнительная проверка в Commit не различит исходные числа.

- Значение 0,5 имеет десятичный показатель −1, ноль хранится с показателем 0. При сравнении байтов 0,5 идёт раньше нуля. Диапазон от 0 до 1 с обеими включёнными границами пропускает 0,5 и наименьшее положительное число.
- До исправления № 5.10 типизированный обход для double.MaxValue возвращал положительную бесконечность. По такому ключу исходная строка не читалась.
- Для decimal представления 1 и 1,0 дают разные ключи. Для наименьшего положительного значения также проверен пропуск в диапазоне от 0 до 1.

22 декабря 2026 года сверены 1.138, 1.143 и рабочая DLL после № 5.7 и 5.8. На каждой проверено 118 строк отчёта MEMORY. В девяти сочетаниях писателя и читателя на DISK проверено по 236 строк. Последовательно выполнены запись, повторное открытие другим читателем, правка и открытие исходной сборкой. Все 2 478 строк совпали с [начальным](../../../../../../DBreezeRust/tests/numeric-first.txt) и [изменённым](../../../../../../DBreezeRust/tests/numeric-edited.txt) состояниями, включая описанные ошибки. [Журнал проверки](../../../../../../DBreezeRust/.artifacts/net8-biser-cursor-20261222/numeric1.log).

## N100. Порядок при разных масштабах

Для decimal есть ещё одно [ранее зарегистрированное наблюдение](../../../../../../DBreezeRust/_docs/okf/net8-observations.md). При подсчёте цифр через [Math.Log10](../../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L2579) коэффициент сначала округляется до double. Соседние числа разного масштаба могут поменяться местами. Эту отдельную пару тест N125 не проверяет.

22 декабря 2026 года. В 1.138, 1.143, № 6.6 и № 6.2 ключ 999999999999994m идёт до 999999999999993.9m. Включительный диапазон между ними пуст. Точечное чтение по исходным числам работает. Коэффициент меньшего числа 9999999999999939 получает 17 цифр вместо 16, и при масштабе 1 первый байт ключа оказывается старше, чем у второго числа с масштабом 0.

[Стенд DecimalFields](../../../../../../DBreezeRust/tools/oracle/DecimalFields.cs) и NumericProbe дали по 149 совпадающих строк MEMORY. Проверены все 16 пар писателя и читателя на DISK с повторным открытием, изменениями и возвратом к исходному писателю. На пару сопоставлены 1 569 и 1 221 строк до и после изменений соответственно. [Журнал](../../../../../../DBreezeRust/.artifacts/net8-wabi-frame-20261222/numeric/round1.log). Проверка 522 комбинаций коэффициента, знака и масштаба включает 29 порогов числа цифр. Все исходные ключи находятся точечно до редактирования.

Для проверки разных порогов [стенд](../../../../../../DBreezeRust/tools/oracle/DecimalFields.cs#L44) явно добавил в таблицу previous ключ F1033B2E3C9FD07C9B18D9E1000014 как массив байтов. Этот пример получен в 0.40.0 на Windows. Он не подтверждает, что сама 1.138 записывает такие байты для этого числа. Обход возвращает число 9999999999999960065m. По исходным байтам находится значение 71, а при повторном кодировании прочитанного числа строка не находится. Пример показывает, почему исправление одного вычисления при вставке не сохранит доступ ко всем ранее записанным строкам.

### Чтение двух представлений одного decimal

Проверка на 9999999999999960065m. Если в таблице есть только [явно внесённый ключ из примера 0.40.0](../../../../../../DBreezeRust/tools/oracle/DecimalFields.cs#L45) со значением 71, обычный Select по числу не находит строку. Чтение через SelectNumericForwardFromTo с одинаковыми включёнными границами находит 71. После добавления обычного ключа для того же числа со значением 92 точечный поиск возвращает 92, числовой диапазон возвращает 92 и 71, обратный диапазон возвращает 71 и 92. Повторный поиск по row.Key не различает эти записи. Для доступа к одной из них сохраняйте [исходные байты ключа](#-5105-исходный-ключ-выбранной-строки). Если нужно только прочитать найденное значение, используйте row.Value.

Четыре версии записали исходную пару таблиц. Во всех 16 комбинациях обычный поиск и обход совпали. В обеих сборках с NumericRanges проверены также нижняя граница ноль, равные границы и исключение верхней границы. Пример не доказывает, что 1.138 сформировала альтернативные байты при обычной вставке.

[Стенд](../../../../../../DBreezeRust/.artifacts/net8-decimal-prefixes-20261222/Alias.cs) · [Результаты](../../../../../../DBreezeRust/.artifacts/net8-decimal-prefixes-20261222/aliases2/matrix.tsv).

## Проверка отдельных целочисленных индексов, 22 декабря 2026 года

На тех же четырёх DLL можно записывать новые таблицы через существующие типы ключей. Оригинальные числовые таблицы в эксперименте оставлены для сравнения. Эти представления допустимы только в отдельно именованном индексе с явно заданным в приложении способом кодирования.

- Для конечного `double` берётся знаковый `long` с теми же битами. Для отрицательного числа инвертируются все биты, кроме знакового. У положительного числа биты остаются прежними. Оба нуля получают целый ключ 0. Для `float` аналогично используется `int`. Обратное преобразование повторяет операцию для отрицательных ключей. Соседние числа становятся разными ключами, сортировка по знаковому целому сохраняет порядок. NaN и бесконечности отклоняются.
- Для прикладного значения с шагом ровно 0,1 тест записывает десятые доли в `long`. Применяются проверка диапазона и обратное сравнение с исходным числом. Значения 1 и 1,0 дают один ключ. Это решение подходит только при явно заданном шаге и диапазоне. Для произвольного decimal вопрос остаётся открытым.

[Стенд](../../../../../../DBreezeRust/.artifacts/net8-verified-placement-20261222/AlternateKeys.cs) собирается против 1.138. [В каждой из 16 пар](../../../../../../DBreezeRust/.artifacts/net8-verified-placement-20261222/exact1.log) 1.138, 1.143, № 6.2 и № 4.26 проверены 523 double, 522 float и 9 десятичных чисел. Включены оба знака, предельные значения, соседние числа, числа около нуля и 512 исходных комбинаций битов. После повторного открытия совпали значения по ключам, прямой и обратный порядок и 11 диапазонов. Включительный диапазон по десятым долям вернул обе границы 999999999999993,9 и 999999999999994.

Для переноса нужен независимый источник исходных чисел и значений. Сначала соберите отдельную таблицу, сверьте число различных ключей, записи и диапазоны с источником. Сохраните прежнюю таблицу до проверки результата. В каждой исходной контрольной таблице с парой соседних значений осталась одна строка. Перечисление старых ключей не возвращает утраченную строку. Встроенные преобразователи и существующие файлы не менялись.

[Результаты и расход памяти](../measurements.md#22-декабря-2026-года--425-426-и-429-проверка-размещения-перед-запуском-и-переименованием).

## Отдельная таблица для полного диапазона decimal

22 декабря 2026 года. В 16 парах сборок отдельный экспериментальный индекс на byte[] сохранил числовой порядок 4 410 разных decimal. Проверены 24 диапазона до изменения, при открытии другой сборкой и после возврата к первой. Встроенный тип ключа decimal не менялся.

[Опытный преобразователь](../../../../../../DBreezeRust/.artifacts/net8-decimal-exact-20261222/ExactDecimal.cs) предназначен только для отдельной таблицы с ключами byte[] в приложении .NET 8. Он не включён в библиотеку. Числа с разным масштабом, но равным значением, включая оба знака нуля, попадают в один ключ. Это отличается от исторического сохранения масштаба. В другой таблице или поле при необходимости нужно хранить исходное написание.

Коэффициент C — целое без знака до 96 бит, d — число его цифр, s — масштаб от 0 до 28. При C > 0 порядок d + 28 − s лежит в диапазоне 1–57. Значащая часть `C × 10^(29 − d)` содержит ровно 29 цифр. Она меньше `10^29` и помещается в 97 бит. Для положительного числа старший бит равен единице, следующие шесть содержат порядок, остальные 97 содержат значащую часть со старшего байта. Ноль имеет только старший бит. Для отрицательного числа инвертированы все биты ключа положительной величины. При одинаковом порядке сравниваются значащие части без округления. Обратное чтение удаляет десятичные нули, пока позволяет масштаб, и проверяет вместимость decimal. Запись занимает 13 байт.

[Тест](../../../../../../DBreezeRust/.artifacts/net8-decimal-exact-20261222/Decimal.cs) сверяет 200 000 псевдослучайных пар с decimal.Compare и проверяет обратное чтение. В набор для обмена вошли значения около 29 степеней десяти для обоих знаков и всех 29 масштабов, пределы коэффициента, случаи № 5.10 и случайные коэффициенты. Для каждой пары сборок проверены все точечные чтения, оба направления обхода и четыре варианта включения границ на шести диапазонах. Включительный диапазон 999999999999993,9–999999999999994 вернул обе строки. [Матрица](../../../../../../DBreezeRust/.artifacts/net8-decimal-exact-20261222/cross2/matrix.tsv) · [Измерения](../measurements.md#22-декабря-2026-года--510-отдельный-индекс-decimal).

Прототип не меняет порядок существующих 15-байтовых ключей. Для переноса нужны независимые исходные значения, проверка конфликтов равных чисел с разными масштабами и способ проверить результат до переключения приложения. № 5.10 остаётся открытой.

## Дальнейшее решение

Для существующих баз сохранить старое преобразование. Для фиксированной точности подходят целые единицы с проверкой диапазона. Для отдельной таблицы проверен [перенос из независимого источника](#-510-точные-индексы-и-проверка-переноса). Открытым остаётся встроенный формат. По длине ключа нельзя выбирать семантику чтения. Автоматическое изменение старых индексов исключено.
