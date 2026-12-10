# Runs the browser test against a throw-away server (own port, empty data folder).
# Usage:  powershell -File tests\e2e\run.ps1 [-Out <folder for screenshots>]
param([string]$Out = (Join-Path $env:TEMP "boratio-e2e"))

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$local = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet"
if (Test-Path (Join-Path $local "dotnet.exe")) { $env:DOTNET_ROOT = $local; $env:PATH = "$local;$env:PATH" }

if (-not $env:BROWSER_EXE) {
    $found = Get-ChildItem "C:\Program Files (x86)\Microsoft\EdgeCore\*\msedge.exe" -ErrorAction SilentlyContinue | Sort-Object FullName | Select-Object -Last 1
    if ($found) { $env:BROWSER_EXE = $found.FullName }
}

New-Item -ItemType Directory -Force $Out | Out-Null
$data = Join-Path $Out "data"
if (Test-Path $data) { Remove-Item $data -Recurse -Force }

dotnet build (Join-Path $root "src\Boratio.Server") -v q --nologo | Select-Object -Last 3
$env:ASPNETCORE_ENVIRONMENT = "Development"
$server = Start-Process -FilePath (Join-Path $root "src\Boratio.Server\bin\Debug\net10.0\Boratio.Server.exe") `
    -ArgumentList "--urls", "http://127.0.0.1:5081", "--Boratio:DataDir", "`"$data`"" `
    -WorkingDirectory (Join-Path $root "src\Boratio.Server") -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $Out "server.log")
try {
    Start-Sleep -Seconds 5
    node (Join-Path $PSScriptRoot "live-drawing.mjs") "http://127.0.0.1:5081/" $Out
    $code = $LASTEXITCODE
}
finally {
    Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue
}
exit $code
