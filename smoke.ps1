param([Parameter(Mandatory)][string]$Sample)
$ErrorActionPreference = 'Stop'
$cli = Join-Path $PSScriptRoot 'persianstt.exe'
$work = Join-Path $PSScriptRoot "runs\smoke-$([guid]::NewGuid())"
New-Item -ItemType Directory -Path $work | Out-Null
$clip = Join-Path $work 'clip 20.wav'
ffmpeg -nostdin -v error -i $Sample -t 20 -ac 1 -ar 16000 $clip
if ($LASTEXITCODE) { throw 'Failed to prepare test clip' }
foreach ($pack in 'fa', 'en-fa') {
    $out = Join-Path $work "$pack.txt"
    & $cli $clip $out $pack 4
    if ($LASTEXITCODE -or !(Get-Content $out -Raw -Encoding utf8).Trim()) { throw "Empty result: $pack" }
    $hash = (Get-FileHash $out).Hash
    & $cli $clip $out $pack 4
    if (!$LASTEXITCODE -or (Get-FileHash $out).Hash -ne $hash) { throw 'Overwrite protection failed' }
}
$bad = Join-Path $work 'bad.txt'
& $cli "$PSScriptRoot\Cargo.toml" $bad
if (!$LASTEXITCODE -or (Test-Path $bad)) { throw 'Invalid input accepted' }
Write-Output 'Smoke checks passed'
