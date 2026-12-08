# FFmpeg 動画復号ブリッジ

Windows x64 向けの `bms_video.dll` は、FFmpeg 9.1 の `avformat`、`avcodec`、`avutil`、`swscale` を動的リンクします。[公開 C ABI](bms_video.h) は映像フレームを先頭行から並ぶ BGRA で返します。入力内の音声パケットは読み飛ばします。

## ビルド

[FFmpeg SDK の生成手順](../../third_party/ffmpeg/README.md)に従い、生成先の `include` と `bin` を用意します。配布用ブリッジのビルドには Visual Studio 18 の MSVC 19.51.36260 を使用します。x64 Native Tools Command Prompt を開き、リポジトリのルートで次を実行します。

```cmd
native\VideoBridge\build-x64.cmd "C:\path\to\sdk" artifacts\VideoBridge
certutil -hashfile artifacts\VideoBridge\bms_video.dll SHA256
```

ビルドでは静的 CRT（`/MT`）と決定的な出力（`/Brepro`）を指定します。生成 DLL の置き場所は `vendor/native/x64/bms_video.dll` です。採用 DLL を更新する場合は配布する依存のハッシュも同じ変更で更新します。
