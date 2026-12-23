---
type: Audit Finding
title: "№ 4.53. Повторное использование массива после записи в StorageLayer"
description: "Когда клиент может переиспользовать массив, переданный в StorageLayer, и где создаётся копия для отложенной записи."
sources:
  - id: public-api
    resource: "../../../../../DBreeze.Net8/Storage/StorageLayer.cs"
  - id: disk
    resource: "../../../../../DBreeze.Net8/Storage/FSR.cs"
  - id: memory
    resource: "../../../../../DBreeze.Net8/Storage/MSR.cs"
  - id: remote
    resource: "../../../../../DBreeze/Storage/RISR.cs"
  - id: trie
    resource: "../../../../../DBreeze.Net8/LianaTrie/LTrieWriteCache.cs"
  - id: tests
    resource: "../../../../../DBreeze.Net8.Tests/WriteBufferOwnershipTests.cs"
  - id: baseline
    resource: "DBreezeRust, _docs/okf/net8-observations.md, исходная строка 1496"
---

# № 4.53. Повторное использование массива после записи в StorageLayer

Клиент сохраняет владение массивом, переданным во встроенный `StorageLayer` DBreeze.Net8. Обе перегрузки `Table_WriteByOffset` и `Table_WriteToTheEnd` принимают входные байты во время вызова. Держите массив неизменным до возврата метода. После успешного возврата его можно изменить, использовать для следующей записи или вернуть в пул. Правило действует для MEMORY, DISK и RemoteInstance, в том числе до сброса буфера. За фиксацию и откат отвечают соответствующие методы хранилища. [Публичный контракт](../../../../../DBreeze.Net8/Storage/StorageLayer.cs#L166).

В 1.143 при отложенной записи по смещению `BufferedWriteSet` сохранял ссылку на входной массив. При частичном перекрытии неперезаписанные сегменты сохраняли старую ссылку. Например, после записи `07 08 09` и перекрытия среднего байта значением `BB` изменение первого массива на `CC DD EE` до сброса давало `CC BB EE` в черновике и после фиксации. Новый контракт сохраняет `07 BB 09`. Публичные комментарии старых методов не оговаривали время жизни массива. [Хранение сегментов](../../../../../DBreeze.Net8/Storage/BufferedWriteSet.cs#L34) · [Исходное наблюдение](../../../../../../DBreezeRust/_docs/okf/net8-observations.md#storagelayer-использует-изменяемый-входной-массив-при-отложенной-записи).

## Где создаётся копия

После проверки границ оба публичных варианта записи по смещению копируют входной массив там, где он передаётся в буфер случайных правок. До 64 КиБ копия размещается на страницах общего пула. После сброса или отмены буфера страницы очищаются и возвращаются в пул только после освобождения сегментов. Для большей записи используется отдельная копия. При записи напрямую в последовательный буфер байты уже копируются, большие добавления синхронно передаются хранилищу. Добавление в MEMORY синхронно копирует байты в страницы `MemoryTableData`. Кодирование адресов и формат файлов сохранены. [DISK](../../../../../DBreeze.Net8/Storage/FSR.cs#L1341) · [MEMORY](../../../../../DBreeze.Net8/Storage/MSR.cs#L427) · [RemoteInstance](../../../../../DBreeze/Storage/RISR.cs#L936) · [Добавление в MEMORY](../../../../../DBreeze.Net8/Storage/MemoryTableData.cs#L32).

Для трёх внутренних записей сериализованных данных, корня, узла и значения, `LTrieWriteCache` передаёт собственный массив встроенному хранилищу без второй копии. Это применяется только для экземпляра точного типа `StorageLayer` и вложенного дерева, использующего такой `StorageLayer` как основной. Динамические блоки проходят по публичному пути. Для пользовательских `IStorage` и наследников `StorageLayer` дерево вызывает прежние перегрузки интерфейса. [Выбор хранилища](../../../../../DBreeze.Net8/LianaTrie/LTrieWriteCache.cs#L60) · [Запись динамического блока](../../../../../DBreeze.Net8/LianaTrie/LTrieWriteCache.cs#L926).

`RandomKeySorter` удерживает сериализованные данные до `Flush` или `Commit`. Массив, переданный этому API, должен оставаться неизменным до сброса. Физический хвост и черновые байты низкоуровневого чтения после отката добавления остаются отдельным вопросом № 4.54. [Контракт RandomKeySorter](../../../DBreeze_skill.md#55-ordered-bulk-insert-update-and-delete) · [Наблюдение N164](../../../../../../DBreezeRust/_docs/okf/net8-observations.md#сырые-байты-после-storagelayerrollback).

## Проверки

Постоянный тест `WriteBufferOwnershipTests` в группе `--write-buffer-ownership` проверяет оба вида смещения, повторное использование массива, частичное перекрытие, черновое и подтверждённое чтение, фиксацию в две фазы и откат на всех трёх носителях. На DISK и RemoteInstance проверяется повторное открытие, на MEMORY и DISK проверяются динамический блок, блок с фиксированным адресом, `InsertPart`, вложенное дерево и вызов обеих перегрузок пользовательского `IStorage`. Отдельно проверены переход между арендованными страницами, пересечение с большой копией и восстановление архива Backup. [Регрессия](../../../../../DBreeze.Net8.Tests/WriteBufferOwnershipTests.cs#L9) · [Группа запуска](../../../../../DBreeze.Net8.Tests/Program.cs#L505).

Итоговая матрица охватила 2 472 наблюдения, по 618 на сборку. Проверены обе формы перезаписи динамического блока, в том числе укорочение с восьми до четырёх байт на прежнем адресе. Три прежние сборки считывали изменённый входной массив. Исправленная сборка сохранила переданные байты. Материалы находятся в DBreezeRust, .artifacts/net8-write-buffer-20261221/probe/run-20261221-155700685. [Измерения](../measurements.md).

## Как проверить

Программа печатает 10 в исправленной сборке и 99 в предыдущей рабочей сборке № 4.57.

~~~csharp
using DBreeze;
using DBreeze.Storage;

using var config = new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY };
var storage = new StorageLayer("snapshot", new TrieSettings(), config);
try
{
    byte[] address = storage.Table_WriteToTheEnd(new byte[2]);
    storage.Commit();

    byte[] bytes = { 10, 11 };
    storage.Table_WriteByOffset(address, bytes);
    bytes[0] = 99;
    storage.Commit();

    Console.WriteLine(storage.Table_Read(true, address, 2)[0]);
}
finally
{
    storage.Table_Dispose();
}
~~~
