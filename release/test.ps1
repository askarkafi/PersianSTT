param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Folder).Path
$cli = Join-Path $root 'persianstt.exe'
$gui = Join-Path $root 'PersianSTT.GUI.exe'
if ([Reflection.AssemblyName]::GetAssemblyName($gui).Version.ToString(3) -ne '0.1.0') {
    throw 'Incorrect GUI version'
}
$test = Join-Path ([IO.Path]::GetTempPath()) ("PersianSTT test " + [guid]::NewGuid())
New-Item $test -ItemType Directory | Out-Null
$originalPath = $env:Path
Push-Location $test
try {
    $env:Path = "$env:windir\System32;$env:windir"
    $help = & $cli --help
    if ($LASTEXITCODE -or $help -notmatch 'persianstt') { throw 'CLI help failed' }
    # Synthetic one-second mono PCM. No recordings are checked in.
    $wav = Join-Path $test 'sample 01.wav'
    $writer = [IO.BinaryWriter]::new([IO.File]::Open($wav, 'CreateNew'))
    try {
        $writer.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
        $writer.Write([int]32036)
        $writer.Write([Text.Encoding]::ASCII.GetBytes('WAVEfmt '))
        $writer.Write([int]16)
        $writer.Write([int16]1)
        $writer.Write([int16]1)
        $writer.Write([int]16000)
        $writer.Write([int]32000)
        $writer.Write([int16]2)
        $writer.Write([int16]16)
        $writer.Write([Text.Encoding]::ASCII.GetBytes('data'))
        $writer.Write([int]32000)
        $writer.Write([byte[]]::new(32000))
    } finally { $writer.Dispose() }
    $duration = & "$root\ffprobe.exe" -v error -protocol_whitelist file -show_entries format=duration -of csv=p=0 $wav
    if ($LASTEXITCODE -or $duration -notmatch '^1\.0+') { throw "Bad duration: $duration" }
    foreach ($model in 'fa','en-fa') {
        $out = Join-Path $test "$model.txt"
        & $cli $wav $out $model 2
        if ($LASTEXITCODE -or !(Test-Path $out)) { throw "Conversion failed: $model" }
        Set-Content -LiteralPath $out -Value 'preserve'
        & $cli $wav $out $model 2
        if (!$LASTEXITCODE -or (Get-Content $out -Raw).Trim() -ne 'preserve') { throw 'Overwrite detected' }
    }
    foreach ($invalid in @('unknown 4','fa 0','fa 65')) {
        $values = $invalid.Split(' ')
        & $cli $wav bad.txt $values[0] $values[1]
        if (!$LASTEXITCODE -or (Test-Path bad.txt)) { throw 'Invalid arguments accepted' }
    }
    & $cli $gui bad.txt
    if (!$LASTEXITCODE -or (Test-Path bad.txt)) { throw 'Invalid media accepted' }
    Write-Host 'Portable checks passed'
    $global:LASTEXITCODE = 0
} finally {
    Pop-Location
    $env:Path = $originalPath
    try { [IO.Directory]::Delete($test, $true) } catch { Write-Warning $_.Exception.Message }
}


