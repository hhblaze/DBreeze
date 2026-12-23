---
type: Audit Report
title: "DBreeze.Net8 на разных платформах"
description: "Проверка аудита от 23 декабря 2026 года охватывает перенос закрытых баз между Windows и Linux, вызовы Windows API, сборку мобильных клиентов, тримминг и Native AOT."
sources:
  - id: portableCopy
    resource: "../../../../DBreeze.Net8/Utils/DeepCopyByExpressionTrees.Portable.cs"
  - id: portableXml
    resource: "../../../../DBreeze.Net8/Utils/XmlObjectContract.Portable.cs"
  - id: converter
    resource: "../../../../DBreeze.Net8/DataTypes/DataTypesConvertor.cs"
  - id: published
    resource: "../../../../DBreeze.Net8.Tests/Published/Program.cs"
  - id: targets
    resource: "../../../../README.md#L27"
  - id: project
    resource: "../../../../DBreeze.Net8/DBreeze.Net8.csproj"
  - id: storage
    resource: "../../../../DBreeze.Net8/Storage/FSR.cs#L799"
  - id: identity
    resource: "../../../../DBreeze.Net8/Storage/FSR.RestorePaths.cs#L50"
  - id: publish
    resource: "../../../../DBreeze.Net8/Storage/FSR.RestorePublication.cs#L146"
  - id: journal
    resource: "../../../../DBreeze.Net8/Storage/FSR.Journal.cs#L21"
  - id: placement
    resource: "../../../../DBreeze.Net8/Engine/DiskPlacementRecord.cs#L15"
  - id: decimal
    resource: "../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L2588"
  - id: copy
    resource: "../../../../DBreeze.Net8/Utils/DeepCopyByExpressionTrees.cs#L183"
  - id: xml
    resource: "../../../../DBreeze.Net8/Utils/XmlObjectContract.cs#L146"
  - id: tests
    resource: "../../../../DBreeze.Net8.Tests/Program.cs"
  - id: trim
    resource: "https://learn.microsoft.com/en-us/dotnet/core/deploying/trimming/prepare-libraries-for-trimming"
  - id: aot
    resource: "https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/"
---

# DBreeze.Net8 на разных платформах

**23 декабря 2026 года.** После первичной проверки внесены исправления в рабочую копию DBreeze.Net8. Выпуск 1.144 отложен по решению владельца. Исходная проверка охватывает снимок `b181331` (подготовка 1.144) относительно `21fd856` (1.143) в DBreezeRealm. В проекте обеих ревизий указан номер сборки `1.143.2026.1203`. Для исторического контроля использован тег DBreeze `v1.138` (`247fcc8`). Сборки из исходников, без релизной подписи. Учитывались все 139 файлов C# из Release, из которых 102 затронуты изменениями. Регистр путей совпадает с Git.

