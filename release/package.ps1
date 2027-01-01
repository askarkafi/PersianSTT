$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
$version = '0.2.0-beta.1'
$baseName = "PersianSTT-v$version-Windows-x64-Portable"
$work = Join-Path $PWD "target/stage-$([guid]::NewGuid())"
$src = Join-Path $work 'sources'
$bin = Join-Path $work 'portable'
$media = Join-Path $PWD 'target/media'
$dist = Join-Path $PWD "dist/$version"
New-Item -ItemType Directory -Force -Path $src, "$bin/models", "$bin/licenses", $dist | Out-Null
function Copy-Files($folder,$files,$output) {
    foreach ($file in $files) {
        Copy-Item -LiteralPath (Join-Path $folder $file) -Destination $output -ErrorAction Stop
    }
}

$archive = ((Get-Content release/ffmpeg.sha256 -Raw).Trim() -split '\s+')[1]
if ((Get-FileHash "$media/$archive").Hash -ne ((Get-Content release/ffmpeg.sha256 -Raw) -split '\s+')[0]) {
    throw 'FFmpeg source mismatch'
}
Copy-Files $media @($archive,'build-ffmpeg.sh','ffmpeg.sha256','packages.txt','COPYING.LGPLv2.1') $src
Copy-Files . @('persianstt.exe','PersianSTT.GUI.exe','LICENSE','THIRD-PARTY.txt') $bin
Copy-Item release/README-fa.txt "$bin/README-fa.txt"
Copy-Files $media @('ffmpeg.exe','ffprobe.exe') $bin
Copy-Item "$media/license.txt" "$bin/licenses/FFmpeg-build.txt"
Copy-Files licenses @('LGPL-2.1.txt','Rust-MIT.txt','Rust-credits.txt','Silero-VAD-MIT.txt') "$bin/licenses"
$rustRoot = rustc --print sysroot
Copy-Item "$rustRoot/share/doc/rust/COPYRIGHT-library.html" "$bin/licenses/Rust-library.html"
$models = Get-Content release/models.json -Raw | ConvertFrom-Json
foreach ($item in $models.files.PSObject.Properties) {
    $path = "models/$($item.Name)"
    if ((Get-FileHash $path).Hash -ne $item.Value.sha256) { throw "Incorrect model: $path" }
    Copy-Item $path "$bin/models"
}
$manifest = foreach ($file in (Get-ChildItem $bin -File -Recurse | Sort-Object FullName)) {
    $hash = (Get-FileHash $file.FullName).Hash.ToLowerInvariant()
    "$hash  " + $file.FullName.Substring($bin.Length + 1).Replace('\','/')
}
$manifest | Set-Content "$bin/SHA256SUMS.txt" -Encoding ascii
Add-Type -AssemblyName System.IO.Compression.FileSystem
$sums = foreach ($entry in @(@($src,"FFmpeg-sources-v0.1.0.zip"),@($bin,"$baseName.zip"))) {
    $zip = Join-Path $dist $entry[1]
    if (Test-Path $zip) { throw "Use an empty dist directory: $zip" }
    [IO.Compression.ZipFile]::CreateFromDirectory($entry[0], $zip)
    (Get-FileHash $zip).Hash.ToLowerInvariant() + '  ' + $entry[1]
}
$sums | Set-Content "$dist/SHA256SUMS.txt" -Encoding ascii
$clean = Join-Path $work 'Extracted x64'
[IO.Compression.ZipFile]::ExtractToDirectory("$dist/$baseName.zip", $clean)
& "$PSScriptRoot/test.ps1" -Folder $clean
& "$PWD/tests/live.ps1" -Folder $clean
Get-Content "$dist/SHA256SUMS.txt"
