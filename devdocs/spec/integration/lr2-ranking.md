# LR2IR順位キャッシュの更新

## 目的と適用範囲

LR2のローカル順位キャッシュから起動時に読み込む順位とスコア、表示への反映を定めます。

## 用語

[共通用語集](../glossary.md)を参照します。コードの識別子は原表記を使います。

## 仕様

### 順位キャッシュの利用

順位キャッシュは既存のローカルXMLと保存済みの `ir_data` を利用します。所持・保留・未所持譜面の右クリックメニューから手動で取得する操作と、その専用通信は設けません。`UpdateLr2IrRankingCacheOnStartup` に従う起動時の走査・再集計、通常スナップショットへの反映、順位表示、オフライン順位推定は維持します。設定と、既存XML・DB行は削除も変換もしません。

旧版が作った `ir_score` と `ir_score_refresh_metadata` は、通常の起動・再初期化で読み書きしません。新規DBには作成せず、既存DBではアンインストール時にほかのアプリ所有表と一緒に削除します。旧設定ファイルに未送信検出が有効と記録されていても、起動処理はローカルの順位設定に従います。

### 予約と要求の鮮度

保存済みスコアを更新する要求で、取得元がLR2、スコアDBのパスが設定済み、かつ `UpdateLr2IrRankingCacheOnStartup` が有効なら、順位キャッシュ更新を予約します。実行時にも最新の設定を確認し、プレイヤーIDが0なら処理を見送ります。

必須UIの準備と操作解禁の後、スケジューラーの一つの仕事として保存済みの順位とローカルXMLを読み込みます。ライブラリ変更の受付（L）は、DBへの保存とモデルへの反映の前に取得します。現在の要求、モデルの停止状態と、準備時のスコアDB・プレイヤーID・世代の一致を確認してから確定します。表示への通知は受付を解放した後に行います。

### 順位キャッシュの解析

`ir_data.lastcacheupdate` とXML末尾の更新時刻で、再読込みの対象を判断します。既定の並列数は `max(1, ProcessorCount - 1)` です。起動時と `LR2IRCache` は共通の解析を使います。

順位キャッシュ更新のための保存済み順位DBの読取りに失敗した場合は、その更新を失敗として既存の背景仕事の報告へ渡します。正常な空、更新不要、正常完了に置き換えず、失敗した順位キャッシュの保存と共有スコアへの採用を進めません。正常に空を読めた場合の通常処理は維持し、その場の再試行や恒久的な無効化は行いません。独立した仕事と次の通常要求は続けられます。

キャッシュファイルの再読込み判定やXML読取りに失敗した場合は、対象パス・処理段階・元例外を既存の局所診断へ渡します。失敗した対象だけを非採用とし、健全な対象は処理します。診断だけの失敗は操作結果へ加えません。

更新用の解析は、全順位の行集合を作らず、スコア要素を一回読んで、人数、平均、標本標準偏差、本人のスコア、順位を集計します。ID、クリア、ノート数、コンボ、PG、GR、最小BPが0以上の整数である行だけを使い、不正・負数を含む行は除きます。

順位は、本人より高いスコアの件数に1を加えた値です。本人がいなければ、未プレイかつ順位-1の行を作ります。XMLの更新時刻が空・不正・NUL終端ならファイルの更新時刻を使います。解析自体の失敗はスキップし、旧式の全件解析へ切り替えません。`xmlFallbackLoads` は診断との互換のための項目であり、切替経路の存在を意味しません。

### 成績の採用と派生値

順位キャッシュから成績を採用するときは、採用後の得点・ノート数から共通の `ScoreValueCalculator` でDJレベルと整数のスコア率を揃えます。新規行と既存行で同じ計算を使い、既存行の高得点採用ではIRのノート数も採用します。1000ノート・1800点はAAA・90%です。ノート数が0以下なら別の値で補完せず、DJレベルはINVALID、既存の非nullable整数率は0で表します。

低得点・同点では旧得点・ノート数・DJレベル・整数率を保ちます。clear・option履歴・BP・comboの既存採用条件、同点での順位採用、低得点時の順位推定、人数・更新日時は、それぞれ既存の判断を続けます。採用元の成績値を通常スナップショットへ公開し、通常一覧のDJレベル検索とランプ内訳集計も同じ採用値を使います。全スコアの再走査や追加通信は行いません。

### オフライン順位推定と保存

推定が有効でローカルスコアがIRの値より高い場合だけ、順位計算用の小さな情報を要求時に読みます。同じ更新中に読み込んだハッシュは再利用します。起動時の順位キャッシュ更新が無効なら、その経路から推定結果を自動更新しません。

対象IDの `ir_data` が空の場合は、重複を除いた行を一つのトランザクションで一括追加します。既存行がある場合や一括追加の条件を満たさない場合は、ハッシュごとに更新します。互換性のため一意制約は追加せず、非一意索引 `ir_data_idx_lr2id_hash(lr2id, hash)` を使います。

