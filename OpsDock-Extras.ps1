# OpsDock 1.6.0 — unofficial Windows control panel for Desktop Commander Remote.
$dialogThemeSource = @'
using System;
using System.Runtime.InteropServices;
public static class OpsDockDialogTheme {
    [DllImport("dwmapi.dll", SetLastError=true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    public static bool SetDarkTitleBar(IntPtr hwnd, bool dark) {
        if (hwnd == IntPtr.Zero) return false;
        int value = dark ? 1 : 0;
        int hr = DwmSetWindowAttribute(hwnd, 20, ref value, sizeof(int));
        if (hr != 0) hr = DwmSetWindowAttribute(hwnd, 19, ref value, sizeof(int));
        return hr == 0;
    }
}
'@
try { Add-Type -TypeDefinition $dialogThemeSource -ErrorAction Stop } catch {}

function Set-DialogTheme($dialog) {
    $state = Get-ThemeState
    if ($state.Light) {
        $script:DialogBg = '#F3F5FA'; $script:DialogSurface = '#FFFFFF'
        $script:DialogText = '#202634'; $script:DialogMuted = '#687489'
        $script:DialogLine = '#D7DFEA'
    } else {
        $script:DialogBg = '#171D2A'; $script:DialogSurface = '#263449'
        $script:DialogText = '#E9EFF8'; $script:DialogMuted = '#9CAAC0'
        $script:DialogLine = '#46556D'
    }
    $dialog.Background = Brush $script:DialogBg
    $dialogTitleBarDark = [bool](-not $state.Light)
    $dialog.Add_SourceInitialized({
        param($sender, $eventArgs)
        try {
            $interop = [System.Windows.Interop.WindowInteropHelper]::new($sender)
            $handle = $interop.Handle
            [void][OpsDockDialogTheme]::SetDarkTitleBar($handle,$dialogTitleBarDark)
        } catch { Log ('Dialog titlebar theme error: ' + $_.Exception.Message) }
    }.GetNewClosure())
}
$script:SettingsPath = Join-Path $script:AppDir 'Settings.json'
$script:CommanderConfigPath = Join-Path $env:USERPROFILE '.claude-server-commander\config.json'
$script:ToolHistoryPath = Join-Path $env:USERPROFILE '.claude-server-commander\tool-history.jsonl'
$script:AppSettings = @{
    ThemeMode = 'System'
    AccentMode = 'System'
    AccentHex = '#3979D6'
    WindowWidth = 760
    WindowHeight = 800
}
try {
    if (Test-Path -LiteralPath $script:SettingsPath) {
        $saved = Get-Content -LiteralPath $script:SettingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($property in $saved.PSObject.Properties) { $script:AppSettings[$property.Name] = $property.Value }
    }
} catch { Log ('Settings load warning: ' + $_.Exception.Message) }

function Save-AppSettings {
    try {
        $json = ConvertTo-Json -InputObject $script:AppSettings -Depth 4
        $temp = $script:SettingsPath + '.tmp'
        [IO.File]::WriteAllText($temp,$json,[Text.UTF8Encoding]::new($true))
        Move-Item -LiteralPath $temp -Destination $script:SettingsPath -Force
    } catch { Log ('Settings save error: ' + $_.Exception.Message) }
}

function Get-ThemeState {
    # Reload only appearance preferences so external changes are reflected by the 15s theme timer.
    try {
        if (Test-Path -LiteralPath $script:SettingsPath) {
            $saved = Get-Content -LiteralPath $script:SettingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($name in @('ThemeMode','AccentMode','AccentHex')) {
                $property = $saved.PSObject.Properties[$name]
                if ($property) { $script:AppSettings[$name] = $property.Value }
            }
        }
    } catch { }
    $personal = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' -ErrorAction SilentlyContinue
    $dwm = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\DWM' -ErrorAction SilentlyContinue
    $systemLight = ($null -ne $personal.AppsUseLightTheme -and [int]$personal.AppsUseLightTheme -eq 1)
    $light = switch ([string]$script:AppSettings.ThemeMode) {
        'Light' { $true }
        'Dark' { $false }
        default { $systemLight }
    }
    $raw = [uint32]$dwm.AccentColor
    if ($raw -eq 0 -or $raw -eq [uint32]::MaxValue) { $raw = [uint32]0xFFD77800 }
    $systemAccent = '#{0:X2}{1:X2}{2:X2}' -f [int]($raw -band 255),[int](($raw -shr 8) -band 255),[int](($raw -shr 16) -band 255)
    $accent = switch ([string]$script:AppSettings.AccentMode) {
        'Blue' { '#3979D6' }
        'Purple' { '#9277F2' }
        'Cyan' { '#27B8D5' }
        'Emerald' { '#35B889' }
        'Rose' { '#D86A9B' }
        'Orange' { '#D98B45' }
        'Custom' { [string]$script:AppSettings.AccentHex }
        default { $systemAccent }
    }
    if ($accent -notmatch '^#[0-9A-Fa-f]{6}$') { $accent = $systemAccent }
    return @{ Light=$light; Accent=$accent; Key=("$light|$accent|$($script:AppSettings.ThemeMode)|$($script:AppSettings.AccentMode)") }
}

function Position-PanelOnPrimaryScreen {
    $screen = [System.Windows.Forms.Screen]::PrimaryScreen
    if (-not $screen) { throw 'Primary display is unavailable.' }
    $bounds = $screen.Bounds
    $dpi = [System.Windows.Media.VisualTreeHelper]::GetDpi($window).DpiScaleX
    if ($dpi -le 0) { $dpi = 1.0 }
    $width = [System.Windows.SystemParameters]::PrimaryScreenWidth / $dpi
    $height = [System.Windows.SystemParameters]::PrimaryScreenHeight / $dpi
    $window.WindowStartupLocation = [System.Windows.WindowStartupLocation]::Manual
    $window.Width = [Math]::Min([double]$script:AppSettings.WindowWidth,$width - 24)
    $window.Height = [Math]::Min([double]$script:AppSettings.WindowHeight,$height - 24)
    $window.Left = [Math]::Max(0,($width - $window.Width) / 2)
    $window.Top = [Math]::Max(0,($height - $window.Height) / 2)
    Log ('Panel positioned: ' + $window.Left + ',' + $window.Top + ' size=' + $window.Width + 'x' + $window.Height + ' dpi=' + $dpi + ' screen=' + $bounds)
}

function Set-Autostart([bool]$Enabled) {
    if ($Enabled) {
        $wsh = New-Object -ComObject WScript.Shell
        $lnk = $wsh.CreateShortcut($script:StartupPath)
        $lnk.TargetPath = Join-Path $env:WINDIR 'System32\wscript.exe'
        $lnk.Arguments = '"' + $script:VbsPath + '"'
        $lnk.WorkingDirectory = $script:AppDir
        $lnk.Description = 'OpsDock'
        $lnk.IconLocation = $script:IconPath + ',0'
        $lnk.Save()
        Log 'Autostart enabled from Settings'
    } else {
        Remove-Item -LiteralPath $script:StartupPath -Force -ErrorAction SilentlyContinue
        Log 'Autostart disabled from Settings'
    }
}

function Update-OperationsDisplay {
    try {
        if (-not (Test-Path -LiteralPath $script:CommanderConfigPath)) {
            $opsCount.Text = '—'
            $opsSubtitle.Text = 'Ожидание статистики агента…'
            $opsUpdated.Text = 'ОЖИДАНИЕ'
            $opsLiveDot.Fill = Brush '#D69A33'
            return
        }

        # Read the local agent counter directly. No account percentage or estimate is used.
        $rawConfig = [IO.File]::ReadAllText($script:CommanderConfigPath,[Text.Encoding]::UTF8)
        $cfg = $rawConfig | ConvertFrom-Json -ErrorAction Stop
        $stats = $cfg.usageStats
        if (-not $stats) {
            $opsCount.Text = '—'
            $opsSubtitle.Text = 'Статистика пока не создана'
            $opsUpdated.Text = 'ОЖИДАНИЕ'
            $opsLiveDot.Fill = Brush '#D69A33'
            return
        }

        $total = [Math]::Max(0,[long]$stats.totalToolCalls)
        $ok = [Math]::Max(0,[long]$stats.successfulCalls)
        $failed = [Math]::Max(0,[long]$stats.failedCalls)
        $sessions = [Math]::Max(0,[long]$stats.totalSessions)

        $opsCount.Text = ('{0:N0}' -f $total)
        $opsSubtitle.Text = ('{0:N0} успешно  ·  {1:N0} ошибок  ·  {2:N0} сессий' -f $ok,$failed,$sessions)
        $updatedAt = Get-Date -Format 'HH:mm:ss'
        $opsUpdated.Text = ('ОБНОВЛЕНО ' + $updatedAt)
        $opsLiveDot.Fill = Brush '#42D69A'
        $opsLiveTag.Text = 'LIVE · 3 СЕК'

        $successRate = if ($total -gt 0) { 100.0 * $ok / $total } else { 0 }
        $categorySummary = 'Файлы: {0:N0} | Терминал: {1:N0} | Изменения: {2:N0} | Поиск: {3:N0} | Процессы: {4:N0}' -f [long]$stats.filesystemOperations,[long]$stats.terminalOperations,[long]$stats.editOperations,[long]$stats.searchOperations,[long]$stats.processOperations
        $opsCard.ToolTip = ('Точный локальный счётчик: {0:N0}; успешность {1:N2}%; {2}. Последнее обновление: {3}. Нажми для подробностей.' -f $total,$successRate,$categorySummary,$updatedAt)
        $opsLiveBadge.ToolTip = 'Счётчик перечитывает локальную статистику агента каждые 3 секунды.'
        $script:LastOperationStats = $stats
        $script:LastOperationsError = ''
    } catch {
        $opsLiveDot.Fill = Brush '#D69A33'
        $opsUpdated.Text = 'НЕТ СВЯЗИ'
        if ($script:LastOperationStats) {
            $opsSubtitle.Text = 'Не удалось обновить · показано последнее значение'
        } else {
            $opsCount.Text = '—'
            $opsSubtitle.Text = 'Не удалось прочитать статистику агента'
        }
        if ($script:LastOperationsError -ne $_.Exception.Message) {
            Log ('Operations statistics error: ' + $_.Exception.Message)
            $script:LastOperationsError = $_.Exception.Message
        }
    }
}

function Show-OperationsDetails {
    Update-OperationsDisplay
    $st = $script:LastOperationStats
    if (-not $st) { return }
    $lines = @(
        'DESKTOP COMMANDER — ТОЧНАЯ ЛОКАЛЬНАЯ СТАТИСТИКА','',
        ('Всего операций: {0:N0}' -f [long]$st.totalToolCalls),
        ('Успешно: {0:N0}' -f [long]$st.successfulCalls),
        ('Ошибок: {0:N0}' -f [long]$st.failedCalls),
        ('Успешность: {0:N2}%' -f $(if ([long]$st.totalToolCalls -gt 0) { 100.0 * [long]$st.successfulCalls / [long]$st.totalToolCalls } else { 0 })),
        ('Сессий: {0:N0}' -f [long]$st.totalSessions),'',
        'ПО КАТЕГОРИЯМ',
        ('Файловые операции: {0:N0}' -f [long]$st.filesystemOperations),
        ('Терминал: {0:N0}' -f [long]$st.terminalOperations),
        ('Редактирование: {0:N0}' -f [long]$st.editOperations),
        ('Поиск: {0:N0}' -f [long]$st.searchOperations),
        ('Настройки: {0:N0}' -f [long]$st.configOperations),
        ('Процессы: {0:N0}' -f [long]$st.processOperations),'',
        'ЧАСТО ИСПОЛЬЗУЕМЫЕ ИНСТРУМЕНТЫ'
    )
    foreach ($entry in $st.toolCounts.PSObject.Properties | Sort-Object Value -Descending | Select-Object -First 10) {
        $lines += ('{0}: {1:N0}' -f $entry.Name,[long]$entry.Value)
    }
    $dialog = New-Object System.Windows.Window
    $dialog.Title = 'Операции Desktop Commander'; $dialog.Owner = $window
    $dialog.WindowStartupLocation = 'CenterOwner'; $dialog.Width = 500; $dialog.Height = 560
    $dialog.MinWidth = 440; $dialog.MinHeight = 420; Set-DialogTheme $dialog
    $box = New-Object System.Windows.Controls.TextBox
    $box.Text = $lines -join [Environment]::NewLine
    $box.IsReadOnly = $true; $box.AcceptsReturn = $true; $box.TextWrapping = 'Wrap'
    $box.VerticalScrollBarVisibility = 'Auto'; $box.BorderThickness = [System.Windows.Thickness]::new(0)
    $box.Background = Brush $script:DialogBg; $box.Foreground = Brush $script:DialogText
    $box.FontFamily = 'Consolas'; $box.FontSize = 12; $box.Padding = [System.Windows.Thickness]::new(18)
    $dialog.Content = $box
    [void]$dialog.ShowDialog()
}

function Show-Settings {
    $state = Get-ThemeState
    $d = New-Object System.Windows.Window
    $d.Title = 'Настройки OpsDock'; $d.Owner = $window
    $d.WindowStartupLocation = 'CenterOwner'; $d.Width = 560; $d.Height = 520
    $d.MinWidth = 500; $d.MinHeight = 460; $d.ResizeMode = 'NoResize'; Set-DialogTheme $d
    $p = New-Object System.Windows.Controls.StackPanel
    $p.Margin = [System.Windows.Thickness]::new(24); $d.Content = $p
    $h = New-Object System.Windows.Controls.TextBlock
    $h.Text = 'Настройки приложения'; $h.FontSize = 21; $h.FontWeight = 'SemiBold'
    $h.Foreground = Brush $script:DialogText; $h.Margin = [System.Windows.Thickness]::new(0,0,0,5)
    [void]$p.Children.Add($h)
    $sub = New-Object System.Windows.Controls.TextBlock
    $sub.Text = 'Внешний вид, поведение и запуск'; $sub.Foreground = Brush $script:DialogMuted
    $sub.Margin = [System.Windows.Thickness]::new(0,0,0,20); [void]$p.Children.Add($sub)
    $tl = New-Object System.Windows.Controls.TextBlock
    $tl.Text = 'ТЕМА'; $tl.Foreground = Brush $script:DialogMuted; $tl.FontSize = 10
    $tl.Margin = [System.Windows.Thickness]::new(0,0,0,6); [void]$p.Children.Add($tl)
    $theme = New-Object System.Windows.Controls.ComboBox
    @('Как в системе','Тёмная','Светлая') | ForEach-Object { [void]$theme.Items.Add($_) }
    $theme.SelectedIndex = switch ([string]$script:AppSettings.ThemeMode) { 'Dark' {1}; 'Light' {2}; default {0} }
    $theme.Height = 36; $theme.FontSize = 13; $theme.Background = Brush '#F3F5FA'
    $theme.Foreground = Brush '#202634'; $theme.BorderBrush = Brush '#D7DFEA'
    $theme.SetValue([System.Windows.Documents.TextElement]::ForegroundProperty,(Brush '#202634')); $theme.Margin = [System.Windows.Thickness]::new(0,0,0,16)
    [void]$p.Children.Add($theme)
    $al = New-Object System.Windows.Controls.TextBlock
    $al.Text = 'ЦВЕТОВОЙ АКЦЕНТ'; $al.Foreground = Brush $script:DialogMuted; $al.FontSize = 10
    $al.Margin = [System.Windows.Thickness]::new(0,0,0,6); [void]$p.Children.Add($al)
    $accent = New-Object System.Windows.Controls.ComboBox
    @('Как в системе','Синий','Фиолетовый','Циан','Изумрудный','Розовый','Оранжевый','Свой цвет…') | ForEach-Object { [void]$accent.Items.Add($_) }
    $accent.SelectedIndex = switch ([string]$script:AppSettings.AccentMode) {
        'Blue' {1}; 'Purple' {2}; 'Cyan' {3}; 'Emerald' {4}; 'Rose' {5}; 'Orange' {6}; 'Custom' {7}; default {0}
    }
    $accent.Height = 36; $accent.FontSize = 13; $accent.Background = Brush '#F3F5FA'
    $accent.Foreground = Brush '#202634'; $accent.BorderBrush = Brush '#D7DFEA'
    $accent.SetValue([System.Windows.Documents.TextElement]::ForegroundProperty,(Brush '#202634')); $accent.Margin = [System.Windows.Thickness]::new(0,0,0,14)
    [void]$p.Children.Add($accent)
    $auto = New-Object System.Windows.Controls.CheckBox
    $auto.Content = 'Запускать агент вместе с Windows'
    $auto.IsChecked = (Test-Path -LiteralPath $script:StartupPath)
    $auto.Foreground = Brush $script:DialogText; $auto.FontSize = 13
    $auto.Margin = [System.Windows.Thickness]::new(0,18,0,10); [void]$p.Children.Add($auto)
    $size = New-Object System.Windows.Controls.TextBlock
    $size.Text = ('Текущий размер: {0:0} × {1:0} DIP. Изменяй размер перетаскиванием границы окна.' -f $window.Width,$window.Height)
    $size.Foreground = Brush $script:DialogMuted; $size.TextWrapping = 'Wrap'
    $size.Margin = [System.Windows.Thickness]::new(0,0,0,22); [void]$p.Children.Add($size)
    $buttons = New-Object System.Windows.Controls.StackPanel
    $buttons.Orientation = 'Horizontal'; $buttons.HorizontalAlignment = 'Right'
    $save = New-Object System.Windows.Controls.Button
    $save.Content = 'Сохранить'; $save.MinWidth = 120; $save.Height = 38
    $save.Padding = [System.Windows.Thickness]::new(14,6,14,6)
    $save.Background = Brush $state.Accent; $save.Foreground = Brush 'White'
    $cancel = New-Object System.Windows.Controls.Button
    $cancel.Content = 'Отмена'; $cancel.MinWidth = 100; $cancel.Height = 38
    $cancel.Margin = [System.Windows.Thickness]::new(10,0,0,0)
    $cancel.Background = Brush $script:DialogSurface; $cancel.Foreground = Brush $script:DialogText
    [void]$buttons.Children.Add($save); [void]$buttons.Children.Add($cancel)
    [void]$p.Children.Add($buttons)
    $accent.Add_SelectionChanged({
        if ($accent.SelectedIndex -eq 7) {
            $cd = New-Object System.Windows.Forms.ColorDialog
            try {
                if ($cd.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
                    $script:AppSettings.AccentHex = '#{0:X2}{1:X2}{2:X2}' -f $cd.Color.R,$cd.Color.G,$cd.Color.B
                } else { $accent.SelectedIndex = 0 }
            } finally { $cd.Dispose() }
        }
    })
    $save.Add_Click({
        $script:AppSettings.ThemeMode = switch ($theme.SelectedIndex) { 1 {'Dark'}; 2 {'Light'}; default {'System'} }
        $script:AppSettings.AccentMode = switch ($accent.SelectedIndex) {
            1 {'Blue'}; 2 {'Purple'}; 3 {'Cyan'}; 4 {'Emerald'}; 5 {'Rose'}; 6 {'Orange'}; 7 {'Custom'}; default {'System'}
        }
        $script:AppSettings.WindowWidth = [int][Math]::Round($window.Width)
        $script:AppSettings.WindowHeight = [int][Math]::Round($window.Height)
        Save-AppSettings
        Set-Autostart ([bool]$auto.IsChecked)
        Apply-Theme
        $d.Close()
    })
    $cancel.Add_Click({ $d.Close() })
    [void]$d.ShowDialog()
}

function Show-FAQ {
    $state = Get-ThemeState
    $d = New-Object System.Windows.Window
    $d.Title = 'FAQ — OpsDock'; $d.Owner = $window
    $d.WindowStartupLocation = 'CenterOwner'; $d.Width = 680; $d.Height = 700
    $d.MinWidth = 540; $d.MinHeight = 480; Set-DialogTheme $d
    $scroll = New-Object System.Windows.Controls.ScrollViewer
    $scroll.VerticalScrollBarVisibility = 'Auto'
    $body = New-Object System.Windows.Controls.StackPanel
    $body.Margin = [System.Windows.Thickness]::new(26); $scroll.Content = $body; $d.Content = $scroll
    $h = New-Object System.Windows.Controls.TextBlock
    $h.Text = 'Частые вопросы'; $h.FontSize = 22; $h.FontWeight = 'SemiBold'
    $h.Foreground = Brush $script:DialogText; $h.Margin = [System.Windows.Thickness]::new(0,0,0,18)
    [void]$body.Children.Add($h)
    $items = @(
        @('Это официальный Desktop Commander?','Нет. OpsDock — независимая пользовательская панель Windows для запуска, контроля и отладки агента Desktop Commander Remote. Это не оригинальное приложение, оно не разработано и не поддерживается командой Desktop Commander и не связано с ней.'),
        @('Что такое OpsDock?','OpsDock — независимая неофициальная панель Windows для Desktop Commander Remote. Она помогает запускать, останавливать и перезапускать агент, следить за подключением и процессами, смотреть живую ленту операций и точную локальную статистику, открывать журналы, диагностировать сбои и менять настройки. Это не оригинальное приложение Desktop Commander, не связано с его разработчиками и не выдаёт себя за их продукт.'),
        @('Что делает приложение?','OpsDock — неофициальная пользовательская панель для Desktop Commander Remote: статус агента, запуск/остановка, точная статистика операций и диагностика.'),
        @('Что считает счётчик операций?','Локальная статистика Desktop Commander: общее число вызовов, успехи, ошибки, сессии и разбивка по категориям. Обновляется каждые 3 секунды.'),
        @('Что показывает блок активности?','Последние действия Desktop Commander: чтение и запись файлов, поиск, редактирование, запуск команд и работа с процессами. Обновляется каждые 3 секунды; содержимое файлов и вывод процессов не показываются, чувствительные значения маскируются. Значки статуса различают завершённые действия, выполняющиеся задачи и ошибки.'),
        @('Насколько актуален счётчик?','Он показывает точное накопительное количество вызовов локального агента и перечитывает статистику каждые 3 секунды. Это не месячный лимит аккаунта.'),
        @('Как включить автозапуск?','Открой ⚙ Настройки и включи «Запускать агент вместе с Windows».'),
        @('Как поменять тему и цвет?','В настройках выбери системную/тёмную/светлую тему и акцент «Как в системе», готовый цвет или собственный.'),
        @('Можно ли изменить размер окна?','Да. Перетаскивай границу или угол окна. Размер сохраняется между запусками.'),
        @('Что делает команда запуска?','Получает официальный Windows launcher Desktop Commander с GitHub и выполняет его в PowerShell. Панель не мониторит CPU, RAM, диски или температуры.'),
        @('Где искать ошибки?','Создай отчёт через «Диагностика», открой журнал агента через трей или DesktopCommander.log в папке приложения.'),
        @('Почему агент не подключается?','Проверь интернет, Node.js/npx и RemoteAgent.log. Создай отчёт диагностики и проверь ошибки запуска и оставшиеся процессы.'),
        @('Где хранятся настройки?','%LOCALAPPDATA%\DesktopCommanderRemote\Settings.json. Ярлык автозапуска находится в папке Startup Windows.')
    )
    foreach ($item in $items) {
        $q = New-Object System.Windows.Controls.TextBlock
        $q.Text = $item[0]; $q.FontSize = 14; $q.FontWeight = 'SemiBold'
        $q.Foreground = Brush $state.Accent; $q.Margin = [System.Windows.Thickness]::new(0,10,0,4)
        $a = New-Object System.Windows.Controls.TextBlock
        $a.Text = $item[1]; $a.FontSize = 12; $a.Foreground = Brush $script:DialogText
        $a.TextWrapping = 'Wrap'; $a.Margin = [System.Windows.Thickness]::new(0,0,0,8)
        [void]$body.Children.Add($q); [void]$body.Children.Add($a)
    }
    [void]$d.ShowDialog()
}

function Copy-LauncherCommand {
    try {
        [System.Windows.Clipboard]::SetText('irm -ErrorAction Stop https://raw.githubusercontent.com/wonderwhy-er/DesktopCommanderMCP/main/scripts/remote/remote-windows.ps1 | iex')
        Log 'Launcher command copied'
        $copyCommand.Content = 'Скопировано'
    } catch { Log ('Copy command error: ' + $_.Exception.Message) }
}


function Update-CommandFeed {
    try {
        if (-not (Test-Path -LiteralPath $script:ToolHistoryPath)) {
            $commandFeed.Text = 'Ожидание истории операций Desktop Commander…'
            return
        }
        $rawLines = @(Get-Content -LiteralPath $script:ToolHistoryPath -Tail 120 -ErrorAction Stop)
        $items = New-Object System.Collections.Generic.List[string]
        foreach ($raw in $rawLines) {
            if ([string]::IsNullOrWhiteSpace($raw)) { continue }
            try { $entry = $raw | ConvertFrom-Json -ErrorAction Stop } catch { continue }
            $name = [string]$entry.toolName
            # Keep all tool types, not only shell starts: the feed is a live activity timeline.
            $toolArgs = $entry.arguments
            $stamp = ''
            try { $stamp = ([DateTime]::Parse([string]$entry.timestamp)).ToLocalTime().ToString('HH:mm:ss') } catch {}
            $description = ''
            $command = ''
            switch ($name) {
                'start_process' {
                    $command = [string]$toolArgs.command
                    $description = 'PowerShell: выполнение команды'
                    if ($command -match '(?i)unittest|pytest|py_compile') { $description = 'Проверка и тестирование кода' }
                    elseif ($command -match '(?i)Start-Process') { $description = 'Запуск приложения или процесса' }
                    elseif ($command -match '(?i)Stop-Process|taskkill') { $description = 'Остановка процесса' }
                    elseif ($command -match '(?i)Copy-Item') { $description = 'Создание резервной копии' }
                    elseif ($command -match '(?i)Get-Content|Select-String') { $description = 'Чтение данных и диагностика' }
                    elseif ($command -match '(?i)Set-Content|Add-Content') { $description = 'Запись данных' }
                    $command = $command -replace '(?i)(api[_-]?hash|api[_-]?key|token|password|secret)\s*[:=]\s*[^;\s,]+','$1=***'
                    $command = $command -replace '(?i)(Bearer\s+)[A-Za-z0-9._~+/-]+','$1***'
                    $command = $command -replace '(?i)(--(?:token|password|api-hash)\s+)\S+','$1***'
                    $command = $command -replace '\b[0-9a-fA-F]{40,}\b','[скрыто]'
                    $command = $command -replace '[\r\n]+',' ; '
                    $command = $command -replace '\s{2,}',' '
                    if ($command.Length -gt 176) { $command = $command.Substring(0,173) + '…' }
                }
                'read_file' { $description = 'Чтение файла'; $command = Split-Path -Leaf ([string]$toolArgs.path) }
                'write_file' { $description = 'Создание или перезапись файла'; $command = Split-Path -Leaf ([string]$toolArgs.path) }
                'edit_block' { $description = 'Точечное редактирование'; $command = Split-Path -Leaf ([string]$toolArgs.file_path) }
                'list_directory' { $description = 'Просмотр каталога'; $command = Split-Path -Leaf ([string]$toolArgs.path) }
                'read_multiple_files' {
                    $description = 'Чтение нескольких файлов'
                    $count = 0
                    try { $count = @($toolArgs.paths).Count } catch {}
                    $command = if ($count) { "$count файла(ов)" } else { 'пакетное чтение' }
                }
                'create_directory' { $description = 'Создание папки'; $command = Split-Path -Leaf ([string]$toolArgs.path) }
                'move_file' {
                    $description = 'Перемещение или переименование'
                    $from = Split-Path -Leaf ([string]$toolArgs.source)
                    $to = Split-Path -Leaf ([string]$toolArgs.destination)
                    $command = if ($from -or $to) { "$from → $to" } else { 'файловая операция' }
                }
                'get_file_info' { $description = 'Информация о файле'; $command = Split-Path -Leaf ([string]$toolArgs.path) }
                'read_process_output' { $description = 'Получение текущего вывода процесса'; $command = 'PID ' + [string]$toolArgs.pid }
                'interact_with_process' { $description = 'Взаимодействие с процессом'; $command = 'PID ' + [string]$toolArgs.pid }
                'get_config' { $description = 'Проверка конфигурации агента'; $command = 'локальные настройки' }
                'set_config_value' { $description = 'Изменение настроек агента'; $command = [string]$toolArgs.key }
                'get_usage_stats' { $description = 'Обновление статистики операций'; $command = 'usageStats' }
                'start_search' { $description = if ([string]$toolArgs.searchType -eq 'content') { 'Поиск по содержимому' } else { 'Поиск файлов' }; $command = [string]$toolArgs.pattern; if (-not $command) { $command = [string]$toolArgs.filePattern } }
                'get_more_search_results' { $description = 'Получение следующих результатов поиска'; $command = 'следующая страница' }
                'stop_search' { $description = 'Остановка поиска'; $command = [string]$toolArgs.searchId }
                'list_searches' { $description = 'Проверка активных поисков'; $command = 'список поисков' }
                'get_recent_tool_calls' { $description = 'Обновление истории операций'; $command = 'последние вызовы' }
                'list_processes' { $description = 'Проверка запущенных процессов'; $command = 'process snapshot' }
                'force_terminate' { $description = 'Завершение процесса'; $command = 'PID ' + [string]$toolArgs.pid }
                'kill_process' { $description = 'Завершение процесса'; $command = 'PID ' + [string]$toolArgs.pid }
                'get_tool_result' { $description = 'Получение результата фоновой операции'; $command = 'асинхронный вызов' }
                'list_devices' { $description = 'Проверка подключённых устройств'; $command = 'список устройств' }
                'who_am_i' { $description = 'Проверка состояния подключения'; $command = 'статус аккаунта и лимитов' }
                'read_pdf' { $description = 'Чтение PDF'; $command = Split-Path -Leaf ([string]$toolArgs.path) }
                'write_pdf' { $description = 'Создание или изменение PDF'; $command = Split-Path -Leaf ([string]$toolArgs.path) }
                default { $description = 'Операция Desktop Commander'; $command = $name }
            }
            if ($name -eq 'start_process') {
                $command = $command -replace '(?i)(api[_-]?hash|api[_-]?key|token|password|secret)\s*[:=]\s*[^;\s,]+','$1=***'
                $command = $command -replace '(?i)(Bearer\s+)[A-Za-z0-9._~+/-]+','$1***'
                $command = $command -replace '(?i)(--(?:token|password|api-hash|api-key)\s+)\S+','$1***'
                $command = $command -replace '(?i)(-?(?:TG_API_HASH|TG_API_ID|OPENAI_API_KEY)\s*=\s*)[^;\s]+','$1***'
                $command = $command -replace '\b[0-9a-fA-F]{40,}\b','[скрыто]'
                $command = $command -replace '[\r\n]+',' ; '
                $command = $command -replace '\s{2,}',' '
            }
            if ($command.Length -gt 150) { $command = $command.Substring(0,147) + '…' }

            # History output is an object; inspect its actual text and remote status.
            $rawOutput = ''
            try {
                $outputParts = @($entry.output.content | ForEach-Object {
                    if ($_.text) { [string]$_.text }
                })
                $rawOutput = $outputParts -join ' '
            } catch {}
            $structuredState = ''
            try { $structuredState = [string]$entry.output.structuredContent.status } catch {}
            $state = 'готово'
            if ($structuredState -match '^(?i:running|pending|executing)$' -or
                $rawOutput -match '(?i)Status:\s*(RUNNING|PENDING)|Process is running|Process started with PID|still running on') {
                $state = 'выполняется'
            } elseif ($structuredState -match '^(?i:error|failed)$' -or
                $rawOutput -match '(?im)^\s*(?:Error:|Tool error:|Traceback \(most recent call last\):)|Process completed with exit code [1-9]\d*|\[(?:DENIED|NOT_FOUND)\]') {
                $state = 'ошибка'
            } elseif ([string]::IsNullOrWhiteSpace($rawOutput)) {
                $state = 'вызов'
            }

            $items.Add(('{0}  [{1}] {2}' -f $stamp,$state,$description))
            if ($command) { $items.Add(('    ' + $command)) }
        }
        $view = @($items | Select-Object -Last 14)
        $text = if ($view.Count) { $view -join [Environment]::NewLine } else { 'Ожидание активности Desktop Commander…' }
        if ($commandFeed.Text -ne $text) {
            $commandFeed.Text = $text
            $commandFeed.CaretIndex = $commandFeed.Text.Length
            $commandFeed.ScrollToEnd()
        }
        $commandFeed.ToolTip = ('Показывает последние действия Desktop Commander: файлы, правки, поиск, команды и процессы. Обновляется каждые 3 секунды. ✓ — завершено; ⟳ — выполняется; ! — ошибка. Содержимое файлов, вывод процессов и секреты не отображаются.')
    } catch {
        if ($script:LastCommandFeedError -ne $_.Exception.Message) {
            Log ('Command feed read error: ' + $_.Exception.Message)
            $script:LastCommandFeedError = $_.Exception.Message
        }
    }
}