[Проект](../../../../README.md#L27) рассчитан на Windows, Linux и macOS, исторически также на Android и iOS через Xamarin. Для новых изменений .NET 8 учитывать все пять платформ. Ограничение первого этапа проверки порта Rust на Windows к этой библиотеке не относится.

| Платформа | Что проверено |
|---|---|
| Windows x64 | Штатный набор прошёл 219 из 219. Отдельно проверены варианты публикации .NET 8. |
| Ubuntu 24.04 x64, WSL2, ext4 | До уточнения двух тестов 217 из 219. На исправленной рабочей копии 219 из 219. Дополнительно проверена полная обрезка. |
| Android и iOS | Библиотека-потребитель с вызовами DBreeze собралась для `net8.0-android` и `net8.0-ios`. Запуска на устройстве или эмуляторе не было. |
| macOS | Проверен код, собран потребитель для `net8.0-maccatalyst`. Запуск на Mac и цель `net8.0-macos` не проверялись. |

## Диск и восстановление

Эксперимент с `NtFlushBuffersFileEx` в снимок не попал. Для обычной локальной перезаписи с откатом [перед записью данных](../../../../DBreeze.Net8/Storage/FSR.cs#L1380) сбрасывается `.rol`, затем активный указатель `.rhp`. [При фиксации](../../../../DBreeze.Net8/Storage/FSR.cs#L2334) сначала сбрасываются данные, затем обнулённый указатель. [NET_Flush](../../../../DBreeze.Net8/Storage/FSR.cs#L799) сохраняет `FileStream.Flush()` и `RandomAccess.FlushToDisk`. При изменении этого порядка требуется отдельная проверка восстановления. Тесты процесса не моделируют потерю питания накопителя.

В метаданных Release 1.143 прямых импортов нет. В проверяемой DLL четыре объявления для трёх функций kernel32. [Проверка идентичности и числа имён](../../../../DBreeze.Net8/Storage/FSR.RestorePaths.cs#L56) использует `CreateFileW` и две декларации `GetFileInformationByHandleEx`. При [замене файла](../../../../DBreeze.Net8/Storage/FSR.RestorePublication.cs#L146) Windows использует `MoveFileExW`, другие ОС идут через `File.Replace`. Проверены замена на ext4 и перенос из tmpfs на ext4 с первой вставкой и повторным открытием.

Учитывать следующие границы при переносе базы.

- Переносить закрытый согласованный комплект файлов. Сначала закончить незавершённое восстановление в исходной конфигурации. [Журнал](../../../../DBreeze.Net8/Storage/FSR.Journal.cs#L21) учитывает путь альтернативной таблицы, а [регистрация](../../../../DBreeze.Net8/Engine/DiskPlacementRecord.cs#L15) привязана к полным путям. Для зарегистрированных баз отдельно проверять [размещение копии](findings/N023-registration.md).
- Для `RestoreTableFromTheOtherFile` задавать физически разные файлы. Вне Windows проверка имён не обеспечивает тот же контроль жёстких ссылок и разных написаний одного пути. Режим `OpenPinned` с идентификаторами файлов требует Windows. Это дополнительный режим.
- Для каждой пары версий из трёх выполнены обе цепочки Windows → Linux → Windows и Linux → Windows → Linux на .NET 8.0.30. Из 18 цепочек прошли 18. Первый процесс записывал 1 000 целочисленных ключей со строками Unicode и вложенную таблицу, фиксировал транзакцию и откатывал следующую. Вторая сторона проверяла данные и добавляла ещё 1 000 строк и вложенную таблицу. Первая сторона повторно открывала и читала обе порции. Проверялось обычное размещение без регистрации.

## Где меняется результат

### Большой decimal при смене ОС

Сравнение версий runtime на одной ОС приведено в [описании сборок .NET 8 и 11](../modern-targets.md#совместимость-decimal).

Для `9999999999999960065m` в [кодировщике](../../../../DBreeze.Net8/Utils/BytesProcessing.cs#L2605) один и тот же `double` с битами `43E158E460913CEC` дал разные результаты на .NET 8.0.30.

| ОС | Math.Log10 | Ключ из 15 байт |
|---|---|---|
| Windows | 18,999999999999996 | `F0204FCE5E3E24DE0EF882CA000013` |
| Ubuntu | 19 | `F1033B2E3C9FD07C9B18D9E1000014` |

В 1.138, 1.143 и проверяемой ревизии локальный поиск прошёл. В обоих направлениях переноса `Select<decimal,int>` вернул `Exists == false`, хотя обход нашёл строку со значением 92. Повторный Insert по пересчитанному ключу может создать вторую физическую запись. Проблема касается ключа, из результата нельзя делать выводы об обычном значении decimal.

В новой ревизии [дополнительный исходник NumericRanges.cs](../../../../DBreeze.Net8.Tests/NumericRanges.cs) нашёл строку в обе стороны по диапазону с равными включёнными концами. Для точечного изменения использовать сохранённые байты ключа. Для новых переносимых индексов с фиксированной точностью подходят целые единицы с проверкой диапазона. Сохранить исторический способ записи существующих таблиц. См. [№ 5.10](findings/N100-numeric-keys.md).

### Копирование объектов после тримминга

В `b181331` полная обрезка сохраняла только один из четырёх вариантов копирования. В 1.143 работали все четыре. Компоновщик удалял `CopyDictionary` и `CopySet`, на которые код ссылался по имени. В рабочей версии [явно сохранены](../../../../DBreeze.Net8/Utils/DeepCopyByExpressionTrees.cs#L184) оба метода с указанием числа параметров обобщения. Отдельно сохранены поля кортежей и контейнеров, которые нужны при копировании. Изменения касаются [№ 5.25](findings/N140-deep-copy.md).

В Native AOT у метода с новыми параметрами обобщения не всегда есть машинный код. Для окружения без динамического кода [копирование](../../../../DBreeze.Net8/Utils/DeepCopyByExpressionTrees.Portable.cs) использует фактический тип коллекции, компаратор оригинала и общий контекст графа. Содержимое переносится через интерфейсы коллекций и метод Add. Если хеш зависит от ещё не заполненного родителя, вставка откладывается до завершения копирования. У обычных классов и массивов ссылки пересобираются с сохранением повторов и циклов. При наличии динамического кода выбор прежнего алгоритма происходит при первом создании функции для типа.

### Native AOT и XML

В `b181331` обычный `DbXML<DateOnly>` работал в Native AOT. Для приложения с `DateOnly Day` и `TimeOnly Clock` [создание типов во время выполнения](../../../../DBreeze.Net8/Utils/XmlObjectContract.cs) приводило к `PlatformNotSupportedException`. В 1.143 тот же класс терял значения при обратном чтении. Преобразование XML выполнялось до записи данных.

В рабочей версии конкретные модели с календарными полями без динамического кода используют [тот же граф описаний полей](../../../../DBreeze.Net8/Utils/XmlObjectContract.Portable.cs). Даты и время читаются и записываются в формате O с инвариантной культурой. Отсутствующий элемент сохраняет значение конструктора, пустая дата даёт DateOnly.MinValue, `xsi:nil` у nullable даёт null. Код с JIT сохраняет существующую проекцию. Исправлена потеря метода добавления элементов коллекции при обрезке. [ConvertBack](../../../../DBreeze.Net8/DataTypes/DataTypesConvertor.cs#L321) сохраняет конструкторы без параметров у DbXML, DbMJSON и DbCustomSerializer. Это обеспечивает создание оболочек через Activator. У каждого сериализатора остаются собственные требования к метаданным и кодогенерации. См. [№ 5.1.1](findings/N112-dbxml-members.md).

**Границы проверки.** Требуются метаданные используемых прикладных классов, в том числе вложенных моделей, полей, конструкторов, свойств и методов `ShouldSerialize…`. Тест сохраняет сборку приложения, DBreeze проходит полную обрезку. Предупреждения статического анализа ILLink и Native AOT остаются. Это проверка конкретных сценариев. Для сложных схем, например `XmlChoiceIdentifier`, `XmlAnyElement` или нескольких XML-типов на один элемент, использовать явное строковое представление даты и проверять схему приложения. Ветвь с полиморфизмом остаётся у XmlSerializer. [Ограничения Native AOT](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/) и [режимы iOS и Mac Catalyst](https://learn.microsoft.com/en-us/dotnet/maui/macios/interpreter?view=net-maui-9.0) зависят от конфигурации запуска.

### Проверка опубликованного приложения

[Тестовый проект](../../../../DBreeze.Net8.Tests/Published/Published.csproj) проверяет итоговые исполняемые файлы. В [четырёх группах](../../../../DBreeze.Net8.Tests/Published/Program.cs) проверены классы, словари с целыми и строковыми ключами, HashSet, списки, массивы, циклы, откат карты ссылок, повтор после ошибки, пустые исторические XML-элементы, вложенные типы, порядок, пробелы, управляющие символы, nullable и повторное открытие дисковой базы. Тест сравнивает текст XML по двум моделям и результат чтения.

- Windows x64, .NET 8.0.23. Все четыре группы прошли с полной обрезкой и с Native AOT. Проверены две базы, в каждой первым писал другой вариант сборки. Отдельно успешно запущен исходный пример Meeting.
- Снимок `b181331` с JIT записал базу, исправленная Windows Native AOT перечитала и записала её, Ubuntu x64 с полной обрезкой на .NET 8.0.30 повторила операцию. Затем исходная DLL прочитала обе модели. Все четыре запуска прошли.
- В шесть отдельных копий обычных баз из Windows и Ubuntu от 1.138, 1.143 и `b181331` приложение Windows Native AOT добавило по 1 000 записей, выполнило Commit, изменения, Rollback и повторное открытие. Каждая исходная версия на Windows прочитала 2 000 строк и обе вложенные таблицы своей копии.
- Oracle сравнил 1 271 публичную сигнатуру. Дополнительно совпали 1 430 строк списка типов и открытых членов с именами параметров. Сравнение с 1.143 и `b181331`. [Замеры четырёх версий](measurements.md#публикация-и-копирование-в-net-8).

Пример повторного запуска из корня DBreeze для Windows с установленными средствами Native AOT. Для каждого повтора использовать новые пути вне каталогов базы приложения. В локальных проверках сборка без подписи. В качестве альтернативы ProjectReference тестовый проект принимает путь к готовой DLL через `DBreezeAssemblyReference`.

```powershell
$work = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString("N"))
$project = "DBreeze.Net8.Tests/Published/Published.csproj"
foreach ($kind in "Trimmed","Aot") {
    dotnet publish $project -c Release -r win-x64 --self-contained true "-p:Publish$kind=true" -p:SignAssembly=false --artifacts-path "$work/build-$kind" -o "$work/$kind"
    if ($LASTEXITCODE) { throw $kind }
}
foreach ($kind in "Trimmed","Aot","Trimmed") {
    & "$work/$kind/Published.exe" "$work/database"
    if ($LASTEXITCODE) { throw $kind }
}
```

## Условия повторной проверки

Для штатного [набора тестов](../../../../DBreeze.Net8.Tests/DBreeze.Net8.Tests.csproj) использованы SDK 8.0.428, Release и `DBreezeDurabilityTestHooks=true`. Обмен между опубликованными приложениями выполнялся на обычной DLL без хуков. Задать `DBREEZE_TEST_ROOT` абсолютным путём с системными разделителями и `DBREEZE_REPOSITORY_ROOT` корнем DBreeze. В Ubuntu использован автономный linux-x64. Для дочерних запусков тестов локальный запускатель передавал аргументы тому же исполняемому файлу.

Два уточнения тестов вошли в рабочий проект. [BackupActionTests](../../../../DBreeze.Net8.Tests/BackupActionTests.cs#L360) проверяет ошибку удаления занятого файла на Windows. В Ubuntu [открытый файл может лишиться имени до закрытия](https://man7.org/linux/man-pages/man2/unlink.2.html). Проверены отсутствие имени, длина через старый дескриптор, записи сброса и восстановление из резервной копии. [NumericRangeTests](../../../../DBreeze.Net8.Tests/NumericRangeTests.cs#L377) и [LegacyNumericInsertTests](../../../../DBreeze.Net8.Tests/LegacyNumericInsertTests.cs#L57) выбирают второе представление из двух известных на основе фактически полученных байтов. Кодировщик сохранён.