性能診断 `ranking_cache_refresh done` には、読込みと保存の時間、並列数、解析行数、解析失敗、互換項目、一括追加の利用、追加の推定読込みを記録します。過去の測定値を現行の時間上限にはしません。

スコアの購読は、ライブラリがスコア実体ごとに一つ保持し、差替え・再読込み・終了で解除します。譜面ごとのスコア購読は持ちません。順位キャッシュの一括反映は、現在の参照表のスナップショットと、購読・版・取得状態を採用してから、既存スナップショットの変更キーを通知します。個別スコアへの重複する一括通知は行わず、通常のsetterによる通知は維持します。通常一覧は、通知されたキーの行を現在の参照表から投影します。

順位キャッシュの公開用コールバックは、既存の操作受付とモデルロックの解放後に実行します。`PropertyChanged`、スナップショット変更、性能診断の通常の失敗は、それぞれの通知だけの境界で閉じ、必要なスナップショット・購読の反映をその捕捉範囲へ含めません。通知の故障で、保存・現在の参照表・版を戻したり、取得や保存を再実行したりせず、スケジューラーはその要求の完了を記録して次の要求を処理します。取得状態と版の読取りは、採用済みのスナップショットから行い、通知用の別状態を持ちません。保存済みスコアの初期化も、必要な採用と通知を分け、借用した実親の解放後に通知します。成功・後段の失敗と表示への接続は、[起動の完了境界](../runtime/startup.md#起動の流れと完了境界)に従います。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 所持・保留・未所持のメニューと手動取得廃止 | [`MainWindow`](../../../BeMusicSeeker/Views/MainWindow/MainWindow.cs) と同XAML | [`MainWindowSelectedChartContextMenuWpfTests.CompiledChartContextMenus_HaveNoManualRankingAndRedundantVisibleSeparators`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowSelectedChartContextMenuWpfTests.cs) が実メニューのOpened後に手動項目なし、閲覧表示・非表示、表示直下の連続・末尾区切りなしを確認する。専用通信の退役は残参照・ビルド・資料の静的確認、設定・保存形式の維持は差分と既存DB回帰、表示資源は既存の言語辞書整合検査に分担する。 |
| 順位更新の予約と設定 | [起動時の予約条件](../../../BeMusicSeeker/Models/BmsLibraryInternal/Startup/StartupRankingRefreshPolicy.cs) | [予約条件のテスト](../../../tests/BeMusicSeeker.Core.Tests/Startup/StartupRankingRefreshPolicyTests.cs)でスコア更新の要求、取得元、パス、設定の組合せを確認する。 |
| 旧DBの保持とアンインストール | [DB準備](../../../BeMusicSeeker/Models/BmsLibraryInternal/BmsLibraryDbGateway.cs)、[撤去対象](../../../BeMusicSeeker/Models/LR2/LR2SongDBExtended.cs) | [スキーマ準備](../../../tests/BeMusicSeeker.Core.Tests/Startup/AppSchemaPreflightServiceTests.cs)で新規DBと旧表のあるDBを確認し、[アンインストール](../../../tests/BeMusicSeeker.Core.Tests/Lr2/LR2SongDBExtendedUninstallTests.cs)で旧表の削除と利用者データの保持を確認する。 |
| 順位XMLの解析、保存済み行、高得点の採用と派生値 | [順位キャッシュの解析](../../../BeMusicSeeker/Models/Ir/Lr2IrRankingCacheParser.cs)、[順位の読込み・適用](../../../BeMusicSeeker/Models/BmsLibraryInternal/Ir/BmsLibraryIrService.cs) | [サービス試験](../../../tests/BeMusicSeeker.Core.Tests/Ir/BmsLibraryIrServiceTests.cs)でXMLの有効行・順位・更新日時、DBの差分保存、得点・ノーツ数・DJレベル・整数率と順位推定を確認する。 |
| 通常起動から表示までの反映、終了と次の要求 | [順位の遅延更新](../../../BeMusicSeeker/Models/Library/BMSLibrary.cs)、[スコアの公開](../../../BeMusicSeeker/Models/Library/BMSLibrary.ScoreOwnership.cs) | [起動試験](../../../tests/BeMusicSeeker.Windows.Tests/Startup/BmsLibraryIrStartupTests.cs)で実際の順位DBの読取り失敗、次要求の受付、終了時の非保存、受付解放後の通知、通常一覧とランプ集計への反映を確認する。[終了試験](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownUninstallTests.cs)は順位更新と受付の終端後に実DBを撤去することを確認する。 |

## 関連資料

[データと索引](../core/data-and-indexes.md)、[起動](../runtime/startup.md)、[終了](../runtime/shutdown.md)、[LR2楽曲DB](lr2-song-db.md)を参照します。
