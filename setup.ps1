param([switch]$Bilingual)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$manifest = Get-Content release/models.json -Raw | ConvertFrom-Json
$base = $manifest.url.Replace('{revision}', $manifest.revision)
New-Item -ItemType Directory -Force models | Out-Null
foreach ($entry in $manifest.files.PSObject.Properties) {
    $name = $entry.Name
    if ($name.StartsWith('en-') -and !$Bilingual) { continue }
    $dest = Join-Path "$PSScriptRoot\models" $name
    if (Test-Path -LiteralPath $dest) {
        if ((Get-FileHash -LiteralPath $dest).Hash -ne $entry.Value.sha256) {
            throw "Invalid model: $name. Move it aside and run setup again."
        }
        continue
    }
    $archive = [IO.Path]::GetTempFileName()
    $temp = "$dest.$PID.tmp"
    try {
        Invoke-WebRequest "$base/$name.gz" -OutFile $archive -UseBasicParsing
        if ((Get-FileHash $archive).Hash -ne $entry.Value.gzip) { throw "Archive mismatch: $name" }
        $gzip = [IO.Compression.GZipStream]::new([IO.File]::OpenRead($archive), [IO.Compression.CompressionMode]::Decompress)
        try {
            $file = [IO.File]::Open($temp, 'CreateNew')
            try { $gzip.CopyTo($file) } finally { $file.Dispose() }
        } finally { $gzip.Dispose() }
        if ((Get-FileHash $temp).Hash -ne $entry.Value.sha256) { throw "Hash mismatch: $name" }
        [IO.File]::Move($temp, $dest)
    } finally {
        foreach ($path in $archive, $temp) {
            try { [IO.File]::Delete($path) } catch { Write-Warning "Temporary file cleanup failed: $path" }
        }
    }
}
cargo build --release --offline --locked
if ($LASTEXITCODE) { throw 'Cargo build failed' }
Copy-Item target\release\persianstt.exe . -Force
& "$PSScriptRoot\build-gui.ps1"
