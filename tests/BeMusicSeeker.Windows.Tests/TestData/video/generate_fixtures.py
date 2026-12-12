"""独立した RGB24 の入力から、映像復号テストの固定入力を FFmpeg 7.1 で生成する。"""

import argparse
from pathlib import Path
import subprocess


def encode_color_fixtures(ffmpeg, output):
    formats = [
        ("rgb-mpeg1.mpg", "mpeg1video", ["-q:v", "2", "-f", "mpeg"]),
        ("rgb-mpeg2.mpg", "mpeg2video", ["-q:v", "2", "-bf", "1", "-f", "vob"]),
        ("rgb-mpeg4.avi", "mpeg4", ["-q:v", "2"]),
        ("rgb-wmv2.wmv", "wmv2", ["-q:v", "2"]),
        ("rgb-h264.mp4", "libx264", ["-crf", "18", "-bf", "2", "-x264-params", "b-adapt=0:scenecut=0"]),
        ("rgb-vp9.webm", "libvpx-vp9", ["-crf", "24", "-b:v", "0", "-lag-in-frames", "0"]),
    ]
    width, height = 64, 48
    colors = [(255, 0, 0), (0, 255, 0), (0, 0, 255)]
    raw_rgb = b"".join(bytes(color) * (width * height * 2) for color in colors)
    for name, encoder, options in formats:
        subprocess.run([
            ffmpeg, "-hide_banner", "-loglevel", "error", "-y",
            "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{width}x{height}",
            "-r", "25", "-threads", "1", "-i", "pipe:0", "-an", "-filter_threads", "1",
            "-c:v", encoder, "-pix_fmt", "yuv420p", "-threads", "1",
            "-fflags", "+bitexact", "-flags:v", "+bitexact", *options, str(output / name),
        ], input=raw_rgb, check=True)


def encode_numbered_fixtures(ffmpeg, output):
    formats = [
        ("index-mpeg1.mpg", ["-c:v", "mpeg1video", "-q:v", "3", "-g", "15", "-f", "mpeg"]),
        ("index-mpeg2.mpg", ["-c:v", "mpeg2video", "-q:v", "3", "-bf", "2", "-g", "15", "-f", "vob"]),
    ]
    # 左から下位ビットの順に幅8画素の帯を並べ、黒を0、白を1とする。
    height = 32
    frames = []
    for frame_number in range(160):
        row = b"".join(bytes([255 * ((frame_number >> bit) & 1)]) * (8 * 3) for bit in range(8))
        frames.append(row * height)
    raw_rgb = b"".join(frames)
    for name, options in formats:
        subprocess.run([
            ffmpeg, "-y", "-hide_banner", "-loglevel", "error",
            "-f", "rawvideo", "-pix_fmt", "rgb24", "-video_size", f"64x{height}", "-r", "25", "-i", "pipe:0",
            *options, "-pix_fmt", "yuv420p", "-threads", "1", "-filter_threads", "1", str(output / name),
        ], input=raw_rgb, check=True)
    subprocess.run([
        ffmpeg, "-y", "-hide_banner", "-loglevel", "error",
        "-i", str(output / "index-mpeg1.mpg"), "-an", "-c:v", "copy", "-f", "mpeg1video",
        str(output / "index-mpeg1.m1v"),
    ], check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ffmpeg", required=True, help="生成に使う FFmpeg 7.1 CLI のパス")
    parser.add_argument("--output", type=Path, default=Path(__file__).resolve().parent, help="動画の出力先")
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    encode_color_fixtures(args.ffmpeg, args.output)
    encode_numbered_fixtures(args.ffmpeg, args.output)


if __name__ == "__main__":
    main()
