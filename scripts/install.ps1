# Builds the .ccx and (re)installs it into Premiere with Adobe's Unified Plugin Installer Agent.
# Premiere loads the new version after a restart.
$ErrorActionPreference = 'Stop'
$ccx = (& (Join-Path $PSScriptRoot 'build.ps1') | Select-Object -Last 1)
$upia = 'C:\Program Files\Common Files\Adobe\Adobe Desktop Common\RemoteComponents\UPI\UnifiedPluginInstallerAgent\UnifiedPluginInstallerAgent.exe'
if (-not (Test-Path $upia)) { throw "Unified Plugin Installer Agent not found: $upia" }
# UPIA takes slash options (/install, /remove); --install is silently ignored.
& $upia /remove 'Kai-FXBar' | Out-Host
& $upia /install $ccx | Out-Host
$registry = Join-Path $env:APPDATA 'Adobe\UXP\PluginsInfo\v1\premierepro.json'
$entry = (Get-Content $registry -Raw | ConvertFrom-Json).plugins | Where-Object pluginId -eq 'com.kai.fxbar'
if ($entry) { Write-Host "Installed: $($entry.name) $($entry.versionString) [$($entry.status)] -> $($entry.path)" }
else { throw 'com.kai.fxbar is not listed in premierepro.json' }
