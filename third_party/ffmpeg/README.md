# FFmpeg 9.1 の対応ソースと再ビルド

BeMusicSeeker は、動画の復号と画素形式の変換に FFmpeg 9.1 の Windows x64 共有ライブラリを使用します。配布 DLL には GNU Lesser General Public License バージョン 2.1 以降（LGPL-2.1-or-later）が適用されます。出典と著作権表示は対応ソース内で確認できます。[FFmpeg のライセンス案内](https://ffmpeg.org/legal.html)、[同梱 LGPL 2.1 本文](../licenses/03-LGPL-2.1.txt)

## 配布ファイルと対応ソース

アプリの ZIP の `libs/x64/` には次の4本と `bms_video.dll` が入ります。対応ソースと再ビルドに必要なファイルは、入手したアプリと同じタグの GitHub リリースにある **Source code (zip)** に含まれます。このディレクトリ `third_party/ffmpeg/` と、ブリッジのソースがある `native/VideoBridge/` を参照してください。[GitHub リリース一覧](https://github.com/Neeted/bemusicseeker-unofficial-fork/releases)

| DLL | ライブラリのバージョン | サイズ (B) | SHA-256 |
| --- | --- | ---: | --- |
| `avcodec-63.dll` | 63.24.100 | 6,614,528 | `04607d448cee1f4b16800a46ee359e1997c765216b59908d56a297c3e68327fa` |
| `avformat-63.dll` | 63.16.100 | 697,856 | `7e3d3e6eae273b08a28bae8b6cf9aa7a2bed67b22e6f5c351863b72ce1133b1e` |
| `avutil-61.dll` | 61.19.100 | 895,488 | `fd3c160f876f7798055b1fc9a8c93d455868b2f4352d72618125528ef8567460` |
| `swscale-10.dll` | 10.5.100 | 1,829,888 | `d05d402c5c4b6fc5e9f4aa7164c1a73d6122a9d46a79138b71bedafeb4c85d8e` |

[同梱の対応ソース](ffmpeg-9.1.tar.xz)は FFmpeg プロジェクトが公開したアーカイブの原本です。サイズは 12,557,532 B、SHA-256 は `1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433` です。公開鍵のフィンガープリント `FCF986EA15E6E293A5644F10B4322F04D67658D8` で切り離し署名を確認しました。アーカイブには `LICENSE.md`、`COPYING.LGPLv2.1`、`CREDITS` と各ソースファイルの著作権表示が含まれます。[配布元](https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz)、[切り離し署名](https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz.asc)、[公式の署名確認手順](https://ffmpeg.org/download.html#release-verification)

採用したビルドでは、ローカルファイルから動画を読み込み、ソフトウェアで復号します。FFmpeg の GPL・バージョン3・nonfree オプションと外部ライブラリの自動検出を無効にしています。有効な入力形式、デコーダー、パーサーと、その他の構成オプションはスクリプト内の `configure` 呼び出しに記載しています。[ビルドスクリプト](build-sdk.sh)

DLL に含まれる MinGW-w64 ランタイムの著作権表示とライセンスを同梱しています。ソースのリビジョンは llvm-mingw 20240619 のビルドスクリプトで指定されています。[ランタイムのライセンス](../licenses/26-MinGW-w64-runtime.txt)、[MinGW-w64 のソース](https://github.com/mingw-w64/mingw-w64/tree/7c9cfe6708cafc83c14a2654308b2db62b126eae)、[llvm-mingw のビルドスクリプト](https://github.com/mstorsjo/llvm-mingw/blob/20240619/build-mingw-w64.sh)

## 再ビルド

Ubuntu 20.04 x86_64 で Bash、GNU make、GCC、tar、xz、Perl を使用します。空の作業ディレクトリに、このディレクトリから `ffmpeg-9.1.tar.xz` と `build-sdk.sh` をコピーし、次の2つのアーカイブも置きます。

| 入力 | SHA-256 |
| --- | --- |
| [llvm-mingw 20240619 UCRT Ubuntu 20.04 x86_64](https://github.com/mstorsjo/llvm-mingw/releases/download/20240619/llvm-mingw-20240619-ucrt-ubuntu-20.04-x86_64.tar.xz) | `27d33157cc252c29ad6f777a96a0d94176fea1b534ff09b5071485def143b90e` |
| [NASM 2.16.03](https://www.nasm.us/pub/nasm/releasebuilds/2.16.03/nasm-2.16.03.tar.xz) | `1412a1c760bbd05db026b6c0d1657affd6631cd0a63cddb6f73cc6d4aa616148` |

作業ディレクトリで次を実行します。

```sh
tar --no-same-owner -xf ffmpeg-9.1.tar.xz
tar --no-same-owner -xf llvm-mingw-20240619-ucrt-ubuntu-20.04-x86_64.tar.xz
tar --no-same-owner -xf nasm-2.16.03.tar.xz
(cd nasm-2.16.03 && ./configure && make -j2 nasm)
mkdir -p nasm-tools/bin
cp nasm-2.16.03/nasm nasm-tools/bin/
bash build-sdk.sh configure
JOBS=2 bash build-sdk.sh build
```

`sdk/bin/` に4本の DLL と MSVC 用のインポートライブラリ、`sdk/include/` に公開ヘッダー、`sdk/lib/` に MinGW 用のインポートライブラリが生成されます。

## DLL の差し替え

アプリを終了し、配布パッケージの `libs/x64/` にある4本の FFmpeg DLL を、元のファイル名を保ってインターフェース互換の Windows x64 ビルドで置き換えてからアプリを再起動します。アプリは同じディレクトリの `bms_video.dll` を介して FFmpeg を動的にリンクします。ブリッジのソースと再ビルド手順も、同じ Source code (zip) で確認できます。[VideoBridge のソースと手順](../../native/VideoBridge/README.md)

利用者自身の使用を目的とする改変と、その改変のデバッグに必要なリバースエンジニアリングが認められています。
