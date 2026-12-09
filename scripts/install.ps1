# Builds and installs Kai-FXBar:
#  1. the UXP plugin (.ccx) into Premiere, through Adobe's Unified Plugin Installer Agent;
#  2. Kai-FXBar Companion (headless CEP extension, ExtendScript reads) into %APPDATA%\Adobe\CEP\extensions;
#     Premiere loads it at its next start (needs PlayerDebugMode=1 for unsigned CEP extensions);
#  3. Kai-FXBar Helper (Ctrl+Space popup) into %LOCALAPPDATA%\Kai-FXBar, started now and at Windows sign-in
#     (shortcut in the Startup folder; delete it to stop auto-start).
# Premiere loads a new plugin version after a restart.
param([switch]$PluginOnly, [switch]$HelperOnly, [switch]$CepOnly)
$ErrorActionPreference = 'Stop'

if (-not $HelperOnly -and -not $CepOnly) {
  $ccx = (& (Join-Path $PSScriptRoot 'build.ps1') | Select-Object -Last 1)
  $upia = 'C:\Program Files\Common Files\Adobe\Adobe Desktop Common\RemoteComponents\UPI\UnifiedPluginInstallerAgent\UnifiedPluginInstallerAgent.exe'
  if (-not (Test-Path $upia)) { throw "Unified Plugin Installer Agent not found: $upia" }
  # UPIA takes slash options (/install, /remove); --install is silently ignored.
  & $upia /remove 'Kai-FXBar' | Out-Host
  & $upia /install $ccx | Out-Host
  $registry = Join-Path $env:APPDATA 'Adobe\UXP\PluginsInfo\v1\premierepro.json'
  $entry = (Get-Content $registry -Raw | ConvertFrom-Json).plugins | Where-Object pluginId -eq 'com.kai.fxbar'
  if ($entry) { Write-Host "Plugin: $($entry.name) $($entry.versionString) [$($entry.status)]" }
  else { throw 'com.kai.fxbar is not listed in premierepro.json' }
}

if (-not $HelperOnly -and -not $PluginOnly -or $CepOnly) {
  $cepSrc = Join-Path $PSScriptRoot '..\cep'
  $cepDst = Join-Path $env:APPDATA 'Adobe\CEP\extensions\com.kai.fxbar.cep'
  if (Test-Path $cepDst) { Remove-Item $cepDst -Recurse -Force }
  Copy-Item $cepSrc $cepDst -Recurse
  Write-Host "Companion: $cepDst (restart Premiere to load it)"
}

if (-not $PluginOnly -and -not $CepOnly) {
  $built = (& (Join-Path $PSScriptRoot 'build-helper.ps1') | Select-Object -Last 1)
  $target = Join-Path $env:LOCALAPPDATA 'Kai-FXBar'
  New-Item -ItemType Directory -Force $target | Out-Null
  Get-Process 'Kai-FXBar-Helper' -ErrorAction SilentlyContinue | Stop-Process -Force
  Start-Sleep -Milliseconds 500
  $exe = Join-Path $target 'Kai-FXBar-Helper.exe'
  Copy-Item $built $exe -Force

  $startup = [Environment]::GetFolderPath('Startup')
  $lnk = Join-Path $startup 'Kai-FXBar Helper.lnk'
  $shell = New-Object -ComObject WScript.Shell
  $shortcut = $shell.CreateShortcut($lnk)
  $shortcut.TargetPath = $exe
  $shortcut.WorkingDirectory = $target
  $shortcut.Description = 'Kai-FXBar: Ctrl+Space popup for Premiere Pro'
  $shortcut.Save()
  Start-Process $exe -WorkingDirectory $target
  Write-Host "Helper: $exe (running; auto-start: $lnk)"
}
