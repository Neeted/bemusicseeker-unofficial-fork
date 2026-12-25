# Everythingの直接IPCとリソースキーの大文字変換

Everythingの検索結果をC#で直接受信し、リソースキーの大文字変換を索引構築と譜面参照の両方で `ToUpperInvariant()` に揃える方針です。製品への移行は未完了です。現行の取得経路は[データと索引](../spec/core/data-and-indexes.md)、検索条件と索引範囲の判断は[Everythingの問い合わせと索引の範囲](everything-query-boundary.md)を参照してください。

## 検索結果を逐次処理する理由

現行の[ブリッジ](../../native/EverythingBridge/EverythingBridge.cpp)は、検索結果ごとのP/Invokeを既に避けています。一方、公式SDKが検索結果を全件保持した後にブリッジがパスを読み直し、集約した索引を受渡し用に詰め、[管理側](../../BeMusicSeeker/Models/Utils/Scanning/EverythingNative.cs)が配列と辞書に復号します。資源名を一度だけ処理する固定走査では、この中間表現を減らせます。

名前付きパイプの応答をC#で逐次読み、譜面ディレクトリが確定するまで資源名をディレクトリ別に保持し、所有者ごとの順引きと逆引きを直接構築します。実データで検索開始から逆引き完成までの時間とピークメモリが減り、C++での集約を残す性能上の必要性は確認されませんでした。C++からの直接IPC案は受渡し用の形式とその保守が残り、公式SDKをブリッジに静的に組み込む案はSDKの全件保持が残ります。

直接IPCでは、対応するEverythingの版・接続先と応答形式の互換性をアプリ側で維持する必要があります。途中までの結果を削除差分に使うと登録済みの譜面を失い得るため、全問い合わせの正常な終端を確認してから結果を公開します。正常な0件と受信失敗は区別します。

## リソースキーの一致を優先する理由

[管理側走査](../../BeMusicSeeker/Models/Utils/Scanning/ChartDirectoryScanBuilder.cs)、[譜面参照](../../BeMusicSeeker/Models/BmsLibraryInternal/Resources/ChartResourceSnapshot.cs)、[健康度](../../BeMusicSeeker/Models/BmsLibraryInternal/Maintenance/BmsLibraryMaintenanceService.cs)、[配置推定](../../BeMusicSeeker/Models/BmsLibraryInternal/Resources/ChartResourcePlacement.cs)は、正規化した譜面相対キーを [`ChartResourceKeyHash.GetLookupHash`](../../BeMusicSeeker/Models/Resources/ChartResourceKeyHash.cs) で大文字化してハッシュにします。現行のブリッジは `LCMapStringEx` の `LCMAP_UPPERCASE` を使います。[Windowsの既定の変換規則](https://learn.microsoft.com/en-us/windows/win32/api/winnls/nf-winnls-lcmapstringex)はファイルシステム向けで、同じ名前から作る索引と参照のキーが食い違うことがあります。

実際の画像名に含まれたタイトルケース文字 `ǋ`（U+01CB）は、検証環境のブリッジではそのまま残り、.NETの `ToUpperInvariant()` では `Ǌ`（U+01CA）になりました。[Unicode 17.0 の文字データ](https://www.unicode.org/Public/17.0.0/ucd/UnicodeData.txt)でもこの文字の大文字はU+01CAです。Windows側の変換に合わせると従来の索引を再現できましたが、譜面参照との不一致が残ります。実際にこの画像が欠落と誤判定されたかは確認できていません。

このため、相対ディレクトリとファイル名を含むリソースキー全体に、管理側と同じ変換を適用します。Windows上のファイルの同一性、実際のパス、譜面に記述された文字列、検索条件は変更しません。例示した一文字だけの特例や旧キーでの再検索は設けません。

## 移行時の照合

変換結果が異なるキーでは、自己所有・祖先を含む所有・逆引きの内容が変わります。大文字化で同じキーにまとまる場合は件数も変わり得ます。実データでは画像の件数が同じでも、この三つの内容に差が出ました。

検索結果のパスと要求した更新日時を先に比較します。次に、変換差がある実名から所有者と新旧キーを独立に求め、旧索引にその変更だけを適用した期待結果を作ります。全種別・全所有者の順引きと、実際に構築した逆引きを照合します。差が出た種別を丸ごと除外したり、件数の一致だけで合格にしたりしません。
