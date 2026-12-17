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
    $file = 'Qwen3-4B-Instruct-2507-Q4_K_M.gguf'
    $revision = 'a06e946bb6b655725eafa393f4a9745d460374c9'
    $hash = '3605803b982cb64aead44f6c1b2ae36e3acdb41d8e46c8a94c6533bc4c67e597'
    New-Item -ItemType Directory -Force -Path models | Out-Null
    if (-not (Test-Path -LiteralPath "models/$file")) {
        curl.exe --fail --location --retry 3 "https://huggingface.co/unsloth/Qwen3-4B-Instruct-2507-GGUF/resolve/$revision/$file" --output "models/$file.part"
        if ($LASTEXITCODE -or (Get-FileHash -LiteralPath "models/$file.part").Hash -ne $hash) { throw 'Model download or checksum failed.' }
        Rename-Item -LiteralPath "models/$file.part" -NewName $file
    } elseif ((Get-FileHash -LiteralPath "models/$file").Hash -ne $hash) { throw 'Model checksum failed.' }
    $compose += @('-f','compose.ai.yaml')
}
docker @compose up --build --wait --wait-timeout 240
if ($LASTEXITCODE) { throw 'Check docker compose logs.' }
docker @compose port web 8080
Write-Host 'Sign in using ADMIN_NAME and ADMIN_PASSWORD from .env.'
