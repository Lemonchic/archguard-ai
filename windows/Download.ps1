function Get-ArchGuardHash([string]$path) {
    $stream = [IO.File]::OpenRead((Resolve-Path -LiteralPath $path).Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
    finally { $stream.Dispose(); $sha.Dispose() }
}

function Get-ArchGuardAsset([string]$path, [string]$url, [string]$sha256) {
    if (Test-Path -LiteralPath $path) {
        if ((Get-ArchGuardHash $path) -ne $sha256) { throw "Checksum mismatch: $path" }
        return
    }
    if (!(Test-Path -LiteralPath "$path.part") -or (Get-ArchGuardHash "$path.part") -ne $sha256) {
        Write-Host "Downloading $path"
        curl.exe --fail --location --retry 3 --silent --show-error $url --output "$path.part"
        if ($LASTEXITCODE -or (Get-ArchGuardHash "$path.part") -ne $sha256) {
            throw "Download or checksum failed: $path"
        }
    }
    Rename-Item -LiteralPath "$path.part" -NewName ([IO.Path]::GetFileName($path))
}

function Get-ArchGuardModel([string]$path) {
    $revision = 'a06e946bb6b655725eafa393f4a9745d460374c9'
    $url = "https://huggingface.co/unsloth/Qwen3-4B-Instruct-2507-GGUF/resolve/$revision/Qwen3-4B-Instruct-2507-Q4_K_M.gguf?download=true"
    Get-ArchGuardAsset $path $url '3605803b982cb64aead44f6c1b2ae36e3acdb41d8e46c8a94c6533bc4c67e597'
}
