# Everythingの直接IPCとリソースキーの大文字変換

Everythingの検索結果をC#で直接受信し、リソースキーの大文字変換を索引構築と譜面参照の両方で `ToUpperInvariant()` に揃える判断です。現行の取得経路は[データと索引](../spec/core/data-and-indexes.md)、検索条件と索引範囲の判断は[Everythingの問い合わせと索引の範囲](everything-query-boundary.md)を参照してください。

## 検索結果を逐次処理する理由

公式SDKは検索結果を全件保持してから呼出し側へ渡します。SDKをC++で包んで集約する構成では、保持した結果の読み直し、索引の受渡し用の詰替え、管理側での復号が加わります。資源名を一度だけ処理する固定走査では、これらの中間表現は不要です。

名前付きパイプの応答を[C#で逐次読み](../../BeMusicSeeker/Models/Utils/Scanning/EverythingProtocol.cs)、譜面ディレクトリが確定するまで資源名をディレクトリ別に保持し、所有者ごとの順引きと逆引きを直接構築します。実データで検索開始から逆引き完成までの時間とピークメモリが減り、C++での集約を残す性能上の必要性は確認されませんでした。C++からの直接IPC案は受渡し用の形式とその保守が残り、公式SDKをブリッジに静的に組み込む案はSDKの全件保持が残ります。

直接IPCでは、対応するEverythingの版・接続先と応答形式の互換性をアプリ側で維持する必要があります。途中までの結果を削除差分に使うと登録済みの譜面を失い得るため、全問い合わせの正常な終端を確認してから結果を公開します。正常な0件と受信失敗は区別します。

通信は、公開されている形式に従う独自の実装です。第三者のソースを転載していないため、第三者の著作権・ライセンスの表示は設けません。今後ソースを転載する場合は、そのライセンスに応じた表示が必要です。

## リソースキーの一致を優先する理由

[管理側走査](../../BeMusicSeeker/Models/Utils/Scanning/ChartDirectoryScanBuilder.cs)、[譜面参照](../../BeMusicSeeker/Models/BmsLibraryInternal/Resources/ChartResourceSnapshot.cs)、[健康度](../../BeMusicSeeker/Models/BmsLibraryInternal/Maintenance/BmsLibraryMaintenanceService.cs)、[配置推定](../../BeMusicSeeker/Models/BmsLibraryInternal/Resources/ChartResourcePlacement.cs)は、正規化した譜面相対キーを [`ChartResourceKeyHash.GetLookupHash`](../../BeMusicSeeker/Models/Resources/ChartResourceKeyHash.cs) で大文字化してハッシュにします。索引の構築にWindowsの `LCMapStringEx`（`LCMAP_UPPERCASE`）を使う案は採用しません。[Windowsの既定の変換規則](https://learn.microsoft.com/en-us/windows/win32/api/winnls/nf-winnls-lcmapstringex)はファイルシステム向けで、同じ名前から作る索引と参照のキーが食い違うことがあります。

実際の画像名に含まれたタイトルケース文字 `ǋ`（U+01CB）は、検証環境のWindowsの変換ではそのまま残り、.NETの `ToUpperInvariant()` では `Ǌ`（U+01CA）になりました。[Unicode 17.0 の文字データ](https://www.unicode.org/Public/17.0.0/ucd/UnicodeData.txt)でもこの文字の大文字はU+01CAです。Windows側の変換に合わせると、譜面参照との不一致が残ります。実際にこの画像が欠落と誤判定されたかは確認できていません。

このため、相対ディレクトリとファイル名を含むリソースキー全体に、管理側と同じ変換を適用します。Windows上のファイルの同一性、実際のパス、譜面に記述された文字列、検索条件は変更しません。例示した一文字だけの特例や旧キーでの再検索は設けません。

名前の空白も、管理側の参照規則と同じく変えません。譜面の区切りは構文を読むときに消費し、確定した名前と実在の名前は空白を含めてそのままキーにします。空白の有無だけが違う名前は別の資源であり、照合時に空白を除くと、存在しない資源を別の名前のファイルで充足します。本体が空の名前だけを登録しません。

変換規則を揃える前に保存された健康度は、一括で無効化・再計算せず、通常の新規評価と再評価から新しい索引を使います。差が見つかった実名は、利用者の確認で文字化けによるものと分かり、保存済みの結果を直す必要がなかったためです。移行フラグ、DBの更新、評価バージョンの変更、文字化けの自動修正も加えません。保存済みの健康度と現在の索引による結果がこの変換差で異なることは、許容する差です。

## 変換規則を変えるときの照合

変換結果が異なるキーでは、自己所有・祖先を含む所有・逆引きの内容が変わります。大文字化で同じキーにまとまる場合は件数も変わり得ます。実データでは、画像の件数が同じでもこの三つの内容に差が出る例がありました。変換規則や索引の構築を変えるときは、件数の一致だけで合格とせず、変換差がある実名から求めた新旧のキーを使い、全種別・全所有者の順引きと逆引きを照合します。
