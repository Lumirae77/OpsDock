param([switch]$Show,[switch]$AutoStart)

$ErrorActionPreference = 'Stop'

# Give the panel a stable Windows taskbar identity instead of inheriting PowerShell's.
$appIdentitySource = @'
using System;
using System.Runtime.InteropServices;
public static class OpsDockTaskbarIdentity {
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
'@
try {
    Add-Type -TypeDefinition $appIdentitySource -ErrorAction Stop
    [void][OpsDockTaskbarIdentity]::SetCurrentProcessExplicitAppUserModelID('Lumirae.OpsDock')
} catch {}

# Enable true per-monitor DPI awareness before WPF/WinForms assemblies are loaded.
$dpiSource = @'
using System;
using System.Runtime.InteropServices;
public static class DesktopCommanderDpi {
    [DllImport("user32.dll", SetLastError=true)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("shcore.dll")]
    private static extern int SetProcessDpiAwareness(int value);
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();
    public static string Enable() {
        try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return "PerMonitorV2"; } catch {}
        try { if (SetProcessDpiAwareness(2) == 0) return "PerMonitor"; } catch {}
        try { if (SetProcessDPIAware()) return "SystemAware"; } catch {}
        return "ExistingOrUnsupported";
    }
}
'@
try { Add-Type -TypeDefinition $dpiSource -ErrorAction Stop } catch {}
try { $script:DpiMode = [DesktopCommanderDpi]::Enable() } catch { $script:DpiMode = 'Unknown' }

$acrylicSource = @"
using System;
using System.Runtime.InteropServices;

