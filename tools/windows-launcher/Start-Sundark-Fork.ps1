param([switch]$NoBrowser)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
Set-Location -LiteralPath $repo
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
$listener = Get-NetTCPConnection -LocalPort 8744 -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
if ($listener) {
    if (-not $NoBrowser) { Start-Process 'http://127.0.0.1:8744' }
    Write-Output 'Port 8744 is already active.'
    exit 0
}
$env:PYTHONUTF8 = '1'
$env:PYTHONIOENCODING = 'utf-8'
$env:PAPERS_DIR = Join-Path $env:USERPROFILE 'sundark\papers'
$env:SUNDARK_SETTINGS = Join-Path $repo 'data\settings.json'
if (-not $NoBrowser) { Start-Process 'http://127.0.0.1:8744' }
& (Join-Path $repo '.venv\Scripts\python.exe') -m uvicorn app.main:app --host 127.0.0.1 --port 8744
exit $LASTEXITCODE
