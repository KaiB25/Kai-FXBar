# Compiles helper\*.cs with the C# 5 compiler that ships with .NET Framework 4.x.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "csc.exe not found: $csc" }
$out = Join-Path $root 'dist\helper'
New-Item -ItemType Directory -Force $out | Out-Null
$exe = Join-Path $out 'Kai-FXBar-Helper.exe'
& $csc /nologo /target:winexe /optimize+ /codepage:65001 "/out:$exe" `
  /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll `
  (Get-ChildItem (Join-Path $root 'helper') -Filter *.cs | ForEach-Object { $_.FullName })
if ($LASTEXITCODE -ne 0) { throw "csc failed ($LASTEXITCODE)" }
Write-Host "Built $exe"
$exe