public static class DesktopCommanderAcrylic {
    [StructLayout(LayoutKind.Sequential)]
    private struct ACCENT_POLICY {
        public int AccentState;
        public uint AccentFlags;
        public uint GradientColor;
        public uint AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWCOMPOSITIONATTRIBDATA {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll", SetLastError=true)]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WINDOWCOMPOSITIONATTRIBDATA data);

    [DllImport("dwmapi.dll", SetLastError=true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static string LastApplyStatus { get; private set; }
    public static string LastCornerStatus { get; private set; }

    public static bool Apply(IntPtr hwnd, byte alpha, byte red, byte green, byte blue, bool dark) {
        if (hwnd == IntPtr.Zero) {
            LastApplyStatus = "HWND is zero";
            return false;
        }

        // Match iNKORE.UI.WPF.Modern Acrylic10Helper:
        // ACCENT_ENABLE_ACRYLICBLURBEHIND, WCA_ACCENT_POLICY (19).
        uint gradient = ((uint)alpha << 24) | ((uint)blue << 16) | ((uint)green << 8) | red;
        ACCENT_POLICY policy = new ACCENT_POLICY {
            AccentState = 4,
            AccentFlags = 0,
            GradientColor = gradient,
            AnimationId = 0
        };

        IntPtr memory = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(ACCENT_POLICY)));
        try {
            Marshal.StructureToPtr(policy, memory, false);
            WINDOWCOMPOSITIONATTRIBDATA data = new WINDOWCOMPOSITIONATTRIBDATA {
                Attribute = 19,
                Data = memory,
                SizeOfData = Marshal.SizeOf(typeof(ACCENT_POLICY))
            };
            int result = SetWindowCompositionAttribute(hwnd, ref data);
            LastApplyStatus = String.Format("WCA_ACCENT_POLICY result={0}, lastError={1}, alpha={2}", result, Marshal.GetLastWin32Error(), alpha);
            return result != 0;
        } catch (Exception ex) {
            LastApplyStatus = ex.GetType().Name + ": " + ex.Message;
            return false;
        } finally {
            Marshal.FreeHGlobal(memory);
        }
    }

    public static bool ApplyDwmWindowCorners(IntPtr hwnd) {
        if (hwnd == IntPtr.Zero) {
            LastCornerStatus = "HWND is zero";
            return false;
        }

        // DWMWA_WINDOW_CORNER_PREFERENCE = 33; DWMWCP_ROUND = 2.
        // DWMWA_BORDER_COLOR = 34; DWMWA_COLOR_NONE = 0xFFFFFFFE.
        int cornerPreference = 2;
        int borderColor = unchecked((int)0xFFFFFFFE);
        int hrCorner = DwmSetWindowAttribute(hwnd, 33, ref cornerPreference, sizeof(int));
        int hrBorder = DwmSetWindowAttribute(hwnd, 34, ref borderColor, sizeof(int));

        LastCornerStatus = String.Format("DWM corners HRESULT=0x{0:X8}; border HRESULT=0x{1:X8}", hrCorner, hrBorder);
        return hrCorner == 0 && hrBorder == 0;
    }
}
"@
try { Add-Type -TypeDefinition $acrylicSource -ErrorAction Stop } catch {}
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase,System.Xaml,System.Windows.Forms,System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

$script:AppDir = $PSScriptRoot
$script:CmdPath = Join-Path $script:AppDir 'Start-DesktopCommander-Agent.cmd'
$script:IconPath = Join-Path $script:AppDir 'OpsDock.ico'
$script:IconPngPath = Join-Path $script:AppDir 'OpsDock.png'
$script:BuildIconPath = Join-Path $script:AppDir 'BuildOpsDockIcon.ps1'
$script:LogPath = Join-Path $script:AppDir 'OpsDock.log'
$script:AgentLogPath = Join-Path $script:AppDir 'RemoteAgent.log'
$script:StartupPath = Join-Path ([Environment]::GetFolderPath('Startup')) 'OpsDock.lnk'
$script:StartMenuPath = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\OpsDock.lnk'
$script:VbsPath = Join-Path $script:AppDir 'StartOpsDock.vbs'
$script:IsRunning = $false
$script:IsStarting = $false
$script:StartRequestedAt = $null
$script:StartPid = $null
$script:LastStartError = [string]::Empty
$script:WindowHandle = [IntPtr]::Zero
$script:IsMainHover = $false
$script:Exiting = $false
$script:ThemeKey = ''
$script:AccentHex = '#0078D7'

$script:MutexName = 'Local\OpsDockTray_1_6_0'
$script:ShowSignalName = 'Local\OpsDockTray_Show_1_6_0'
$script:Mutex = New-Object System.Threading.Mutex($false,$script:MutexName)
$script:MutexWasAbandoned = $false
$mutexOwned = $false
try {
    $mutexOwned = $script:Mutex.WaitOne(0)
} catch [System.Threading.AbandonedMutexException] {
    # The previous tray UI was force-closed. Windows grants ownership to this
    # thread while throwing AbandonedMutexException; keep ownership and recover.
    $mutexOwned = $true
    $script:MutexWasAbandoned = $true
}
if (-not $mutexOwned) {
    if ($Show) {
        try {
            $signal = [System.Threading.EventWaitHandle]::OpenExisting($script:ShowSignalName)
            $signal.Set() | Out-Null
            $signal.Dispose()
        } catch {}
    }
    exit
}
$script:ShowSignal = New-Object System.Threading.EventWaitHandle($false,[System.Threading.EventResetMode]::AutoReset,$script:ShowSignalName)

function T([string]$B64) {
    return [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($B64))
}
function Log([string]$Message) {
    try {
        Add-Content -LiteralPath $script:LogPath -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + '  ' + $Message) -Encoding UTF8
    } catch {}
}
if ($script:MutexWasAbandoned) { Log 'Recovered abandoned tray mutex from a previously terminated UI process' }
function Brush([string]$Hex) {
    return [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.ColorConverter]::ConvertFromString($Hex))
}
function AlphaHex([string]$Hex,[int]$Alpha) {
    $c = [System.Windows.Media.ColorConverter]::ConvertFromString($Hex)
    return ('#{0:X2}{1:X2}{2:X2}{3:X2}' -f $Alpha,$c.R,$c.G,$c.B)
}
function GradientBrush([string]$StartHex,[int]$StartAlpha,[string]$EndHex,[int]$EndAlpha) {
    $startColor = [System.Windows.Media.ColorConverter]::ConvertFromString((AlphaHex $StartHex $StartAlpha))
    $endColor = [System.Windows.Media.ColorConverter]::ConvertFromString((AlphaHex $EndHex $EndAlpha))
    $brush = [System.Windows.Media.LinearGradientBrush]::new()
    $brush.StartPoint = [System.Windows.Point]::new(0.0,0.0)
    $brush.EndPoint = [System.Windows.Point]::new(1.0,1.0)
    $brush.GradientStops.Add([System.Windows.Media.GradientStop]::new($startColor,0.0))
    $brush.GradientStops.Add([System.Windows.Media.GradientStop]::new($endColor,1.0))
    return $brush
}
function Get-ThemeState {
    $personal = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' -ErrorAction SilentlyContinue
    $dwm = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\DWM' -ErrorAction SilentlyContinue
    $light = ($null -ne $personal.AppsUseLightTheme -and [int]$personal.AppsUseLightTheme -eq 1)
    $raw = [uint32]$dwm.AccentColor
    if ($raw -eq 0 -or $raw -eq [uint32]::MaxValue) { $raw = [uint32]0xFFD77800 }
    # Windows stores DWM AccentColor as AABBGGRR.
    $r = [int]($raw -band 255)
    $g = [int](($raw -shr 8) -band 255)
    $b = [int](($raw -shr 16) -band 255)
    $accent = '#{0:X2}{1:X2}{2:X2}' -f $r,$g,$b
    return @{ Light=$light; Accent=$accent; Key=("$light|$accent") }
}
function Find-RemoteAgent {
    $found = @(Get-CimInstance Win32_Process -Filter "Name='node.exe'" |
        Where-Object { $_.CommandLine -and $_.CommandLine -match '(?i)desktop-commander[\\/]+dist[\\/]+index\.js[" ]+remote' } |
        Sort-Object CreationDate)
    if ($found.Count -gt 0) {
        try { return [System.Diagnostics.Process]::GetProcessById([int]$found[0].ProcessId) } catch {}
    }
    return $null
}
function Find-RemoteLauncher {
    $found = @(Get-CimInstance Win32_Process |
        Where-Object {
            ($_.Name -ieq 'cmd.exe' -and $_.CommandLine -and $_.CommandLine -like '*Start-DesktopCommander-Agent.cmd*') -or
            ($_.Name -ieq 'node.exe' -and $_.CommandLine -and $_.CommandLine -match '(?i)npx-cli\.js[" ]+--yes\s+@wonderwhy-er/desktop-commander@latest\s+remote')
        } |
        Sort-Object CreationDate)
    if ($found.Count -gt 0) {
        try { return [System.Diagnostics.Process]::GetProcessById([int]$found[0].ProcessId) } catch {}
    }
    return $null
}
function Start-Remote {
    $agent = Find-RemoteAgent
    if ($agent) { $script:IsRunning=$true; $script:IsStarting=$false; return $agent }
    if ($script:IsStarting) { return $null }
    $existing = Find-RemoteLauncher
    if ($existing) {
        $script:IsStarting=$true
        if (-not $script:StartRequestedAt) { $script:StartRequestedAt=Get-Date }
        return $existing
    }
    if (-not (Test-Path -LiteralPath $script:CmdPath)) { throw "Не найден загрузчик: $script:CmdPath" }
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $env:ComSpec
    $psi.Arguments = '/d /s /c ""' + $script:CmdPath + '""'
    $psi.WorkingDirectory = $script:AppDir
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
    $process = [System.Diagnostics.Process]::Start($psi)
    if (-not $process) { throw 'Windows не вернула процесс загрузчика.' }
    $script:IsStarting=$true
    $script:IsRunning=$false
    $script:StartRequestedAt=Get-Date
    $script:StartPid=$process.Id
    $script:LastStartError=''
    Log ('Remote start requested; launcher PID ' + $process.Id)
    return $process
}
function Stop-Remote {
    $deadline = (Get-Date).AddSeconds(8)

    do {
        $snapshot = Get-RemoteProcessSnapshot
        if ($snapshot.AgentCount -eq 0 -and $snapshot.LauncherCount -eq 0 -and $snapshot.NpxLauncherCount -eq 0) { break }

        # CMD and npx are not guaranteed to share a process tree. Terminate each
        # exact Desktop Commander launcher independently, then the agent itself.
        $launchersToStop = @($snapshot.Launchers) + @($snapshot.NpxLaunchers)
        if ($launchersToStop.Count -gt 0) {
            foreach ($item in $launchersToStop) {
                try {
                    $targetPid = [int]$item.ProcessId
                    & "$env:WINDIR\System32\taskkill.exe" /PID $targetPid /T /F 2>&1 | Out-Null
                    Log ('Remote launcher termination requested: PID ' + $targetPid + '; exit=' + $LASTEXITCODE)
                } catch {
                    Log ('Stop error for launcher PID ' + $item.ProcessId + ': ' + $_.Exception.Message)
                }
            }
        } elseif ($snapshot.AgentCount -gt 0) {
            foreach ($item in $snapshot.Agents) {
                try {
                    $targetPid = [int]$item.ProcessId
                    & "$env:WINDIR\System32\taskkill.exe" /PID $targetPid /T /F 2>&1 | Out-Null
                    Log ('Detached Remote Agent termination requested: PID ' + $targetPid + '; exit=' + $LASTEXITCODE)
                } catch {
                    Log ('Stop error for agent PID ' + $item.ProcessId + ': ' + $_.Exception.Message)
                }
            }
        }

        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)

    $snapshot = Get-RemoteProcessSnapshot
    if ($snapshot.AgentCount -gt 0 -or $snapshot.LauncherCount -gt 0 -or $snapshot.NpxLauncherCount -gt 0) {
        $remaining = @($snapshot.Launchers) + @($snapshot.NpxLaunchers) + @($snapshot.Agents)
        $pids = ($remaining | ForEach-Object { $_.ProcessId }) -join ', '
        $script:LastStartError = 'Не удалось полностью остановить агент. Остались PID: ' + $pids
        Log $script:LastStartError
        throw $script:LastStartError
    }

    $script:IsRunning=$false
    $script:IsStarting=$false
    $script:StartRequestedAt=$null
    $script:StartPid=$null
    $script:LastStartError=''
    Log 'Remote Agent stopped and verified: no CMD, NPX or Agent process remains'
}
function Get-RemoteProcessSnapshot {
    $all = @(Get-CimInstance Win32_Process -ErrorAction Stop)
    $agents = @($all | Where-Object {
        $_.Name -ieq 'node.exe' -and $_.CommandLine -and
        $_.CommandLine -match '(?i)desktop-commander[\\/]dist[\\/]index\.js[" ]+remote'
    })
    $launchers = @($all | Where-Object {
        $_.Name -ieq 'cmd.exe' -and $_.CommandLine -and
        $_.CommandLine -like '*Start-DesktopCommander-Agent.cmd*'
    })
    $npxLaunchers = @($all | Where-Object {
        $_.Name -ieq 'node.exe' -and $_.CommandLine -and
        $_.CommandLine -match '(?i)npx-cli\.js[" ]+--yes\s+@wonderwhy-er/desktop-commander@latest\s+remote'
    })
    return [pscustomobject]@{
        Agents = $agents
        Launchers = $launchers
        NpxLaunchers = $npxLaunchers
        AgentCount = $agents.Count
        LauncherCount = $launchers.Count
        NpxLauncherCount = $npxLaunchers.Count
    }
}
function Restart-Remote {
    Stop-Remote
    $deadline = (Get-Date).AddSeconds(8)
    do {
        $snapshot = Get-RemoteProcessSnapshot
        if ($snapshot.AgentCount -eq 0 -and $snapshot.LauncherCount -eq 0 -and $snapshot.NpxLauncherCount -eq 0) { break }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)

    if ($snapshot.AgentCount -gt 0 -or $snapshot.LauncherCount -gt 0 -or $snapshot.NpxLauncherCount -gt 0) {
        throw ('Не удалось полностью остановить агент. Остались PID: ' +
            ((@($snapshot.Launchers) + @($snapshot.NpxLaunchers) + @($snapshot.Agents) | ForEach-Object { $_.ProcessId }) -join ', '))
    }

    Start-Sleep -Milliseconds 300
    return Start-Remote
}
function New-DiagnosticsReport {
    $snapshot = Get-RemoteProcessSnapshot
    $node = Get-Command node.exe -ErrorAction SilentlyContinue
    $npx = Get-Command npx.cmd -ErrorAction SilentlyContinue
    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('DESKTOP COMMANDER REMOTE — DIAGNOSTICS')
    $lines.Add('OpsDock is an independent, unofficial Windows companion for Desktop Commander Remote. It is not the original application and is not affiliated with or endorsed by the upstream developers.')
    $lines.Add(('Created: ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')))
    $lines.Add(('Computer: ' + $env:COMPUTERNAME))
    $lines.Add(('OS: ' + $(if ($os) { $os.Caption + ' / build ' + $os.BuildNumber } else { 'unknown' })))
    $lines.Add('')
    $lines.Add('AGENT')
    $lines.Add(('Agent processes: ' + $snapshot.AgentCount))
    foreach ($item in $snapshot.Agents) {
        $lines.Add(('  PID {0} | Parent {1} | Started {2}' -f $item.ProcessId,$item.ParentProcessId,$item.CreationDate))
    }
    $lines.Add(('CMD launcher processes: ' + $snapshot.LauncherCount))
    foreach ($item in $snapshot.Launchers) {
        $lines.Add(('  PID {0} | Parent {1} | Started {2}' -f $item.ProcessId,$item.ParentProcessId,$item.CreationDate))
    }
    $lines.Add(('NPX launcher processes: ' + $snapshot.NpxLauncherCount))
    foreach ($item in $snapshot.NpxLaunchers) {
        $lines.Add(('  PID {0} | Parent {1} | Started {2}' -f $item.ProcessId,$item.ParentProcessId,$item.CreationDate))
    }
    $lines.Add(('Tray state: running={0}; starting={1}' -f $script:IsRunning,$script:IsStarting))
    $lines.Add(('Autostart shortcut: ' + (Test-Path -LiteralPath $script:StartupPath)))
    $lines.Add('')
    $lines.Add('RUNTIME')
    if ($node) {
        $nodeVersion = (& $node.Source --version 2>$null | Select-Object -First 1)
        $lines.Add(('Node: ' + $nodeVersion + ' [' + $node.Source + ']'))
    } else { $lines.Add('Node: not found') }
    if ($npx) { $lines.Add(('npx: ' + $npx.Source)) } else { $lines.Add('npx: not found') }
    $lines.Add('')
    $lines.Add('LOG FILES')
    foreach ($logPath in @($script:AgentLogPath,$script:LogPath)) {
        $lines.Add(('--- ' + $logPath + ' ---'))
        if (Test-Path -LiteralPath $logPath) {
            foreach ($line in (Get-Content -LiteralPath $logPath -Tail 35 -ErrorAction SilentlyContinue)) {
                $lines.Add($line)
            }
        } else { $lines.Add('Not created yet') }
        $lines.Add('')
    }

    $reportPath = Join-Path $script:AppDir ('Diagnostics-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.txt')
    [IO.File]::WriteAllLines($reportPath,$lines,[Text.UTF8Encoding]::new($true))
    Log ('Diagnostics report created: ' + $reportPath)
    Start-Process notepad.exe -ArgumentList ('"' + $reportPath + '"')
    return $reportPath
}
function Set-Autostart([bool]$Enabled) {
    if ($Enabled) {
        $wsh = New-Object -ComObject WScript.Shell
        $lnk = $wsh.CreateShortcut($script:StartupPath)
        $lnk.TargetPath = Join-Path $env:WINDIR 'System32\wscript.exe'
        $lnk.Arguments = '"' + $script:VbsPath + '"'
        $lnk.WorkingDirectory = $script:AppDir
        $lnk.Description = 'OpsDock — неофициальная панель управления Desktop Commander Remote'
        $lnk.IconLocation = $script:IconPath + ',0'
        $lnk.Save()
        Log 'Autostart enabled'
    } else {
        Remove-Item -LiteralPath $script:StartupPath -Force -ErrorAction SilentlyContinue
        Log 'Autostart disabled'
    }
    $autoState.Text = if ($Enabled) { T '0JLQutC70Y7Rh9GR0L0=' } else { T '0JLRi9C60LvRjtGH0LXQvQ==' }
}
function Position-PanelOnPrimaryScreen {
    $screen = [System.Windows.Forms.Screen]::PrimaryScreen
    if (-not $screen) { throw 'Primary display is unavailable.' }
    $bounds = $screen.Bounds
    $dpiScale = [System.Windows.Media.VisualTreeHelper]::GetDpi($window).DpiScaleX
    if ($dpiScale -le 0) { $dpiScale = 1.0 }
    $primaryWidth = [System.Windows.SystemParameters]::PrimaryScreenWidth / $dpiScale
    $primaryHeight = [System.Windows.SystemParameters]::PrimaryScreenHeight / $dpiScale
    $window.WindowStartupLocation = [System.Windows.WindowStartupLocation]::Manual
    $window.Width = [Math]::Min([double]$script:AppSettings.WindowWidth,$primaryWidth - 24)
    $window.Height = [Math]::Min([double]$script:AppSettings.WindowHeight,$primaryHeight - 24)
    $window.Left = [Math]::Max(0,($primaryWidth - $window.Width) / 2)
    $window.Top = [Math]::Max(0,($primaryHeight - $window.Height) / 2)
    Log ('Panel positioned on primary display: ' + $window.Left + ',' + $window.Top + ' size=' + $window.Width + 'x' + $window.Height + ' WPF-DIP-bounds=' + $primaryWidth + 'x' + $primaryHeight + ' DPI-scale=' + $dpiScale + ' Forms-bounds=' + $bounds)
}
function Open-Panel {
    try {
        Position-PanelOnPrimaryScreen

        # Keep the WPF root transparent; the rounded native window region clips the Acrylic backdrop.
        $window.Opacity = 1
        $window.Topmost = $false
        $windowShell.Opacity = 1
        $windowShell.RenderTransform = [System.Windows.Media.Transform]::Identity

        if (-not $window.IsVisible) {
            $window.Show()
        } elseif ($window.WindowState -eq [System.Windows.WindowState]::Minimized) {
            $window.WindowState = [System.Windows.WindowState]::Normal
        }

        $window.Topmost = $false
        $window.ShowActivated = $true
        $window.Activate()
        $window.Focus()
        $window.UpdateLayout()
        foreach ($name in @('windowShell','headerPanel','statusCard','statusTitle','deviceCardA','opsCard','opsCount','opsUpdated','mainAction')) {
            $element = $window.FindName($name)
            if ($element) { Log ('VISUAL ' + $name + ' type=' + $element.GetType().Name + ' size=' + $element.ActualWidth + 'x' + $element.ActualHeight + ' visible=' + $element.Visibility + ' opacity=' + $element.Opacity) } else { Log ('VISUAL MISSING ' + $name) }
        }
        Log ('Window ContentType=' + $window.Content.GetType().Name + '; shell Background=' + $windowShell.Background)
        Log ('Panel shown; IsVisible=' + $window.IsVisible + '; WindowOpacity=' + $window.Opacity)
    } catch {
        Log ('Open-Panel error: ' + $_.Exception.ToString())
        throw
    }
}
function Update-MainAction {
    if ($script:IsStarting) {
        $mainAction.Content = 'Подключаемся…'
        $mainAction.Background = GradientBrush '#D69A33' 245 '#E6B95C' 240
        $mainAction.BorderBrush = Brush '#F1CB7B'
        $mainAction.ToolTip = 'Агент запускается. Статус обновится автоматически.'
        $mainAction.IsEnabled = $false
    } elseif ($script:IsRunning) {
        $mainAction.IsEnabled = $true
        if ($script:IsMainHover) {
            $mainAction.Content = 'Отключить подключение'
            $mainAction.Background = GradientBrush '#D94E68' 245 '#9F315D' 240
            $mainAction.BorderBrush = Brush '#E77B91'
            $mainAction.ToolTip = 'Остановить удалённый агент'
        } else {
            $mainAction.Content = 'Подключено'
            $mainAction.Background = GradientBrush $script:AccentHex 245 $script:AccentHex 238
            $mainAction.BorderBrush = Brush $script:AccentHex
            $mainAction.ToolTip = 'Агент работает. Наведи курсор, чтобы отключить.'
        }
    } else {
        $mainAction.IsEnabled = $true
        $mainAction.Content = 'Запустить подключение'
        $mainAction.Background = GradientBrush $script:AccentHex 245 $script:AccentHex 238
        $mainAction.BorderBrush = Brush $script:AccentHex
        $mainAction.ToolTip = 'Запустить Desktop Commander Remote'
    }
}
function Update-Status {
    try {
        # One process snapshot replaces separate WMI scans for agent and launcher.
        $snapshot = Get-RemoteProcessSnapshot
        $agent = $snapshot.Agents | Sort-Object CreationDate | Select-Object -First 1
        $launcher = @($snapshot.Launchers) + @($snapshot.NpxLaunchers)
        $launcher = $launcher | Sort-Object CreationDate | Select-Object -First 1
    } catch {
        Log ('Status process snapshot failed: ' + $_.Exception.Message)
        return
    }
    $wasRunning = $script:IsRunning
    if ($agent) {
        $script:IsRunning=$true
        $script:IsStarting=$false
        $script:StartRequestedAt=$null
        $script:LastStartError=''
        $runtimeLabel = 'время работы не определено'
        $agentPid = [int]$agent.ProcessId
        try {
            if ($agent.CreationDate -is [datetime]) {
                $agentStartTime = $agent.CreationDate
            } else {
                $agentStartTime = [System.Management.ManagementDateTimeConverter]::ToDateTime([string]$agent.CreationDate)
            }
            $age = (Get-Date) - $agentStartTime
            if ($age.TotalDays -ge 1) {
                $runtimeLabel = ('работает {0} дн. {1:00}:{2:00}' -f [int]$age.TotalDays,$age.Hours,$age.Minutes)
            } elseif ($age.TotalHours -ge 1) {
                $runtimeLabel = ('работает {0} ч. {1} мин.' -f [int]$age.TotalHours,$age.Minutes)
            } else {
                $runtimeLabel = ('работает {0} мин.' -f [Math]::Max(1,[int]$age.TotalMinutes))
            }
            $statusCard.ToolTip = ('Remote Agent PID: ' + $agentPid + ' · ' + $runtimeLabel)
            $statusSubtitle.Text = ('Процесс активен · PID ' + $agentPid + ' · ' + $runtimeLabel)
        } catch {
            $statusSubtitle.Text = 'Удалённый агент действительно работает на этом компьютере'
            $statusCard.ToolTip = 'Процесс Remote Agent обнаружен.'
        }
        $statusTitle.Text='Агент запущен'
        $statusBadgeText.Text='АКТИВЕН'
        $statusDot.Fill=Brush '#35C982'
        $statusBadge.Background=Brush '#1F8B5B'
        $tray.Text='OpsDock · агент работает'
        $toggleMenu.Text='Отключить подключение'
    } elseif ($launcher -or ($script:IsStarting -and $script:StartRequestedAt -and (((Get-Date)-$script:StartRequestedAt).TotalSeconds -le 6))) {
        if (-not $script:StartRequestedAt) { $script:StartRequestedAt=Get-Date }
        $elapsed=((Get-Date)-$script:StartRequestedAt).TotalSeconds
        if ($elapsed -gt 60) {
            $script:IsStarting=$false
            $script:StartRequestedAt=$null
            $script:LastStartError='Агент не появился за 60 секунд. Открой лог запуска.'
            Log $script:LastStartError
            $statusTitle.Text='Не удалось запустить'
            $statusSubtitle.Text=$script:LastStartError
            $statusBadgeText.Text='ОШИБКА'
            $statusDot.Fill=Brush '#E56D78'
            $statusBadge.Background=Brush '#9F4651'
            $tray.Text='OpsDock · ошибка запуска агента'
            $toggleMenu.Text='Повторить запуск'
        } else {
            $script:IsRunning=$false
            $script:IsStarting=$true
            $statusTitle.Text='Подключаемся…'
            $statusSubtitle.Text='Запускаем агент. Это может занять несколько секунд.'
            $statusBadgeText.Text='СТАРТ'
            $statusDot.Fill=Brush '#E8B44F'
            $statusBadge.Background=Brush '#9B6A20'
            $tray.Text='OpsDock · запуск агента'
            $toggleMenu.Text='Подключение запускается…'
        }
    } else {
        if ($script:IsStarting -and -not $launcher -and $script:StartRequestedAt -and (((Get-Date)-$script:StartRequestedAt).TotalSeconds -gt 6)) {
            
$script:LastStartError = T '0JfQsNCz0YDRg9C30YfQuNC6INC30LDQstC10YDRiNC40LvRgdGPINC00L4g0LfQsNC/0YPRgdC60LAg0LDQs9C10L3RgtCwLiDQntGC0LrRgNC+0Lkg0LbRg9GA0L3QsNC7IFJlbW90ZUFnZW50LmxvZy4='
            Log $script:LastStartError
        }
        $script:IsRunning=$false
        $script:IsStarting=$false
        $statusTitle.Text=if($script:LastStartError){'Не удалось запустить'}else{'Агент остановлен'}
        $statusSubtitle.Text=if($script:LastStartError){$script:LastStartError}else{'Нажми кнопку ниже, чтобы запустить удалённое подключение.'}
        $statusBadgeText.Text=if($script:LastStartError){'ОШИБКА'}else{'ОФФЛАЙН'}
        $statusDot.Fill=Brush '#E56D78'
        $statusBadge.Background=Brush '#9F4651'
        $tray.Text='OpsDock · агент остановлен'
        $toggleMenu.Text='Запустить подключение'
    }
    Update-MainAction
    if ($wasRunning -ne $script:IsRunning) {
        Log ($(if ($script:IsRunning) {'Remote agent process confirmed running'} else {'Remote agent not detected'}))
    }
}
function Update-RoundedClip {
    try {
        if (-not $windowShell -or $windowShell.ActualWidth -le 0 -or $windowShell.ActualHeight -le 0) { return }
        $radius = 8.0
        $rect = [System.Windows.Rect]::new(0.0,0.0,[double]$windowShell.ActualWidth,[double]$windowShell.ActualHeight)
        $clip = [System.Windows.Media.RectangleGeometry]::new($rect,$radius,$radius)
        $windowShell.Clip = $clip
    } catch { Log ('WPF rounded clip error: ' + $_.Exception.Message) }
}
function Apply-Acrylic {
    if ($script:WindowHandle -eq [IntPtr]::Zero) { return }
    try {
        $state = Get-ThemeState
        if ($state.Light) {
            $alpha = 80; $red = 244; $green = 247; $blue = 252
        } else {
            $alpha = 80; $red = 17; $green = 20; $blue = 32
        }
        $source = [System.Windows.PresentationSource]::FromVisual($window)
        if ($source -and $source.CompositionTarget) {
            $source.CompositionTarget.BackgroundColor = [System.Windows.Media.Colors]::Transparent
            Log 'WPF CompositionTarget background set to transparent'
        } else {
            Log 'WPF CompositionTarget is not ready yet'
        }
        $ok = [DesktopCommanderAcrylic]::Apply($script:WindowHandle,[byte]$alpha,[byte]$red,[byte]$green,[byte]$blue,[bool](-not $state.Light))
        if ($ok) {
            Log ('WCA Acrylic enabled on native non-layered HWND; ' + [DesktopCommanderAcrylic]::LastApplyStatus)
        } else {
            Log ('WCA Acrylic failed; ' + [DesktopCommanderAcrylic]::LastApplyStatus)
        }
    } catch {
        Log ('Acrylic backdrop error: ' + $_.Exception.Message)
    }
}
# Account Usage estimates are intentionally omitted from the main panel. The UI shows only the exact live local operation counter.
function Apply-Theme {
    $state = Get-ThemeState
    if ($state.Key -eq $script:ThemeKey) { return }
    $script:ThemeKey = $state.Key
    $script:AccentHex = $state.Accent
    $accent = Brush $state.Accent

    if ($state.Light) {
        $bg = '#F1F3F8'; $surface = '#FFFFFF'; $surface2 = '#F7F8FB'
        $text = '#202634'; $muted = '#6B7485'; $line = '#DCE2EC'
        $heroAlpha = 22
        $themeName = if ([string]$script:AppSettings.ThemeMode -eq 'System') { 'SYSTEM  /  LIGHT' } else { 'MANUAL  /  LIGHT' }
    } else {
        $bg = '#11131B'; $surface = '#1A1D28'; $surface2 = '#222633'
        $text = '#F3F5FA'; $muted = '#A3AABD'; $line = '#353B4B'
        $heroAlpha = 38
        $themeName = if ([string]$script:AppSettings.ThemeMode -eq 'System') { 'SYSTEM  /  DARK' } else { 'MANUAL  /  DARK' }
    }

    $windowShell.BorderThickness = [System.Windows.Thickness]::new(0)
    $windowShell.BorderBrush = Brush 'Transparent'
    if ($state.Light) {
        $windowShell.Background = GradientBrush $state.Accent 10 $state.Accent 15
        $headerPanel.Background = GradientBrush $state.Accent 18 $state.Accent 24
        $statusCard.Background = GradientBrush $state.Accent 34 $state.Accent 42
        $opsCard.Background = GradientBrush $state.Accent 14 $state.Accent 20
        $cardStart = $state.Accent; $cardEnd = $state.Accent; $cardAlpha = 12
        $buttonStart = $state.Accent; $buttonEnd = $state.Accent; $buttonAlpha = 20
    } else {
        $windowShell.Background = GradientBrush $state.Accent 12 $state.Accent 18
        $headerPanel.Background = GradientBrush $state.Accent 20 $state.Accent 28
        $statusCard.Background = GradientBrush $state.Accent 36 $state.Accent 46
        $opsCard.Background = GradientBrush $state.Accent 16 $state.Accent 24
        $cardStart = $state.Accent; $cardEnd = $state.Accent; $cardAlpha = 15
        $buttonStart = $state.Accent; $buttonEnd = $state.Accent; $buttonAlpha = 24
    }
    $logoTile.Background = GradientBrush $state.Accent 115 $state.Accent 78
    $commandCard.Background = GradientBrush $state.Accent 18 $state.Accent 26
    $commandCard.BorderBrush = Brush $line
    $commandFeed.Foreground = Brush $text
    $statusCard.BorderBrush = GradientBrush $state.Accent 105 $state.Accent 82
    $opsCard.BorderBrush = GradientBrush $state.Accent 88 $state.Accent 64
    $opsCard.Effect = New-Object System.Windows.Media.Effects.DropShadowEffect -Property @{
        Color = $accent.Color
        BlurRadius = 16
        ShadowDepth = 0
        Opacity = 0.10
    }
    $opsLiveBadge.Background = GradientBrush $state.Accent 30 $state.Accent 22
    $opsLiveBadge.BorderBrush = GradientBrush $state.Accent 110 $state.Accent 82
    $opsLiveDot.Fill = Brush '#42D69A'
    $opsLiveTag.Foreground = Brush '#75E1B4'
    $opsUpdated.Foreground = Brush $muted
    $statusCard.Effect = New-Object System.Windows.Media.Effects.DropShadowEffect -Property @{
        Color = $accent.Color
        BlurRadius = 24
        ShadowDepth = 0
        Opacity = 0.16
    }

    foreach ($card in @($deviceCardA,$deviceCardB,$deviceCardC)) {
        $card.Background = GradientBrush $cardStart $cardAlpha $cardEnd ($cardAlpha - 8)
        $card.BorderBrush = GradientBrush $state.Accent 42 $state.Accent 30
    }
    foreach ($button in @($actionButton1,$actionButton2,$actionButton3)) {
        $button.Background = GradientBrush $buttonStart $buttonAlpha $buttonEnd ($buttonAlpha - 8)
        $button.BorderBrush = GradientBrush $state.Accent 52 $state.Accent 36
        $button.Foreground = Brush $text
    }
    foreach ($name in @('brandTitle','deviceName','deviceOS','deviceVersion','sectionTitle','opsCount')) {
        $element = $window.FindName($name)
        if ($element) { $element.Foreground = Brush $text }
    }
    foreach ($name in @('brandCaption','brandDescription','statusSubtitle','deviceLabelA','deviceLabelB','deviceLabelC','footerCaption','opsLabel','opsSubtitle','opsUpdated')) {
        $element = $window.FindName($name)
        if ($element) { $element.Foreground = Brush $muted }
    }
    $statusTitle.Foreground = Brush $text
    $themeCaption.Text = ($themeName + '  ·  ' + ([string]$script:AppSettings.AccentMode).ToUpper())
    $themeCaption.Foreground = Brush $muted
    $closeButton.Foreground = Brush $muted
    foreach ($button in @($faqButton,$settingsButton,$closeButton,$actionButton1,$actionButton2,$actionButton3,$mainAction)) {
        try {
            $chrome = $button.Template.FindName('Chrome',$button)
            if ($chrome -and $chrome.Effect -is [System.Windows.Media.Effects.DropShadowEffect]) {
                $chrome.Effect.Color = $accent.Color
            }
        } catch {}
    }

    $mainAction.Effect = New-Object System.Windows.Media.Effects.DropShadowEffect -Property @{
        Color = [System.Windows.Media.ColorConverter]::ConvertFromString($state.Accent)
        BlurRadius = 22
        ShadowDepth = 0
        Opacity = 0.28
    }
    Update-MainAction
    Apply-Acrylic

    try {
        & $script:BuildIconPath -AccentHex $state.Accent | Out-Null
        $oldIcon = $tray.Icon
        $tray.Icon = New-Object System.Drawing.Icon($script:IconPath)
        if ($oldIcon) { $oldIcon.Dispose() }
        Update-Shortcuts
    } catch {
        Log ('Icon update failed: ' + $_.Exception.Message)
    }

    Log ('Theme applied: ' + $state.Key)
}
function Update-Shortcuts {
    $wsh = New-Object -ComObject WScript.Shell
    if (Test-Path -LiteralPath $script:StartupPath) {
        $lnk = $wsh.CreateShortcut($script:StartupPath)
        $lnk.IconLocation = $script:IconPath + ',0'
        $lnk.Save()
    }
    if (Test-Path -LiteralPath $script:StartMenuPath) {
        $lnk = $wsh.CreateShortcut($script:StartMenuPath)
        $lnk.IconLocation = $script:IconPath + ',0'
        $lnk.Save()
    }
}

