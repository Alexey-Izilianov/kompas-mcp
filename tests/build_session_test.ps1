# Сборка session_test: все исходники сервера + session_test.cs (-main:SessionTest)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$sources = Get-ChildItem -Recurse (Join-Path $root "src") -Filter *.cs |
  ForEach-Object { $_.FullName }
$sources += (Join-Path $PSScriptRoot "session_test.cs")
$libDir = Join-Path $root "lib"
if (-not (Test-Path (Join-Path $libDir "Kompas6API5.dll"))) {
  if (Test-Path (Join-Path $root "Kompas6API5.dll")) { $libDir = $root }
  else { $libDir = Split-Path $root -Parent }
}
$refs = @()
foreach ($n in @("Kompas6API5.dll","KompasAPI7.dll","Kompas6Constants.dll","Kompas6Constants3D.dll","KAPITypes.dll")) {
  $refs += "-r:" + (Join-Path $libDir $n)
}
# WPF-панель Давинчи (сборки из каталога .NET Framework, рядом с csc)
foreach ($n in @("WPF\PresentationCore.dll","WPF\PresentationFramework.dll","WPF\WindowsBase.dll","System.Xaml.dll")) {
  $refs += "-r:" + (Join-Path (Split-Path $csc -Parent) $n)
}
$out = Join-Path $PSScriptRoot "session_test.exe"
$argList = @("-nologo","-codepage:65001","-platform:x64","-main:SessionTest","-out:$out") + $refs + $sources
& $csc @argList
if ($LASTEXITCODE -ne 0) { throw "csc failed: $LASTEXITCODE" }
Copy-Item (Join-Path $libDir "Kompas6API5.dll") $PSScriptRoot -Force -ErrorAction SilentlyContinue
Write-Host "SESSION TEST BUILD OK"