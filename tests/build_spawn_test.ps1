# Сборка kompas_spawn.exe: спавнер видимого КОМПАСа для e2e-теста.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$libDir = Join-Path $root "lib"
if (-not (Test-Path (Join-Path $libDir "Kompas6API5.dll"))) {
  if (Test-Path (Join-Path $root "Kompas6API5.dll")) { $libDir = $root }
  else { $libDir = Split-Path $root -Parent }
}
$out = Join-Path $PSScriptRoot "kompas_spawn.exe"
& $csc -nologo -codepage:65001 -platform:x64 -out:$out `
  "-r:$(Join-Path $libDir 'Kompas6API5.dll')" `
  (Join-Path $PSScriptRoot "kompas_spawn.cs")
if ($LASTEXITCODE -ne 0) { throw "csc failed: $LASTEXITCODE" }
Copy-Item (Join-Path $libDir "Kompas6API5.dll") $PSScriptRoot -Force -ErrorAction SilentlyContinue
Write-Host "SPAWN TEST BUILD OK"
