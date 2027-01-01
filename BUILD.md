# Build and verify PersianSTT 0.1.0

Use 64-bit Windows 10/11, PowerShell 7, stable Rust (edition 2024, x86_64-pc-windows-msvc with Visual Studio C++ Build Tools, or the GNU Windows toolchain), and the .NET Framework 4.x x64 C# compiler. The runtime requires no build tools. Use a fresh directory. Workflows use a read-only token for builds, with write permission limited to the tagged release job.

1. In MSYS2 UCRT64 install make, curl, tar, xz, diffutils and mingw-w64-ucrt-x86_64-gcc. Run `bash release/build-ffmpeg.sh` from the repository. This checks the SHA-256 of the upstream source tarball, uses the internal audio codecs and builds the two LGPL executables in target/media. The local file and pipe protocols are enabled. The release includes the complete corresponding FFmpeg source separately, together with configure flags and the MSYS2 package list.
2. Run these commands in PowerShell from the repository root.

```powershell
$env:RUSTFLAGS = "--remap-path-prefix=$PWD=. -Ctarget-feature=+crt-static"
./setup.ps1 -Bilingual
Copy-Item target/media/ffmpeg.exe, target/media/ffprobe.exe .
./release/test.ps1 -Folder .
./release/package.ps1
```

The setup script fetches model archives pinned in [models.json](release/models.json), verifies compressed and decompressed SHA-256, and builds locked local Rust dependencies offline. Use a Rust installation with the standard library copyright file. For the GUI only, run ./build-gui.ps1. Both media executables belong next to the CLI and GUI. For a local speech smoke test use ./smoke.ps1 -Sample "input.wav" with your own speech sample. Generated files stay under runs.

The packaging script uses an explicit allowlist, creates two ZIPs in a clean dist folder, writes SHA-256 and repeats model, CLI, decoding and failure checks after extraction. CI uses generated silence and records no private media. The tests check loading, file handling and conversion plumbing. Accuracy evaluation requires speech with human annotations.

## Live beta validation

This branch builds v0.2.0-beta.1 in dist/0.2.0-beta.1 and uses the same checked FFmpeg sources as 0.1.0. It has read-only workflow permissions and no publishing step. No GitHub push is required for local packaging. The main branch and the original tagged workflow retain their previous behavior.

Run ./tests/live.ps1 -Folder . from the built directory. Tests compile a throwaway harness against the actual session classes, inject synthetic silence and input exceptions, and communicate with the real CLI. Both file and live checks run after extraction during packaging. The interactive hardware checklist and measurements are in docs/live-tests.md.

## Trust boundary


Use trusted local media. Keep the application directory and models protected against untrusted writes. The app launches bundled executables by absolute path. It does not load recognition code from network services or pass media paths to a command shell. For vulnerability reports use GitHub private vulnerability reporting if enabled. Do not post personal media or identifying transcripts in public issues.
