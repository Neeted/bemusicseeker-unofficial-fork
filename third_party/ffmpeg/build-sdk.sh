#!/usr/bin/env bash
set -euo pipefail
root="$(cd "$(dirname "$0")" && pwd)"
cd "$root"
prefix="$root/sdk"
host_tools="$root/llvm-mingw-20240619-ucrt-ubuntu-20.04-x86_64"
export PATH="$host_tools/bin:$root/nasm-tools/bin:$PATH" TMPDIR="$root/scratch"
mkdir -p "$TMPDIR" "$prefix" "$root/build"
cd "$root/build"
case "${1:-configure}" in
configure)
    ../ffmpeg-9.1/configure --prefix=/sdk --arch=x86_64 --target-os=mingw32 --enable-cross-compile \
        --cross-prefix=x86_64-w64-mingw32- --cc=x86_64-w64-mingw32-clang --cxx=x86_64-w64-mingw32-clang++ \
        --enable-shared --disable-static --disable-autodetect --disable-everything --disable-programs \
        --disable-network --disable-swresample --disable-avdevice --disable-avfilter \
        --disable-doc --disable-debug --disable-iconv --disable-gpl --disable-nonfree --disable-version3 \
        --enable-avformat --enable-avcodec --enable-avutil --enable-swscale --enable-protocol=file \
        --enable-demuxer=asf,avi,flv,h263,h264,hevc,ivf,m4v,matroska,mjpeg,mov,mpegps,mpegts,mpegvideo,ogg,vc1 \
        --enable-decoder=cinepak,dvvideo,ffv1,flv,h261,h263,h263i,h264,hevc,huffyuv,indeo2,indeo3,indeo4,indeo5,mjpeg,mjpegb,mpeg1video,mpeg2video,mpeg4,msmpeg4v1,msmpeg4v2,msmpeg4v3,msrle,msvideo1,rawvideo,theora,vc1,vp3,vp5,vp6,vp6a,vp6f,vp8,vp9,wmv1,wmv2,wmv3 \
        --enable-parser=h261,h263,h264,hevc,mjpeg,mpeg4video,mpegvideo,vc1,vp8,vp9
    ;;
build)
    make -j"${JOBS:-4}"
    make -j"${JOBS:-4}" DESTDIR="$root" install
    ;;
esac
