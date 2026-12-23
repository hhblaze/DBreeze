---
type: report
title: "№ 5.16. Диапазон JSAdd для ulong"
description: "N134. Диапазон беззнакового целого в JavaScript-потоке Biser и совместимость со старой записью."
sources:
  - id: encoder
    resource: "../../../../../DBreeze/Utils/BiserEncoder.cs"
  - id: decoder
    resource: "../../../../../DBreeze/Utils/BiserDecoder.cs"
  - id: tests
    resource: "../../../../../DBreeze.Net8.Tests/BiserUnsignedTests.cs"
  - id: exchange
    resource: "../../../../../../DBreezeRust/.artifacts/net8-js-ulong-20261222/TurboWork.cs"
---

# № 5.16. Диапазон JSAdd для ulong

## Почему менялся знак

В 1.138 и 1.143 приведение ulong к long происходило до проверки диапазона. Например, ulong.MaxValue превращался в −1. В потоке появлялся байт 01, в точности как для JSAdd(-1L). Другие значения вне допустимого диапазона, включая 1 000 000 000 000 000, и раньше приводили к исключению.

Исправленный [кодировщик](../../../../../DBreeze/Utils/BiserEncoder.cs#L145) проверяет число до приведения. Обе перегрузки используют общий исторический предел в 15 десятичных цифр и тот же тип исключения System.Exception. Проверка выполняется до записи первого байта поля. После отказа можно записать следующее поле без сдвига потока. Допустимые значения по-прежнему кодируются как знаковый long с ZigZag.

## Как выбрать метод

```csharp
var js = new Biser.Encoder().JSAdd(999_999_999_999_999UL).Encode();
long fromJs = new Biser.Decoder(js).JSGetLong();

var binary = new Biser.Encoder().Add(ulong.MaxValue).Encode();
ulong allBits = new Biser.Decoder(binary).GetULong();
```

[JSGetLong](../../../../../DBreeze/Utils/BiserDecoder.cs#L814) сохраняет прежнюю интерпретацию байтов. Восстановить по байту 01 исходное намерение отправителя невозможно. Для существующих файлов и сообщений нужен независимый источник исходного значения. Если требуется полный диапазон ulong, обе стороны должны заранее согласовать отдельный формат. Замена одного поля на Add(ulong) в действующем JS-потоке изменит протокол.

[Регрессии](../../../../../DBreeze.Net8.Tests/BiserUnsignedTests.cs) · [Сравнение версий и скорость](../measurements.md#22-декабря-2026-года--516-диапазон-jsadd-для-ulong)
