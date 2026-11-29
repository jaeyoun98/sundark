$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /utf8output /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /win32manifest:app.manifest /win32icon:Sundark.ico /out:SundarkLauncher.exe SundarkLauncher.cs
if ($LASTEXITCODE -ne 0) { throw 'Launcher build failed.' }
Get-Item -LiteralPath SundarkLauncher.exe | Select-Object FullName, Length
