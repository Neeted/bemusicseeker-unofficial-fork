# FFmpeg 動画復号ブリッジ

Windows x64 向けの `bms_video.dll` は、FFmpeg 9.1 の `avformat`、`avcodec`、`avutil`、`swscale` を動的リンクします。[公開 C ABI](bms_video.h) は映像フレームを先頭行から並ぶ BGRA で返します。入力内の音声パケットは読み飛ばします。[VideoBridge のライセンス](../../LICENSE)

## ビルド

[FFmpeg SDK の生成手順](../../third_party/ffmpeg/README.md)に従い、生成先の `include` と `bin` を用意します。配布用ブリッジのビルドには Visual Studio 18 の MSVC 19.51.36260 を使用します。x64 Native Tools Command Prompt を開き、リポジトリのルート（GitHub リリースの Source code (zip) では、展開してできる最上位のフォルダー）で次を実行します。`C:\path\to\sdk` には生成した SDK のディレクトリを指定します。

```cmd
native\VideoBridge\build-x64.cmd "C:\path\to\sdk" artifacts\VideoBridge
certutil -hashfile artifacts\VideoBridge\bms_video.dll SHA256
```

ビルドでは静的 CRT（`/MT`）と決定的な出力（`/Brepro`）を指定します。

リポジトリで配布用ブリッジを更新する場合は、生成した DLL を `vendor/native/x64/bms_video.dll` に置き、配布する依存のハッシュも更新します。
