# QA only; explicit manual invocation. No admin, no auto registration.
param([Parameter(Mandatory=$true)][ValidateSet('Chrome','Edge','Chromium','Thorium')][string]$Browser,[switch]$Unregister)
$ErrorActionPreference='Stop'
$roots=@{Chrome='HKCU:\Software\Google\Chrome\NativeMessagingHosts';Edge='HKCU:\Software\Microsoft\Edge\NativeMessagingHosts';Chromium='HKCU:\Software\Chromium\NativeMessagingHosts';Thorium='HKCU:\SOFTWARE\Thorium\NativeMessagingHosts'}
$name='com.lumirae.opsdock.bridgeqa'; $key=Join-Path $roots[$Browser] $name
$manifest=Join-Path $PSScriptRoot 'native-host-manifest.json'; $exe=Join-Path $PSScriptRoot 'NativeHost\OpsDock.BrowserQaBridge.exe'
if($Unregister){if(Test-Path -LiteralPath $key){$owned=Get-Item -LiteralPath $key;if($owned.GetValue('') -ne $manifest -or $owned.SubKeyCount -ne 0 -or @($owned.GetValueNames()|Where-Object {$_ -ne ''}).Count -ne 0){throw 'Not exclusively owned by this QA package'}; Remove-Item -LiteralPath $key};Write-Host 'QA registration removed';exit}
if(!(Test-Path -LiteralPath $exe -PathType Leaf)){throw 'Build native host first'}
if(Test-Path -LiteralPath $key){if((Get-Item -LiteralPath $key).GetValue('') -ne $manifest){throw 'Existing registration belongs to another path; not replaced'}}
$json=@{name=$name;description='OpsDock local synthetic QA only';path=$exe;type='stdio';allowed_origins=@('chrome-extension://nijpnilbceaahjaiclcnkeipledhelbl/') }|ConvertTo-Json -Depth 3
[IO.File]::WriteAllText($manifest,$json,[Text.UTF8Encoding]::new($false));if(!(Test-Path -LiteralPath $roots[$Browser])){New-Item -Path $roots[$Browser] -Force|Out-Null};if(!(Test-Path -LiteralPath $key)){New-Item -Path $key|Out-Null};Set-Item -LiteralPath $key -Value $manifest
if((Get-Item -LiteralPath $key).GetValue('') -ne $manifest){throw 'Registration verification failed'};Write-Host 'QA host registered for selected browser only'
