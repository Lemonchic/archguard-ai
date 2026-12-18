param([switch]$WithAI)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    throw 'Install Docker with the Compose plugin before running start.ps1.'
}
if (-not (Test-Path -LiteralPath .env)) {
    function New-ArchGuardSecret {
        $bytes = [byte[]]::new(32)
        $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
        try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
        [BitConverter]::ToString($bytes).Replace('-', '')
    }
    @("POSTGRES_PASSWORD=$(New-ArchGuardSecret)", 'ADMIN_NAME=admin', "ADMIN_PASSWORD=$(New-ArchGuardSecret)") |
        Set-Content -LiteralPath .env -Encoding ASCII
    Write-Host 'Generated local credentials in .env (ignored by Git).'
}
$compose = @('compose','-f','compose.yaml')
if ($WithAI) {
    . "$PSScriptRoot/windows/Download.ps1"
    New-Item -ItemType Directory -Force -Path models | Out-Null
    Get-ArchGuardModel 'models/Qwen3-4B-Instruct-2507-Q4_K_M.gguf'
    $compose += @('-f','compose.ai.yaml')
}
docker @compose up --build --wait --wait-timeout 240
if ($LASTEXITCODE) { throw 'Check docker compose logs.' }
docker @compose port web 8080
Write-Host 'Sign in using ADMIN_NAME and ADMIN_PASSWORD from .env.'
