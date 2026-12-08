# Сборка OpsDock

## Приложение и тесты

Используйте Windows и .NET SDK, указанный в [global.json](global.json). Из корня репозитория:

```powershell
dotnet test OpsDock.sln -c Release
dotnet build src/OpsDock.App/OpsDock.App.csproj -c Release -p:OpsDockConsumer=true
.\packaging\Publish.ps1 -Mode self-contained
```

`Publish.ps1` по умолчанию собирает потребительские EXE приложения и получателя кадров. При наличии проверенного моста можно передать SHA-256 его `bundle-inventory.json` в параметр `-BridgeInventorySha256`. Скрипт не загружает зависимости Node.js и не собирает полный установщик. `-LegacyPreview` предназначен только для устаревшего режима разработки.

## Установщик

`ScreenBridgeReleaseInputs` хранит пользовательские сценарии связи, lock-файл, MIT-уведомление и опись сторонних файлов. Опубликованный установщик включает предварительно собранный мост. Побайтовое восстановление этого моста из репозитория отдельно не подтверждено.

Для упаковки нужна заранее подготовленная и проверенная папка со структурой:

```text
OpsDock.App.exe
Assets/
Receiver/OpsDock.ScreenReceiver.exe
ScreenBridge/bundle-inventory.json
ScreenBridge/opsdock-frame-companion.mjs
ScreenBridge/opsdock-screen-agent.mjs
ScreenBridge/dist/
ScreenBridge/node_modules/
```

`packaging/Release.ps1` проверяет структуру и две заданные контрольные суммы, а затем вызывает Inno Setup. Сначала можно выполнить ту же команду с `-VerifyOnly` (в этом режиме компилятор не нужен):

```powershell
.\packaging\Release.ps1 -PayloadPath C:\path\to\verified-payload `
    -ExpectedAppSha256 <sha256-приложения> `
    -ExpectedBridgeInventorySha256 <sha256-описи-моста> `
    -InnoCompilerPath C:\path\to\ISCC.exe
```

Берите ожидаемые суммы из записи проверенной сборки, а не вычисляйте их из неизвестного пакета. Проверка структуры и описи не заменяет проверку мостовых файлов и живой тест. Новый установщик получает собственный `SHA256SUMS.txt`; файл опубликованного релиза не заменяйте.
