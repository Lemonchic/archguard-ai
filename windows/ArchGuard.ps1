param([switch]$Stop, [switch]$NoAI, [switch]$Quiet)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$baseUrl = 'http://127.0.0.1:5088'
$modelUrl = 'http://127.0.0.1:18088'
$pgPort = 55488
# PostgreSQL for Windows resolves its executable and data path using the system code page.
$nativeRoot = $PSScriptRoot
if ($nativeRoot -match '[^\x00-\x7F]') {
    $nativeRoot = (New-Object -ComObject Scripting.FileSystemObject).GetFolder($PSScriptRoot).ShortPath
}
$pgBin = "$nativeRoot\pgsql\bin"
$data = "$nativeRoot\state\data"

function Find-LocalProcess([string]$relativePath) {
    $expected = Join-Path $PSScriptRoot $relativePath
    Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($expected)) -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $expected -or $_.Path -eq "$nativeRoot\$relativePath" }
}

function Stop-ArchGuard {
    foreach ($path in 'api\ArchGuard.Api.exe','llama\llama-server.exe') {
        Find-LocalProcess $path | Stop-Process
    }
    if ((Test-Path -LiteralPath state\data\postmaster.pid) -and (Find-LocalProcess 'pgsql\bin\postgres.exe')) {
        & "$pgBin\pg_ctl.exe" -D $data -w -m fast stop
        if ($LASTEXITCODE) { throw 'PostgreSQL shutdown failed.' }
    }
}

if ($Stop) { Stop-ArchGuard; return }
if (-not (Test-Path -LiteralPath api\ArchGuard.Api.exe)) { throw 'Run this script in the packaged Windows folder.' }
if (Find-LocalProcess 'api\ArchGuard.Api.exe') {
    Write-Host "ArchGuard is running at $baseUrl"
    if (-not $Quiet) { Start-Process -FilePath $baseUrl -WindowStyle Hidden }
    return
}

function Get-AppSecret([string]$name) {
    $path = "state\$name.txt"
    if (!(Test-Path -LiteralPath $path)) {
        $key = [byte[]]::new(32)
        $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
        try { $rng.GetBytes($key) } finally { $rng.Dispose() }
        [BitConverter]::ToString($key).Replace('-','') | Set-Content -LiteralPath $path -Encoding ASCII -NoNewline
    }
    (Get-Content -LiteralPath $path -Raw).Trim()
}
function Confirm-FreePort([int]$port) {
    $probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,$port)
    try { $probe.Start() } finally { $probe.Stop() }
}
function Wait-ArchGuard([string]$url, $process) {
    for ($i=0; $i -lt 100; $i++) {
        if ($process.HasExited) { break }
        try {
            $response = Invoke-RestMethod -Uri "$url/health" -TimeoutSec 2
            if ($response.status -eq 'ok') { return }
        } catch { Start-Sleep -Milliseconds 400 }
    }
    throw "Cannot start $url. See the log files under state."
}

if (!$NoAI -and (Test-Path -LiteralPath llama\llama-server.exe) -and !(Test-Path -LiteralPath llama\model.gguf)) {
    . "$PSScriptRoot\Download.ps1"
    Write-Host 'Downloading Qwen3 (2.5 GB). For static analysis only use Start.cmd -NoAI.'
    Get-ArchGuardModel 'llama/model.gguf'
}
New-Item -ItemType Directory -Force -Path state | Out-Null
$env:PGPASSWORD = Get-AppSecret 'database'
$env:PGUSER = 'archguard'
$env:PGHOST = '127.0.0.1'
$env:PGPORT = "$pgPort"
if (!(Test-Path -LiteralPath state\data\PG_VERSION)) {
    & "$pgBin\initdb.exe" -D $data -U archguard -A scram-sha-256 "--pwfile=$nativeRoot\state\database.txt" --encoding=UTF8 --locale=C --no-instructions
    if ($LASTEXITCODE) { throw 'Could not create the local database. If short names are disabled, try a path using Latin letters.' }
}

Confirm-FreePort 5088
try {
    if (!(Find-LocalProcess 'pgsql\bin\postgres.exe')) {
        Confirm-FreePort $pgPort
        $db = Start-Process -FilePath "$pgBin\postgres.exe" -ArgumentList ('-D "{0}" -h 127.0.0.1 -p {1}' -f $data,$pgPort) -WindowStyle Hidden -PassThru -RedirectStandardError state\postgres.log
        for ($i=0; $i -lt 60; $i++) {
            if ($db.HasExited) { throw 'PostgreSQL stopped. See state\postgres.log.' }
            & "$pgBin\pg_isready.exe" -q -d postgres
            if (!$LASTEXITCODE) { break }
            Start-Sleep -Milliseconds 300
        }
        if ($LASTEXITCODE) { throw 'PostgreSQL did not become ready.' }
    }
    $env:AI_PROVIDER = 'Disabled'
    $env:AI_API_KEY = ''
    $env:AI_MODEL = ''
    if (!$NoAI -and (Test-Path -LiteralPath llama\model.gguf)) {
        Confirm-FreePort 18088
        $env:AI_API_KEY = Get-AppSecret 'model'
        $env:AI_PROVIDER = 'Local'
        $env:AI_MODEL = 'Qwen3-4B-Instruct-2507-Q4_K_M'
        $env:AI_ENDPOINT = "$modelUrl/v1/chat/completions"
        $devices = & "$nativeRoot\llama\llama-server.exe" --list-devices 2>$null
        $gpu = $devices | ForEach-Object {
            if ($_ -match '(Vulkan\d+):.+\((\d+) MiB, (\d+) MiB free') {
                [PSCustomObject]@{Name=$Matches[1]; Free=[int]$Matches[3]}
            }
        } | Sort-Object Free -Descending | Select-Object -First 1
        $device = '--device none --gpu-layers 0'
        if ($gpu.Free -ge 4500) { $device = "--device $($gpu.Name) --gpu-layers 99" }
        $arguments = "-m llama/model.gguf --alias $env:AI_MODEL --port 18088 --host 127.0.0.1 --parallel 1 --ctx-size 12288 --threads 4 --api-key-file state/model.txt --no-webui --seed 42 $device"
        $model = Start-Process -FilePath "$nativeRoot\llama\llama-server.exe" -WorkingDirectory $nativeRoot -ArgumentList $arguments -WindowStyle Hidden -PassThru -RedirectStandardError state\model.log
        Wait-ArchGuard $modelUrl $model
    }
    $env:ConnectionStrings__ArchGuard = "Host=127.0.0.1;Port=$pgPort;Database=postgres;Username=archguard;Password=$env:PGPASSWORD"
    $env:Admin__Name = 'admin'
    $env:Admin__Password = Get-AppSecret 'admin'
    $env:ASPNETCORE_URLS = $baseUrl
    $env:Logging__LogLevel__Default = 'Warning'
    $server = Start-Process -FilePath .\api\ArchGuard.Api.exe -WorkingDirectory (Join-Path $PSScriptRoot 'api') -WindowStyle Hidden -PassThru -RedirectStandardOutput state\api.log -RedirectStandardError state\error.log
    Wait-ArchGuard $baseUrl $server
} catch {
    Stop-ArchGuard
    throw
}
Write-Host "ArchGuard started at $baseUrl. User: admin. Password: state\admin.txt"
if (-not $Quiet) { Start-Process -FilePath $baseUrl -WindowStyle Hidden }