$xaml = @'
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="760" Height="800" MinWidth="620" MinHeight="680"
        WindowStyle="None" ResizeMode="CanResize" AllowsTransparency="False"
        Background="Transparent" ShowInTaskbar="True" WindowStartupLocation="CenterScreen"
        UseLayoutRounding="True" SnapsToDevicePixels="True"
        TextOptions.TextFormattingMode="Display" TextOptions.TextRenderingMode="ClearType"
        xmlns:shell="clr-namespace:System.Windows.Shell;assembly=PresentationFramework">
  <shell:WindowChrome.WindowChrome>
    <shell:WindowChrome CaptionHeight="0" ResizeBorderThickness="7" GlassFrameThickness="0"
                        CornerRadius="8" UseAeroCaptionButtons="False"/>
  </shell:WindowChrome.WindowChrome>
  <Window.Resources>
    <Style x:Key="SoftButton" TargetType="{x:Type Button}">
      <Setter Property="Background" Value="#222633"/>
      <Setter Property="Foreground" Value="#F2F3F8"/>
      <Setter Property="BorderBrush" Value="#383E50"/>
      <Setter Property="BorderThickness" Value="1"/>
      <Setter Property="Padding" Value="12,9"/>
      <Setter Property="FontFamily" Value="Segoe UI"/>
      <Setter Property="FontSize" Value="12.5"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="{x:Type Button}">
            <Border x:Name="Chrome" Background="{TemplateBinding Background}"
                    BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}"
                    CornerRadius="16" SnapsToDevicePixels="True">
              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"
                                Margin="{TemplateBinding Padding}"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="Chrome" Property="BorderBrush" Value="#8AA8FF"/>
                <Setter TargetName="Chrome" Property="Background" Value="#303A52"/>
              </Trigger>
              <Trigger Property="IsPressed" Value="True">
                <Setter TargetName="Chrome" Property="Opacity" Value="0.82"/>
              </Trigger>
              <Trigger Property="IsEnabled" Value="False">
                <Setter TargetName="Chrome" Property="Opacity" Value="0.45"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key="SelectableText" TargetType="{x:Type TextBox}">
      <Setter Property="IsReadOnly" Value="True"/>
      <Setter Property="Focusable" Value="True"/>
      <Setter Property="BorderThickness" Value="0"/>
      <Setter Property="Background" Value="Transparent"/>
      <Setter Property="Padding" Value="0"/>
      <Setter Property="CaretBrush" Value="Transparent"/>
      <Setter Property="SelectionBrush" Value="#667E69FF"/>
      <Setter Property="HorizontalScrollBarVisibility" Value="Disabled"/>
      <Setter Property="VerticalScrollBarVisibility" Value="Disabled"/>
      <Setter Property="TextWrapping" Value="Wrap"/>
      <Setter Property="VerticalContentAlignment" Value="Center"/>
      <Setter Property="Cursor" Value="IBeam"/>
      <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
    </Style>
  </Window.Resources>
  <Grid Margin="0" Background="Transparent">
    <Border x:Name="windowShell" CornerRadius="8" BorderThickness="1"
            Background="#11131B" BorderBrush="#343A4A">
      <Grid>
        <Grid.RowDefinitions>
          <RowDefinition Height="112"/>
          <RowDefinition Height="*"/>
        </Grid.RowDefinitions>

        <Border x:Name="headerPanel" Grid.Row="0" CornerRadius="8,8,0,0"
                Background="#1A1D28" Padding="25,18">
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width="58"/>
              <ColumnDefinition Width="*"/>
              <ColumnDefinition Width="36"/>
              <ColumnDefinition Width="36"/>
              <ColumnDefinition Width="36"/>
            </Grid.ColumnDefinitions>
            <Border x:Name="logoTile" Grid.Column="0" Width="52" Height="52"
                    CornerRadius="18" Background="#334A78">
              <Image x:Name="appLogo" Width="50" Height="50" Stretch="Uniform"/>
            </Border>
            <StackPanel Grid.Column="1" Margin="13,0,0,0" VerticalAlignment="Center">
              <TextBlock x:Name="brandTitle" Text="OpsDock" FontSize="19"
                         FontWeight="SemiBold" Foreground="#F4F5FA"/>
              <TextBlock x:Name="brandCaption" Text="НЕОФИЦИАЛЬНОЕ ПРИЛОЖЕНИЕ" FontSize="9.5"
                         Margin="0,2,0,0" Foreground="#A3AABD"/>
              <TextBlock x:Name="brandDescription" Text="Запуск, контроль и отладка Desktop Commander Remote"
                         FontSize="9.5" Margin="0,3,0,0" Foreground="#A3AABD"/>
            </StackPanel>
            <Button x:Name="faqButton" Grid.Column="2" Content="?" FontSize="17"
                    Style="{StaticResource SoftButton}" Width="36" Height="36" Padding="0"
                    Background="Transparent" BorderThickness="0" Foreground="#A3AABD"
                    VerticalAlignment="Top" HorizontalAlignment="Right"/>
            <Button x:Name="settingsButton" Grid.Column="3" Content="⚙" FontSize="16"
                    Style="{StaticResource SoftButton}" Width="36" Height="36" Padding="0"                    Background="Transparent" BorderThickness="0" Foreground="#A3AABD"
                    VerticalAlignment="Top" HorizontalAlignment="Right"/>
            <Button x:Name="closeButton" Grid.Column="4" Content="×" FontSize="24"
                    Style="{StaticResource SoftButton}" Width="36" Height="36" Padding="0"
                    Background="Transparent" BorderThickness="0" Foreground="#A3AABD"
                    VerticalAlignment="Top" HorizontalAlignment="Right"/>
          </Grid>
        </Border>

        <ScrollViewer Grid.Row="1" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled"
                      CanContentScroll="False">
          <StackPanel Margin="24,15,24,16">
            <Border x:Name="statusCard" Height="104" CornerRadius="22" BorderThickness="1"
                    BorderBrush="#3979D6" Background="#24364F" Padding="18">
              <Grid>
                <Grid.ColumnDefinitions>
                  <ColumnDefinition Width="18"/>
                  <ColumnDefinition Width="*"/>
                  <ColumnDefinition Width="Auto"/>
                </Grid.ColumnDefinitions>
                <Ellipse x:Name="statusDot" Grid.Column="0" Width="12" Height="12"
                         Fill="#35C982" VerticalAlignment="Center"/>
                <StackPanel Grid.Column="1" Margin="14,0,0,0" VerticalAlignment="Center">
                  <TextBlock x:Name="statusTitle" Text="Агент запущен" FontSize="17"
                             FontWeight="SemiBold" Foreground="#F4F5FA"/>
                  <TextBlock x:Name="statusSubtitle" Text="Фоновый агент работает на этом компьютере"
                             FontSize="11" Margin="0,6,0,0" Foreground="#A3AABD" TextWrapping="Wrap"/>
                </StackPanel>
                <Border x:Name="statusBadge" Grid.Column="2" Background="#1F8B5B"
                        CornerRadius="11" Padding="10,6" VerticalAlignment="Center">
                  <TextBlock x:Name="statusBadgeText" Text="АКТИВЕН" Foreground="White"
                             FontSize="9.5" FontWeight="Bold"/>
                </Border>
              </Grid>
            </Border>

            <Grid Margin="0,12,0,0" Height="164">
              <Grid.RowDefinitions>
                <RowDefinition Height="68"/>
                <RowDefinition Height="*"/>
              </Grid.RowDefinitions>
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="*"/>
              </Grid.ColumnDefinitions>

              <Border x:Name="deviceCardA" Grid.Row="0" Grid.Column="0" Margin="0,0,7,7"
                      CornerRadius="18" BorderThickness="1" BorderBrush="#353B4B"
                      Background="#1A1D28" Padding="15">
                <StackPanel VerticalAlignment="Center">
                  <TextBlock x:Name="deviceLabelA" Text="УСТРОЙСТВО" FontSize="8.5"
                             Foreground="#A3AABD" FontWeight="SemiBold"/>
                  <TextBlock x:Name="deviceName" Text="TUTUNYA" FontSize="15"
                             Foreground="#F4F5FA" FontWeight="SemiBold" Margin="0,6,0,0"/>
                </StackPanel>
              </Border>

              <Border x:Name="deviceCardB" Grid.Row="0" Grid.Column="1" Margin="7,0,0,7"
                      CornerRadius="18" BorderThickness="1" BorderBrush="#353B4B"
                      Background="#1A1D28" Padding="15">
                <StackPanel VerticalAlignment="Center">
                  <TextBlock x:Name="deviceLabelB" Text="ОПЕРАЦИОННАЯ СИСТЕМА" FontSize="8.5"
                             Foreground="#A3AABD" FontWeight="SemiBold"/>
                  <TextBlock x:Name="deviceOS" Text="Windows" FontSize="13.5"
                             Foreground="#F4F5FA" FontWeight="SemiBold" Margin="0,6,0,0"/>
                </StackPanel>
              </Border>

              <Border x:Name="deviceCardC" Grid.Row="1" Grid.Column="0" Grid.ColumnSpan="2" Margin="0,7,0,0"
                      CornerRadius="18" BorderThickness="1" BorderBrush="#353B4B"
                      Background="#1A1D28" Padding="15">
                <StackPanel VerticalAlignment="Center">
                  <TextBlock x:Name="deviceLabelC" Text="REMOTE AGENT" FontSize="8.5"
                             Foreground="#A3AABD" FontWeight="SemiBold"/>
                  <TextBlock x:Name="deviceVersion" Text="Version 0.3.4" FontSize="13"
                             Foreground="#F4F5FA" FontWeight="SemiBold" Margin="0,6,0,0"/>
                </StackPanel>
              </Border>

            </Grid>

            <Border x:Name="opsCard" Height="122" Margin="0,10,0,0" CornerRadius="18"
                    BorderThickness="1" BorderBrush="#3B465B" Background="#1A1F2D" Padding="18">
              <Grid>
                <Grid.RowDefinitions>
                  <RowDefinition Height="18"/>
                  <RowDefinition Height="44"/>
                  <RowDefinition Height="18"/>
                </Grid.RowDefinitions>
                <Grid.ColumnDefinitions>
                  <ColumnDefinition Width="*"/>
                  <ColumnDefinition Width="Auto"/>
                </Grid.ColumnDefinitions>

                <TextBlock x:Name="opsLabel" Grid.Row="0" Grid.Column="0"
                           Text="ВСЕГО ОПЕРАЦИЙ" FontSize="9"
                           Foreground="#A3AABD" FontWeight="SemiBold" VerticalAlignment="Center"/>
                <Border x:Name="opsLiveBadge" Grid.Row="0" Grid.Column="1"
                        Background="#183C34" BorderBrush="#286B55" BorderThickness="1"
                        CornerRadius="10" Padding="9,4" VerticalAlignment="Center">
                  <StackPanel Orientation="Horizontal" VerticalAlignment="Center">
                    <Ellipse x:Name="opsLiveDot" Width="6" Height="6" Fill="#42D69A"
                             Margin="0,0,7,0" VerticalAlignment="Center"/>
                    <TextBlock x:Name="opsLiveTag" Text="LIVE · 3 СЕК" FontSize="8"
                               Foreground="#75E1B4" FontWeight="Bold" VerticalAlignment="Center"/>
                  </StackPanel>
                </Border>

                <TextBlock x:Name="opsCount" Grid.Row="1" Grid.Column="0" Grid.ColumnSpan="2"
                           Text="—" FontSize="34" Foreground="#F4F5FA" FontWeight="SemiBold"
                           VerticalAlignment="Center" FontFamily="Segoe UI"
                           TextOptions.TextFormattingMode="Display"/>
                <Grid Grid.Row="2" Grid.Column="0" Grid.ColumnSpan="2">
                  <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="*"/>
                    <ColumnDefinition Width="Auto"/>
                  </Grid.ColumnDefinitions>
                  <TextBlock x:Name="opsSubtitle" Grid.Column="0"
                             Text="Ожидание статистики агента…" FontSize="9.5"
                             Foreground="#A3AABD" VerticalAlignment="Center"/>
                  <TextBlock x:Name="opsUpdated" Grid.Column="1"
                             Text="ОБНОВЛЕНО —" FontSize="8"
                             Foreground="#7F8CA3" VerticalAlignment="Center"
                             HorizontalAlignment="Right"/>
                </Grid>
              </Grid>
            </Border>
            <Border x:Name="commandCard" Height="170" Margin="0,10,0,0" CornerRadius="15"
                    BorderThickness="1" BorderBrush="#39475B" Background="#151F2E" Padding="12">
              <Grid>
                <Grid.RowDefinitions><RowDefinition Height="20"/><RowDefinition Height="*"/></Grid.RowDefinitions>
                <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                <TextBlock Text="АКТИВНОСТЬ DESKTOP COMMANDER" FontSize="8.5"
                           Foreground="#A3B4CA" FontWeight="SemiBold"/>
                <TextBlock Grid.Column="1" Text="LIVE · 3 СЕК" FontSize="8"
                           Foreground="#69D6B2" FontWeight="SemiBold" VerticalAlignment="Center"/>
                <TextBox x:Name="commandFeed" Grid.Row="1" Grid.ColumnSpan="2"
                         IsReadOnly="True" AcceptsReturn="True" TextWrapping="Wrap"
                         VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled"
                         BorderThickness="0" Background="Transparent" Foreground="#D8E4F4"
                         FontFamily="Consolas" FontSize="9.5" Padding="0,5,4,0"
                         CaretBrush="Transparent" SelectionBrush="#667E69FF"/>
              </Grid>
            </Border>
            <Grid Margin="2,14,2,8">
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="Auto"/>
              </Grid.ColumnDefinitions>
              <TextBlock x:Name="sectionTitle" Text="Быстрые действия" Grid.Column="0"
                         FontSize="13.5" FontWeight="SemiBold" Foreground="#F4F5FA"
                         VerticalAlignment="Center"/>
              <TextBlock x:Name="themeCaption" Text="WINDOWS  /  DARK" Grid.Column="1"
                         FontSize="8.5" Foreground="#A3AABD" VerticalAlignment="Center"/>
            </Grid>

            <Grid Height="52">
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="*"/>
              </Grid.ColumnDefinitions>
              <Button x:Name="actionButton1" Grid.Column="0" Margin="0,0,5,0" Style="{StaticResource SoftButton}">
                <StackPanel Orientation="Horizontal">
                  <TextBlock Text="↻" FontSize="19" Margin="0,0,8,0"/>
                  <TextBlock Text="Перезапустить" VerticalAlignment="Center"/>
                </StackPanel>
              </Button>
              <Button x:Name="actionButton2" Grid.Column="1" Margin="5,0" Style="{StaticResource SoftButton}">
                <StackPanel Orientation="Horizontal">
                  <TextBlock Text="▱" FontSize="18" Margin="0,0,8,0"/>
                  <TextBlock Text="Папка" VerticalAlignment="Center"/>
                </StackPanel>
              </Button>
              <Button x:Name="actionButton3" Grid.Column="2" Margin="5,0,0,0" Style="{StaticResource SoftButton}">
                <StackPanel Orientation="Horizontal">
                  <TextBlock Text="≡" FontSize="19" Margin="0,0,8,0"/>
                  <TextBlock Text="Логи" VerticalAlignment="Center"/>
                </StackPanel>
              </Button>
            </Grid>

            <Button x:Name="mainAction" Height="58" Margin="0,12,0,0"
                    Style="{StaticResource SoftButton}" FontSize="14" FontWeight="SemiBold"
                    Background="#3979D6" BorderBrush="#3979D6" Foreground="White">
              <StackPanel Orientation="Horizontal">
                <TextBlock Text="⏻" FontSize="22" Margin="0,0,12,0" VerticalAlignment="Center"/>
                <TextBlock Text="Запустить подключение" VerticalAlignment="Center"/>
              </StackPanel>
            </Button>

            <Grid Margin="4,12,3,0">
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="Auto"/>
              </Grid.ColumnDefinitions>
              <TextBlock x:Name="footerCaption" Grid.Column="1" Text="OPSDOCK  1.6.0 · UNOFFICIAL"
                         FontSize="8.5" Foreground="#A3AABD" VerticalAlignment="Center"/>
            </Grid>
          </StackPanel>
        </ScrollViewer>
      </Grid>
    </Border>
  </Grid>
