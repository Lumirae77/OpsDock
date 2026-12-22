# Подключение OpsDock к нейросети — один раз

## Codex (локальный компьютер Windows)

1. Распакуй сборку OpsDock в постоянную папку, не перемещай её после подключения.
2. Дважды щёлкни **Connect-MCP.cmd** в папке кандидата. Приложение пока запускать не обязательно. Скрипт подготовит отдельный профиль кандидата, покажет одну строку подключения и не изменит настройки Codex сам.
3. Открой PowerShell, скопируй показанную команду целиком и нажми Enter. Если ранее добавлял MCP с тем же именем и другим путём, замени только его через настройку клиента (не трогай другие серверы). Запусти/перезапусти локальный клиент Codex. Подключение выполняется один раз для данной папки приложения и профиля.
4. Теперь запусти **RunCandidate.cmd**. В OpsDock выбери область, режим ChatGPT MCP и подготовь сеанс (Armed). Скажи нейросети: «Начни управление через OpsDock».
5. Модель вызывает semantic_status и semantic_start, видит разрешённые элементы и управляет ими. Картинка доступна только при отдельно включённом в OpsDock показе экрана. Stop прекращает сеанс, но не удаляет подключение. Следующий сеанс начинается после нового локального разрешения, без повторного добавления MCP.

Если приложение не запущено, semantic_status сообщает app_offline. Список инструментов доступен и без приложения, но управления нет.

## Другой локальный профиль / установленная версия

В PowerShell из папки с Connect-MCP.ps1:

```powershell
.\Connect-MCP.ps1 -ServerExe "C:\OpsDock\SemanticMcp\OpsDock.SemanticMcp.exe"
```

По умолчанию профиль `%LOCALAPPDATA%\OpsDockV2-ScreenView`. Если запускаешь приложение с `OPSDOCK_DATA_HOME`, используй тот же путь в скрипте или передай `-ProfileRoot "C:\MyProfile"`. Файл `data\semantic-connection.json` внутри профиля содержит только постоянный случайный идентификатор соединения, не согласие на управление. Повторный запуск скрипта сохраняет тот же идентификатор. Повреждённый файл не перезаписывается автоматически.

## ChatGPT Desktop (персональный плагин, если клиент поддерживает локальный исполнитель)

В PowerShell в папке кандидата:

```powershell
.\Connect-MCP.cmd -PluginZip "OpsDock-Personal.zip"
```

В клиенте с поддержкой личных локальных плагинов выбери Upload Plugin Archive и этот ZIP. Архив содержит локальный сервер, подключение и управляющий skill. Не публикуй и не пересылай его. Плагин можно импортировать до запуска OpsDock. Повторный импорт нужен лишь при смене версии серверного executable или профиля, а не для каждого сеанса. Поддержка локального stdio в конкретных ChatGPT Free/Desktop профилях не доказана; обычный Web не читает локальный config. Если импорта нет, используй проверяемый локальный Codex как отдельный клиент, не меняй Plus-профиль.

В архиве ровно пять файлов: `plugin.json`, `mcp.json`, `server/OpsDock.SemanticMcp.exe`, `skills/opsdock-control/SKILL.md`, `skills/opsdock-control/agents/openai.yaml`. Skill объясняет безопасный старт, сообщения через semantic_report, обновление observe перед действием, отдельное локальное разрешение демонстрации и отзыв через Stop. Локальный голосовой режим не открывает MCP-доступ. Секреты и приватное содержимое в отчёты не включать.

Проверка ZIP после генерации: `python Check-Plugin.py "OpsDock-Personal.zip"`. Проверяется точный состав, корректность метаданных, локальный stdio, формат имени канала и skill.

Документация: https://developers.openai.com/plugins/build/plugins , https://developers.openai.com/plugins/deploy/desktop-only.

## Natural language workflow (QA 0.3.1)

Use ordinary action requests when OpsDock is available in the client. If the plugin is absent in a new chat, select it (for example via @) or complete the client connection setup first; automatic selection is not guaranteed. The ZIP now also includes skills/opsdock-control/agents/openai.yaml. No new-app launch or shell capability exists. See docs/NATURAL-LANGUAGE-WORKFLOW-20261223.md for scope, acceptance and future launch design. Web deployment is not changed by this branch.
