# LR2IR順位キャッシュの更新

## 目的と適用範囲

選択したLR2プレイヤーのローカル順位キャッシュを読み込み、本人の順位・参加人数・更新日時を一覧へ反映します。配布URLの検索とIRサイトへのリンクは、それぞれの操作で扱います。

## 用語

[共通用語集](../glossary.md)を参照します。順位キャッシュは、LR2の `Ir` ディレクトリにある譜面別のXMLと、それを集計して楽曲DBの `ir_data` に保存した行を指します。

## 仕様

### 順位キャッシュの利用

`UpdateLr2IrRankingCacheOnStartup` の既定値はOFFです。ONで `Ir` ディレクトリがある場合は、選択したスコアDBの `player.irid` と譜面のMD5に対応する保存済みの `rank`、`players_num`、`lastupdate` を読み込みます。スコアDBの読取りに成功すれば、`score` が0件でも読み取ったプレイヤーIDを使います。設定がOFF、`Ir` ディレクトリなし、IDが0・未設定、またはスコアDB読取り失敗の場合は順位を読み込みません。同じスコアDB・プレイヤーIDの成績を正常に読み直した場合は、表示中の順位を保持します。DBやIDを切り替えた場合、IDが0・未設定になった場合、成績の読取りに失敗した場合は、以前の順位を持ち越しません。

既存の `ir_data` はそのまま利用します。旧版が作った `ir_score` と `ir_score_refresh_metadata` は、通常の起動・再初期化で読み書きしません。新規DBには作成せず、既存DBではアンインストール時にほかのアプリ所有表と一緒に削除します。

### 予約と要求の鮮度

保存済みスコアを更新する要求で、取得元がLR2、スコアDBのパスが設定済み、かつ順位キャッシュの設定がONなら、順位キャッシュ更新を予約します。実行時にも最新の設定とスコアの取得結果を確認します。

必須UIの準備と操作解禁の後、スケジューラーの一つの仕事として保存済みの順位とローカルXMLを読み込みます。ライブラリ変更の受付（L）は、DBへの保存とモデルへの反映の前に取得します。現在の要求、モデルの停止状態と、準備時のスコアDB・プレイヤーID・取得世代の一致を確認してから確定します。表示への通知は受付とモデルロックの解放後に行います。

### 順位キャッシュの読取りと保存

新規のXMLと、`ir_data.lastcacheupdate` に保存したファイルの更新時刻とXML末尾の更新日時で変更を検出したXMLだけを集計します。個別のファイルがなくなった場合、再読込みの判定や解析に失敗した場合は、その譜面に保存済みの行があれば利用します。再読込みの判定や読取りで例外が発生した場合は、対象パス・処理段階・元例外を局所診断へ渡します。ほかのファイルの処理は続け、診断の失敗は操作結果へ加えません。

保存済み順位DBの読取りに失敗した場合は、その回を失敗として既存の背景仕事の報告へ渡し、保存とモデルへの反映を見送ります。正常に空を読めた場合はXMLから初回の順位を作れます。独立した仕事と次の通常要求は続けられます。

`id`、`clear`、`notes`、`combo`、`pg`、`gr`、`minbp` が0以上の整数である行を集計します。参加人数は有効行の総数です。本人の最高EXスコアを上回る有効行の数に1を加えた値を順位とし、本人がいなければ順位を-1とします。同点は同順位で、本人の0点も集計対象です。更新日時はXML末尾の時刻を使い、読み取れない場合はファイルの更新時刻を使います。