</Window>
'@

$reader = New-Object System.Xml.XmlNodeReader ([xml]$xaml)
$window = [Windows.Markup.XamlReader]::Load($reader)
$window.Title = 'OpsDock — панель управления Desktop Commander Remote'
$window.ShowInTaskbar = $true
try {
    $iconUri = [System.Uri]::new($script:IconPath)
    $window.Icon = [System.Windows.Media.Imaging.BitmapFrame]::Create(
        $iconUri,
        [System.Windows.Media.Imaging.BitmapCreateOptions]::None,
        [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
    )
} catch {
    Log ('Taskbar icon load error: ' + $_.Exception.Message)
}

# Bind named WPF controls.
$windowShell = $window.FindName('windowShell')
$headerPanel = $window.FindName('headerPanel')
$logoTile = $window.FindName('logoTile')
$appLogo = $window.FindName('appLogo')
$statusCard = $window.FindName('statusCard')
$statusDot = $window.FindName('statusDot')
$statusTitle = $window.FindName('statusTitle')
$statusSubtitle = $window.FindName('statusSubtitle')
$statusBadge = $window.FindName('statusBadge')
$statusBadgeText = $window.FindName('statusBadgeText')
$deviceCardA = $window.FindName('deviceCardA')
$deviceCardB = $window.FindName('deviceCardB')
$deviceCardC = $window.FindName('deviceCardC')
$deviceName = $window.FindName('deviceName')
$deviceOS = $window.FindName('deviceOS')
$deviceVersion = $window.FindName('deviceVersion')
$sectionTitle = $window.FindName('sectionTitle')
$themeCaption = $window.FindName('themeCaption')
$actionButton1 = $window.FindName('actionButton1')
$actionButton2 = $window.FindName('actionButton2')
$actionButton3 = $window.FindName('actionButton3')
$mainAction = $window.FindName('mainAction')
$opsCard = $window.FindName('opsCard')
$commandCard = $window.FindName('commandCard')
$opsCount = $window.FindName('opsCount')
$opsSubtitle = $window.FindName('opsSubtitle')
$opsUpdated = $window.FindName('opsUpdated')
$opsLiveBadge = $window.FindName('opsLiveBadge')
$opsLiveDot = $window.FindName('opsLiveDot')
$opsLiveTag = $window.FindName('opsLiveTag')
$faqButton = $window.FindName('faqButton')
$settingsButton = $window.FindName('settingsButton')
$commandFeed = $window.FindName('commandFeed')
$brandDescription = $window.FindName('brandDescription')
$closeButton = $window.FindName('closeButton')

# Restore the vector-rendered icon in the header.
try {
    $logoImage = New-Object System.Windows.Media.Imaging.BitmapImage
    $logoImage.BeginInit()
    $logoImage.CacheOption = [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
    $logoImage.UriSource = New-Object System.Uri($script:IconPngPath)
    $logoImage.EndInit()
    $logoImage.Freeze()
    $appLogo.Source = $logoImage
} catch {
    Log ('Header icon load error: ' + $_.Exception.Message)
}

# Device metadata and UI labels.
$window.FindName('brandTitle').Text = 'OpsDock'
$window.FindName('brandCaption').Text = 'НЕОФИЦИАЛЬНОЕ ПРИЛОЖЕНИЕ'
$window.FindName('deviceLabelA').Text = T '0JrQvtC80L/RjNGO0YLQtdGA'
$window.FindName('deviceLabelB').Text = T '0J7Qv9C10YDQsNGG0LjQvtC90L3QsNGPINGB0LjRgdGC0LXQvNCw'
$window.FindName('deviceLabelC').Text = 'REMOTE AGENT'
$sectionTitle.Text = T '0JHRi9GB0YLRgNGL0LUg0LTQtdC50YHRgtCy0LjRjw=='
$actionButton1.Content = T '0J/QtdGA0LXQt9Cw0L/Rg9GB0YLQuNGC0Yw='
$actionButton2.Content = T '0J/QsNC/0LrQsCDQv9GA0LjQu9C+0LbQtdC90LjRjw=='
$actionButton3.Content = 'Диагностика'

$deviceName.Text = $env:COMPUTERNAME
try {
    $os = Get-CimInstance Win32_OperatingSystem
    $deviceOS.Text = $os.Caption
} catch {
    $deviceOS.Text = 'Windows'
}
$deviceVersion.Text = 'Remote Agent  /  0.3.4'

# Create context menu and native tray icon.
$context = New-Object System.Windows.Forms.ContextMenuStrip
$openMenu = New-Object System.Windows.Forms.ToolStripMenuItem((T '0J7RgtC60YDRi9GC0Ywg0L/QsNC90LXQu9GM'))
$toggleMenu = New-Object System.Windows.Forms.ToolStripMenuItem((T '0JfQsNC/0YPRgdGC0LjRgtGMINC/0L7QtNC60LvRjtGH0LXQvdC40LU='))
$restartMenu = New-Object System.Windows.Forms.ToolStripMenuItem((T '0J/QtdGA0LXQt9Cw0L/Rg9GB0YLQuNGC0Yw='))
$diagnosticsMenu = New-Object System.Windows.Forms.ToolStripMenuItem('Создать диагностику')
$agentLogsMenu = New-Object System.Windows.Forms.ToolStripMenuItem('Открыть журнал агента')
$exitMenu = New-Object System.Windows.Forms.ToolStripMenuItem((T '0JLRi9C50YLQuCDQuNC3INC/0YDQuNC70L7QttC10L3QuNGP'))
[void]$context.Items.Add($openMenu)
[void]$context.Items.Add($toggleMenu)
[void]$context.Items.Add($restartMenu)
[void]$context.Items.Add($diagnosticsMenu)
[void]$context.Items.Add($agentLogsMenu)
[void]$context.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
[void]$context.Items.Add($exitMenu)

$tray = New-Object System.Windows.Forms.NotifyIcon
try {
    $tray.Icon = New-Object System.Drawing.Icon($script:IconPath)
} catch {
    $tray.Icon = [System.Drawing.SystemIcons]::Application
}
$tray.ContextMenuStrip = $context
$tray.Text = 'OpsDock · Desktop Commander'
$tray.Visible = $true

# Create the application and its dispatcher timer.
$app = New-Object System.Windows.Application
$app.ShutdownMode = [System.Windows.ShutdownMode]::OnExplicitShutdown

$timer = New-Object System.Windows.Threading.DispatcherTimer
$timer.Interval = [TimeSpan]::FromSeconds(3)
$timer.add_Tick({
    Update-Status
    Update-OperationsDisplay
    Update-CommandFeed
    if ($script:WindowSizeDirty) { Save-AppSettings; $script:WindowSizeDirty = $false }
    if ($script:ShowSignal.WaitOne(0)) { Open-Panel }
})

$themeTimer = New-Object System.Windows.Threading.DispatcherTimer
$themeTimer.Interval = [TimeSpan]::FromSeconds(15)
$themeTimer.add_Tick({ Apply-Theme })

# Window and tray actions.
$window.Add_ContentRendered({
    try {
        $window.Topmost = $false
        Apply-Acrylic
        $cornerOk = [DesktopCommanderAcrylic]::ApplyDwmWindowCorners($script:WindowHandle)
        Log ('DWM native corners enabled=' + $cornerOk + '; ' + [DesktopCommanderAcrylic]::LastCornerStatus)
        Update-RoundedClip
        $window.Activate()
        Log ('Window ContentRendered; ActualSize=' + $window.ActualWidth + 'x' + $window.ActualHeight + '; IsVisible=' + $window.IsVisible + '; Topmost=' + $window.Topmost)
    } catch { Log ('ContentRendered activation error: ' + $_.Exception.Message) }
})
$window.Add_SourceInitialized({
    try {
        $script:WindowHandle=(New-Object System.Windows.Interop.WindowInteropHelper($window)).Handle
        $window.Opacity=1
        Apply-Acrylic
        $cornerOk = [DesktopCommanderAcrylic]::ApplyDwmWindowCorners($script:WindowHandle)
        Log ('DWM native corners enabled at SourceInitialized=' + $cornerOk + '; ' + [DesktopCommanderAcrylic]::LastCornerStatus)
        Update-RoundedClip
    } catch { Log ('Window backdrop initialization error: ' + $_.Exception.Message) }
})
$window.Add_SizeChanged({
    try {
        if ($script:WindowHandle -ne [IntPtr]::Zero) { Update-RoundedClip }
        if ($window.Width -ge 620 -and $window.Height -ge 680) {
            $script:AppSettings.WindowWidth = [int][Math]::Round($window.Width)
            $script:AppSettings.WindowHeight = [int][Math]::Round($window.Height)
            $script:WindowSizeDirty = $true
        }
        if ($commandCard -and $window.ActualHeight -gt 0) {
            $commandCard.Height = [Math]::Max(132,[Math]::Min(220,$window.ActualHeight * 0.19))
        }
    } catch { Log ('Window resize handler error: ' + $_.Exception.Message) }
})
$faqButton.add_Click({ try { Show-FAQ } catch { Log ('FAQ dialog error: ' + $_.Exception.ToString()); [System.Windows.MessageBox]::Show($window,$_.Exception.Message,'FAQ',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Error) | Out-Null } })
$settingsButton.add_Click({ try { Show-Settings } catch { Log ('Settings dialog error: ' + $_.Exception.ToString()); [System.Windows.MessageBox]::Show($window,$_.Exception.Message,'Настройки',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Error) | Out-Null } })
$opsCard.Add_MouseLeftButtonUp({
    try { Show-OperationsDetails }
    catch { Log ('Operations dialog error: ' + $_.Exception.ToString()) }
})
$closeButton.add_Click({ $window.Topmost=$false; $window.WindowState=[System.Windows.WindowState]::Minimized })
$headerPanel.Add_MouseLeftButtonDown({
    if ($_.ButtonState -eq [System.Windows.Input.MouseButtonState]::Pressed) {
        $source = $_.OriginalSource
        $insideButton = $false
        while ($source -and $source -ne $headerPanel) {
            if ($source -is [System.Windows.Controls.Button]) { $insideButton = $true; break }
            try { $source = [System.Windows.Media.VisualTreeHelper]::GetParent($source) } catch { break }
        }
        if (-not $insideButton) { try { $window.DragMove() } catch {} }
    }
})
$window.Add_Closing({
    $_.Cancel = $true
    $window.Topmost = $false
    $window.WindowState = [System.Windows.WindowState]::Minimized
})
$tray.add_MouseClick({
    if ($_.Button -eq [System.Windows.Forms.MouseButtons]::Left) { Open-Panel }
})
$openMenu.add_Click({ Open-Panel })
$toggleMenu.add_Click({
    if ($script:IsRunning) {
        Stop-Remote
    } else {
        try { $null = Start-Remote } catch { Log ('Start error: ' + $_.Exception.Message) }
    }
    Update-Status
})
$restartMenu.add_Click({
    $restartMenu.Enabled = $false
    try {
        $null = Restart-Remote
        Log 'Remote Agent restart requested from tray menu'
    } catch {
        $script:LastStartError = $_.Exception.Message
        Log ('Restart error: ' + $_.Exception.ToString())
        [System.Windows.MessageBox]::Show($script:LastStartError,'OpsDock',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Error) | Out-Null
    } finally {
        $restartMenu.Enabled = $true
        Update-Status
    }
})
$diagnosticsMenu.add_Click({
    try { $null = New-DiagnosticsReport }
    catch {
        Log ('Diagnostics report error: ' + $_.Exception.ToString())
        [System.Windows.MessageBox]::Show($_.Exception.Message,'Диагностика Desktop Commander',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Error) | Out-Null
    }
})
$agentLogsMenu.add_Click({
    if (Test-Path -LiteralPath $script:AgentLogPath) {
        Start-Process notepad.exe -ArgumentList ('"' + $script:AgentLogPath + '"')
    } else {
        [System.Windows.MessageBox]::Show('Журнал агента ещё не создан.','OpsDock',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Information) | Out-Null
    }
})
$exitMenu.add_Click({
    $result = [System.Windows.MessageBox]::Show(
        (T '0JfQsNC60YDRi9GC0YwgRGVza3RvcCBDb21tYW5kZXIgUmVtb3RlPyDQkNCz0LXQvdGCINCx0YPQtNC10YIg0L7RgdGC0LDQvdC+0LLQu9C10L0sINGD0LTQsNC70ZHQvdC90YvQuSDQtNC+0YHRgtGD0L8g0L7RgtC60LvRjtGH0LjRgtGB0Y8u'),
        'Desktop Commander Remote',
        [System.Windows.MessageBoxButton]::YesNo,
        [System.Windows.MessageBoxImage]::Warning
    )
    if ($result -eq [System.Windows.MessageBoxResult]::Yes) {
        $script:Exiting = $true
        Stop-Remote
        $tray.Visible = $false
        $app.Shutdown()
    }
})

$actionButton1.add_Click({
    $actionButton1.IsEnabled = $false
    try {
        $null = Restart-Remote
        Log 'Remote Agent restart requested from main panel'
    } catch {
        $script:LastStartError = $_.Exception.Message
        Log ('Restart error: ' + $_.Exception.ToString())
        [System.Windows.MessageBox]::Show($_.Exception.Message,'OpsDock',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Error) | Out-Null
    } finally {
        $actionButton1.IsEnabled = $true
        Update-Status
    }
})
$actionButton2.add_Click({
    Start-Process explorer.exe -ArgumentList ('"' + $script:AppDir + '"')
})
$actionButton3.add_Click({
    $actionButton3.IsEnabled = $false
    try { $null = New-DiagnosticsReport }
    catch {
        Log ('Diagnostics report error: ' + $_.Exception.ToString())
        [System.Windows.MessageBox]::Show($_.Exception.Message,'Диагностика Desktop Commander',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Error) | Out-Null
    } finally { $actionButton3.IsEnabled = $true }
})

$mainAction.add_MouseEnter({
    $script:IsMainHover = $true
    Update-MainAction
})
$mainAction.add_MouseLeave({
    $script:IsMainHover = $false
    Update-MainAction
})
$mainAction.add_Click({
    if ($script:IsStarting) { return }
    if ($script:IsRunning) {
        try { Stop-Remote } catch { $script:LastStartError=$_.Exception.Message; Log ('Stop error: ' + $_.Exception.Message) }
        Update-Status
        return
    }

    $mainAction.IsEnabled = $false
    $statusTitle.Text = 'Подключаемся…'
    $statusBadgeText.Text = 'СТАРТ'
    $statusDot.Fill = Brush '#E8B44F'
    try {
        $null = Start-Remote
        Log 'Remote agent start initiated from main action'
    } catch {
        $script:LastStartError=$_.Exception.Message
        Log ('Start error: ' + $_.Exception.ToString())
        [System.Windows.MessageBox]::Show(
            $window,
            (T '0J3QtSDRg9C00LDQu9C+0YHRjCDQt9Cw0L/Rg9GB0YLQuNGC0Ywg0LDQs9C10L3Rgg=='),
            'Desktop Commander Remote',
            [System.Windows.MessageBoxButton]::OK,
            [System.Windows.MessageBoxImage]::Error
        ) | Out-Null
    }
    Update-Status
})


# Cleanup only when the user explicitly exits the tray app.
$app.add_Exit({
    $timer.Stop()
    $themeTimer.Stop()
    $tray.Visible = $false
    $tray.Dispose()
    $context.Dispose()
    try { $script:ShowSignal.Dispose() } catch {}
    try { $script:Mutex.ReleaseMutex() } catch {}
    $script:Mutex.Dispose()
})

try {
    . (Join-Path $script:AppDir 'OpsDock-Extras.ps1')
    Apply-Theme
    Update-OperationsDisplay
    Update-CommandFeed
    Update-Status
    if ($AutoStart -and -not $script:IsRunning) {
        try { $null = Start-Remote; Update-Status; Log 'Remote agent auto-started' }
        catch { Log ('Autostart error: ' + $_.Exception.Message) }
    }

    $timer.Start()
    $themeTimer.Start()
    Log ('OpsDock v1.6.0 initialized; DPI mode: ' + $script:DpiMode)
    if ($Show) {
        Position-PanelOnPrimaryScreen
        $window.Topmost = $false
        [void]$app.Run($window)
    } else {
        [void]$app.Run()
    }
} catch {
    Log ('Fatal UI error: ' + $_.Exception.ToString())
    throw
}