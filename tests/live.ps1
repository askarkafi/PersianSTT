param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
$bin = (Resolve-Path -LiteralPath $Folder).Path
$test = Join-Path $bin ("LiveChecks-" + [guid]::NewGuid() + ".exe")
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
try {
    & $compiler /nologo /target:exe /platform:x64 /codepage:65001 /out:"$test" "$project\gui\Wasapi.cs" "$project\gui\LiveSession.cs" "$PSScriptRoot\LiveChecks.cs"
    if ($LASTEXITCODE) { throw 'Cannot compile live checks' }
    $other = (Get-ChildItem -LiteralPath "$bin\models" | Where-Object BaseName -like '*-fa').BaseName
    if (!$other) { throw 'Bilingual model is required' }
    & $test $other
    if ($LASTEXITCODE) { throw 'Live assertions failed' }
} finally {
    if (Test-Path -LiteralPath $test) { [IO.File]::Delete($test) }
}