対象プレイヤーの `ir_data` が空の場合は、重複を除いた行を一つのトランザクションで一括追加します。既存行がある場合や一括追加の条件を満たさない場合は、対象プレイヤーの変更した譜面をMD5ごとに更新します。索引と保存形式は[データと索引の順位キャッシュ](../core/data-and-indexes.md#順位のキャッシュ)に従います。

解析の既定の並列数は `max(1, ProcessorCount - 1)` です。性能診断 `ranking_cache_refresh done` は、読取りと保存の時間、並列数、集計した行数、解析失敗の件数、一括追加の利用を記録します。

### 一覧への反映

通常一覧のBMSとプレイリスト詳細では、ローカル成績と順位を別々に照合します。本人順位があるときは `RANKING` に本人順位と参加人数を表示します。本人がいない場合の `RANKING` は空欄です。`RANK UPDATE` は、本人不在の場合も順位データの更新日を表示します。ローカル成績の値、成績検索、ランプ集計は選択したローカルスコアDBの結果を使います。[一覧表示](../ui/table-view.md#スコアの反映位置)

順位だけを更新する場合は、ローカル成績の照合表・取得状態・履歴参照・取得世代を共有します。表示に使う順位・人数・更新日時に差があるMD5だけを[通常のスコア変更キュー](../core/data-and-indexes.md#スコアの公開)へ渡します。差がない場合は表示用の版を進めません。通知先の通常の失敗は局所診断に留め、採用済みの順位や版を保ちます。スケジューラーはその要求の終端を記録し、次の要求を処理します。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 所持・保留・未所持のメニューと手動取得廃止 | [`MainWindow`](../../../BeMusicSeeker/Views/MainWindow/MainWindow.cs) と同XAML | [`MainWindowSelectedChartContextMenuWpfTests.CompiledChartContextMenus_HaveNoManualRankingAndRedundantVisibleSeparators`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowSelectedChartContextMenuWpfTests.cs) が実メニューのOpened後に手動項目なし、閲覧表示・非表示、表示直下の連続・末尾区切りなしを確認する。専用通信の退役は残参照・ビルド・資料の静的確認、設定・保存形式の維持は差分と既存DB回帰、表示資源は既存の言語辞書整合検査に分担する。 |
| 順位更新の予約と設定 | [起動時の予約条件](../../../BeMusicSeeker/Models/BmsLibraryInternal/Startup/StartupRankingRefreshPolicy.cs) | [予約条件のテスト](../../../tests/BeMusicSeeker.Core.Tests/Startup/StartupRankingRefreshPolicyTests.cs)でスコア更新の要求、取得元、パス、設定の組合せを確認する。 |
| 旧DBの保持とアンインストール | [DB準備](../../../BeMusicSeeker/Models/BmsLibraryInternal/BmsLibraryDbGateway.cs)、[撤去対象](../../../BeMusicSeeker/Models/LR2/LR2SongDBExtended.cs) | [スキーマ準備](../../../tests/BeMusicSeeker.Core.Tests/Startup/AppSchemaPreflightServiceTests.cs)で新規DBと旧表のあるDBを確認し、[アンインストール](../../../tests/BeMusicSeeker.Core.Tests/Lr2/LR2SongDBExtendedUninstallTests.cs)で旧表の削除と利用者データの保持を確認する。 |
| 対象IDの旧順位、XML失敗・消失・未更新、差分保存と新規DB | [順位の読取りと保存](../../../BeMusicSeeker/Models/BmsLibraryInternal/Ir/BmsLibraryIrService.cs) | [`BmsLibraryIrServiceTests`](../../../tests/BeMusicSeeker.Core.Tests/Ir/BmsLibraryIrServiceTests.cs) の `PreparedRankingRefresh_UsesAndUpdatesLegacyRowsForSelectedPlayer` が実旧DBとXMLでIDの分離、消失・解析失敗時の行の保持、未更新XMLの再解析なし、変更した行だけの保存を確認する。`PreparedRankingRefresh_BulkInsertsValidRowsForAnEmptyPlayer` は初回の一括保存、`PreparedRankingRefresh_SkipsSavedRowsWhenIrDirectoryIsMissing` はディレクトリがない場合を確認する。 |
| 有効行・順位・更新日時 | [順位キャッシュの解析](../../../BeMusicSeeker/Models/Ir/Lr2IrRankingCacheParser.cs) | `BmsLibraryIrServiceTests` の順位試験で旧行と同点・本人複数行・本人の0点・本人不在の集計、端末のカルチャから独立した日時、空・不正な末尾日時と属性付きXMLを確認する。 |
| 起動時のローカル成績・検索・ランプと順位、空の成績・ID変更 | [譜面の成績と順位の投影](../../../BeMusicSeeker/Models/Chart/ChartScoreSnapshot.cs)、[スコアの取得・順位の遅延更新](../../../BeMusicSeeker/Models/Library/BMSLibrary.cs) | [`BmsLibraryIrStartupTests`](../../../tests/BeMusicSeeker.Windows.Tests/Startup/BmsLibraryIrStartupTests.cs) が通常起動と再取得から、ローカル成績・検索・ランプと順位の独立、未記録と0点、本人不在の更新日、正常空の成績と有効なID、0・別人のID・成績DBの読取り失敗での旧順位の除去を確認する。詳細での表示・通知の反映は[一覧表示の試験](../ui/table-view.md#一覧の描画更新選択)へ分担する。 |
| 変更キーの確定、DB読取り失敗、古い要求と終了、通知の失敗 | [順位の遅延更新](../../../BeMusicSeeker/Models/Library/BMSLibrary.cs)、[スコアの公開](../../../BeMusicSeeker/Models/Library/BMSLibrary.ScoreOwnership.cs) | [`ScoreSnapshotPublicationTests`](../../../tests/BeMusicSeeker.Windows.Tests/Catalog/ScoreSnapshotPublicationTests.cs) は順位変更で公開するMD5とローカル成績の照合表の共有を確認する。`BmsLibraryIrStartupTests` は実際の順位DBの読取り失敗と次要求、受付の確定条件、終了時の非保存、受付解放後の通知と通知失敗時の採用済み順位を確認する。[`ShellShutdownUninstallTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownUninstallTests.cs) は順位更新と受付の終端後に実DBを撤去することを確認する。 |

## 関連資料

[データと索引](../core/data-and-indexes.md)、[起動](../runtime/startup.md)、[終了](../runtime/shutdown.md)、[LR2楽曲DB](lr2-song-db.md)を参照します。
