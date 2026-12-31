#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
archive=$(awk '{print $2}' ffmpeg.sha256)
mkdir -p ../target/media
out=$(cd ../target/media && pwd)
cp ffmpeg.sha256 build-ffmpeg.sh "$out/"
cd "$out"
if [[ ! -f "$archive" ]]; then
  curl -fLsS --retry 3 "https://ffmpeg.org/releases/$archive" -o "$archive"
fi
sha256sum -c ffmpeg.sha256
tar -xf "$archive"
cd "${archive%.tar.xz}"
# Decode local media only. No devices, external codecs, network or GPL options.
./configure --disable-autodetect --disable-network --disable-doc --disable-debug \
  --disable-avdevice --disable-swscale --disable-ffplay --disable-x86asm \
  --disable-everything --enable-protocol=file,pipe \
  --enable-demuxer=aac,ac3,aiff,amr,ape,asf,avi,caf,eac3,flac,flv,matroska,mov,mp3,mpegps,mpegts,ogg,wav,wv \
  --enable-parser=aac,aac_latm,ac3,flac,mpegaudio,opus,vorbis \
  --enable-decoder=aac,aac_latm,ac3,eac3,aac_fixed,alac,amrnb,amrwb,ape,flac,mp1,mp2,mp3,mp3float,opus,vorbis,wavpack,wmav1,wmav2,wmapro,wmavoice \
  --enable-decoder=pcm_alaw,pcm_mulaw,pcm_u8,pcm_s8,pcm_s16le,pcm_s16be,pcm_s24le,pcm_s24be,pcm_s32le,pcm_s32be,pcm_f32le,pcm_f32be,pcm_f64le,pcm_f64be,adpcm_ima_wav,adpcm_ms \
  --enable-filter=aresample,aformat,anull,atrim,abuffer,abuffersink \
  --enable-encoder=pcm_f32le --enable-muxer=pcm_f32le --extra-ldflags=-static
make -j"$(nproc)" ffmpeg.exe ffprobe.exe >build.log || { tail -50 build.log; exit 1; }
grep -q '^#define CONFIG_PCM_F32LE_MUXER 1' config_components.h
grep -q '^#define CONFIG_PCM_F32LE_ENCODER 1' config_components.h
cp ffmpeg.exe ffprobe.exe config.h "$out/"
cp ffbuild/config.mak "$out/"
./ffmpeg.exe -L > "$out/license.txt" 2>&1
grep -q 'Lesser General Public License' "$out/license.txt"
./ffprobe.exe -version >> "$out/license.txt"
gcc --version >> "$out/license.txt"
pacman -Q > "$out/packages.txt"
cp COPYING.LGPLv2.1 "$out/"
