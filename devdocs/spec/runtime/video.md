# 動画素材の復号

## 目的と適用範囲

Windows x64 の譜面ビューアーが、ローカルの動画ファイルから指定時刻の映像を取り出すための契約です。動画イベントの選択と曲時計の換算は呼出側が担当します。

## 用語

- **素材内時刻**は、素材の最初に表示する映像フレームをゼロとした経過時間です。コンテナに記録された提示時刻の原点と異なることがあります。
- **BGRA32** は、青・緑・赤・アルファを各1バイトとする画素形式です。その他の用語は[共通用語集](../glossary.md)に従います。

## 仕様

### 時刻と画素

`FfmpegVideoDecoder.Open` で動画素材を開き、`ReadFrame` にはゼロ以上の素材内時刻を渡します。指定時刻までに表示が始まった最後のフレームを返し、素材末尾を過ぎた場合は最終フレームを返します。順に読む場合と開いた直後に目的の時刻へ移る場合で、画素の選択は同じです。素材に含まれる音声ストリームは再生しません。

連続再生では復号位置を引き継ぎます。時刻でシークできる素材はキーフレームから必要な表示時刻まで進めます。時刻を記録していない MPEG 映像単体の後方シークでは、先頭からフレームの表示時間を積み上げます。提示順序が復号順序と異なる動画でも、デコーダーに残る末尾のフレームまで読み出します。MPEG の末尾などで提示時刻を持たないフレームは、直前のフレームの表示時間を使って位置を決めます。

`VideoFrame` の画素は上から下へ隙間なく並び、1行の長さは幅の4倍です。同じ表示フレームへの連続した照会は同じ画素を共有します。返却済みの画素は、次の読み取りや素材の破棄後も参照できます。

### 素材の寿命と失敗

一つの素材を一つのバックグラウンド処理が所有し、読み取りと破棄を順に行います。処理中の取消には `CancellationToken` を使います。読み取り中に取消や復号エラーが発生した場合は素材を閉じ、再度必要になったときは開き直します。欠落したファイルはファイル操作の例外、復号できない素材は `InvalidDataException`、取消は `OperationCanceledException` で呼出側へ伝えます。

### 配布

映像を初めて開く際に、アプリの `libs/x64/` にある `bms_video.dll` と、ブリッジが動的リンクする FFmpeg 9.1 の4ライブラリを読み込みます。アプリの ZIP には映像用 DLL 5本、英日第三者通知、LGPL 2.1 本文、MinGW-w64 ランタイムのライセンスを収録します。対応ソースは、アプリと同じタグの GitHub リリースに GitHub が自動で付ける `Source code (zip)` で提供します。タグのツリーには、FFmpeg 公式アーカイブの原本、ビルドスクリプト、ブリッジのソース、再ビルド手順とライセンスが含まれます。リリース処理による事前確認は[リリース手順](../development/release.md#下書きと公開)に記載します。ビルドの入力、ライブラリの版・ハッシュ、DLL の差し替え方は[再ビルド手順](../../../third_party/ffmpeg/README.md)に記載します。

検証する組み合わせは MPEG-PS の MPEG-1 Video と MPEG-2 Video、AVI の MPEG-4 Part 2、ASF の WMV2、MP4 の H.264、WebM の VP9 です。拡張子を使った[素材の探索](../../../BeMusicSeeker/Models/Resources/ChartResourceExtensions.cs)の対象には、これら以外の形式も含まれます。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 素材内時刻、前後の移動、末尾のフレーム | [FFmpeg ブリッジ](../../../native/VideoBridge/bms_video.c) | [FfmpegVideoDecoderTests](../../../tests/BeMusicSeeker.Windows.Tests/Playback/FfmpegVideoDecoderTests.cs)が実際の6形式を開き、指定位置の寸法と画素を既知の色列に照合します。複数のキーフレームを含む MPEG-1/2 では、画面に符号化したフレーム番号も読み取ります。 |
| 画素の所有、素材の切替、失敗と取消 | [マネージド入口](../../../BeMusicSeeker/Ribbit/Media/Video/FfmpegVideoDecoder.cs) | 同じ Windows テストで返却後の画素とファイル解放を確認します。 |
| x64 の DLL とライセンスの同梱 | [アプリプロジェクト](../../../BeMusicSeeker/BeMusicSeeker.csproj)、[配布レイアウト](../../../scripts/portable-package-layout.ps1) | [配布検証](../../../tests/BeMusicSeeker.TestSupport/Verification/DistributionArtifact.cs)で DLL の SHA-256 と PE を照合し、[配布テスト](../../../tests/BeMusicSeeker.Core.Tests/Verification/DistributionArtifactTests.cs)で欠落と改変を検出します。 |
| 同じタグへの対応ソースの配布 | [リリーススクリプト](../../../scripts/release.ps1) | [リリーススクリプトのテスト](../../../tests/BeMusicSeeker.Core.Tests/Verification/ReleaseScriptVersionSourceTests.cs)で、対応ソースの欠落・改変による停止と、公開資産がアプリ ZIP だけであることを確認します。 |

## 関連資料

[音声実行基盤](audio.md)、[ポータブル更新](../integration/portable-update.md)を参照します。
