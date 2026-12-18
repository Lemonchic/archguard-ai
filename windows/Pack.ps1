param([switch]$WithAI, [string]$Destination = 'output\ArchGuard-Windows')
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path $PSScriptRoot)
. "$PSScriptRoot\Download.ps1"
if (Test-Path -LiteralPath $Destination) { throw 'Choose a new -Destination to keep existing programs and data intact.' }
foreach ($tool in 'dotnet','node','npm.cmd','tar.exe','curl.exe') {
    if (!(Get-Command $tool -ErrorAction SilentlyContinue)) { throw "Missing $tool" }
}

npm.cmd ci --prefix web --no-fund --ignore-scripts
if ($LASTEXITCODE) { throw 'npm ci failed.' }
Push-Location web
try {
    node node_modules/@angular/cli/bin/ng.js build --progress=false
    if ($LASTEXITCODE) { throw 'Angular build failed.' }
} finally { Pop-Location }

New-Item -ItemType Directory -Force -Path .work | Out-Null
Get-ArchGuardAsset '.work/pgsql.zip' 'https://get.enterprisedb.com/postgresql/postgresql-17.12-4-windows-x64-binaries.zip' 'a8cc32b7b87f849fe02f53a07a08f5f3fea1941bd607d347f1454e0502806a08'
if ($WithAI) {
    $release = 'https://github.com/ggml-org/llama.cpp/releases/download/b13435'
    Get-ArchGuardAsset '.work/llama.zip' "$release/llama-b13435-bin-win-vulkan-x64.zip" '3944d9c22ea564b768eff65086dd701686912b9d4c4f88306dff6fe9c35fffc4'
    $model = '.work/Qwen3-4B-Instruct-2507-Q4_K_M.gguf'
    Get-ArchGuardModel $model
}

dotnet publish src/ArchGuard.Api -r win-x64 -c Release --self-contained true -p:DebugType=None -o "$Destination/api"
if ($LASTEXITCODE) { throw 'API publish failed.' }
Set-Content -LiteralPath "$Destination/.gitignore" -Value '*' -Encoding ASCII
New-Item -ItemType Directory -Force -Path "$Destination/api/wwwroot" | Out-Null
Copy-Item web/dist/browser/* "$Destination/api/wwwroot" -Recurse
Copy-Item web/dist/3rdpartylicenses.txt "$Destination/web-licenses.txt"
tar.exe -xf .work/pgsql.zip -C $Destination pgsql/bin pgsql/lib pgsql/share pgsql/server_license.txt pgsql/commandlinetools_3rd_party_licenses.txt
if ($LASTEXITCODE) { throw 'Cannot unpack PostgreSQL.' }

if ($WithAI) {
    New-Item -ItemType Directory -Path "$Destination/llama" | Out-Null
    tar.exe -xf .work/llama.zip -C "$Destination/llama" '*.dll' 'llama-server.exe' 'LICENSE*'
    if ($LASTEXITCODE) { throw 'Cannot unpack llama.cpp.' }
    Get-ArchGuardAsset "$Destination/llama/LICENSE" 'https://raw.githubusercontent.com/ggml-org/llama.cpp/b13435/LICENSE' '94f29bbed6a22c35b992c5c6ebf0e7c92f13b836b90f36f461c9cf2f0f1d010d'
    Get-ArchGuardAsset "$Destination/llama/LICENSE-Qwen" 'https://huggingface.co/Qwen/Qwen3-4B-Instruct-2507/raw/main/LICENSE' '832dd9e00a68dd83b3c3fb9f5588dad7dcf337a0db50f7d9483f310cd292e92e'
    Copy-Item windows/Download.ps1 $Destination
    Copy-Item $model "$Destination/llama/model.gguf"
}
Copy-Item windows/ArchGuard.ps1, windows/Start.cmd, windows/Stop.cmd $Destination
Write-Host "Ready. Run $Destination\Start.cmd"
