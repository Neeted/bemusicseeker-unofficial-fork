# 未所持行の本体候補

## 目的と適用範囲

プレイリスト詳細の未所持行について、その曲の本体フォルダを所持していると推定できるとき、`BASE` 列のアイコンと右クリックメニューで示します。差分だけを入手すればよいと分かるようにする、読取り専用の目印です。`BASE` 列での並べ替えと、検索欄の `base:` での絞込みにも使います。

題名の類似、`org_md5`、URLの一致では推定しません。件数集計・一括取込み・DB保存・設定項目は対象外です。同じ物理フォルダでも大小文字の表記が違えば区別します。外部で消えた候補を開く場合も[エクスプローラーの起動規則](../core/path-length-and-io.md)に従います。

## 用語

[共通用語集](../glossary.md)に従います。

- **本体候補**: 項目の題名・作者に合う所持譜面の、直接の親フォルダです。
- **比較キー**: 導入先の推定と同じ正規化で作る、題名・作者の小文字の比較用の値です（[導入先の推定](../library/install-estimation.md)）。

## 仕様

### 照合

未所持行だけを対象に、次の入力から同じ規則で比較キーを作ります。

| 入力元 | 題名 | 作者 |
| --- | --- | --- |
| プレイリスト項目 | 項目の題名 | 項目の作者 |
| 所持BMS | 原題 | 元の作者 |
| 所持bmson | 原題 | 現在の作者 |

表示用に補った値は使いません。題名のキーが双方とも空でなく完全一致し、作者のキーが次のいずれかなら候補です。

- 完全一致する。
- 項目側が空。
- 文字2-gramのDice係数が0.50以上。

譜面側だけが空なら一致しません。同じ親フォルダの一致譜面を一件にまとめ、一致譜面数の降順、同数ならフォルダパスの大小文字を区別しない昇順で最大5件返します。

### 索引

`CatalogOwnedCollectionOwner` が、所持譜面の現在値から作る派生索引を所有します。形は「題名の比較キー →（作者の比較キー →（親フォルダ → 所属数））」の不変の構造です。DBへ保存せず、`CaptureSnapshot` の結果と確定結果へ含めません。

- 読取りは排他を取りません。不変の索引への参照を一度読むだけです。未構築の間は候補なしで、例外・警告にしません。
- 書込みは、既存の集合排他の下で直列に行います。新しいロックとロック順を増やしません。
- 親フォルダのキーは、保存パスを物理パスへ正規化した直接の親ディレクトリから、末尾の区切りを除いたものです。作り方は、導入先の推定が使うディレクトリ別のプロフィールの失効と共通の補助にまとめます。
- 差分を反映する条件は、そのプロフィールの失効条件と同じ一つの述語です。追加・削除と、パス・原題・作者（BMSは元の作者、bmsonは現在の作者）の変更が該当します。スコア・健康度・文字コード・ハッシュだけの変更、BMSの表示用の作者だけの変更、bmsonの元の作者だけの変更では内容が変わりません。
- 差分は、確定区間の中で、確定結果を登録する前に反映します。途中で例外になったときは、索引を破棄して未構築へ戻してから、既存の流れで再送出します。確定結果の登録後に索引を触りません。変更なしの早期終了では更新しません。
- 差分の作成では、題名・作者の正規化の結果を、その確定の中だけの対応表（生文字列から比較キー）で共有します。変更前後で題名・作者の入力が同じ譜面（パスだけの変更）は、前後で同じキーを使い、同じ生文字列を繰り返し正規化しません。対応表は確定をまたいで保持せず、索引にも持たせません。
- 差分を反映した内容は、変更後の所持譜面から全構築した内容と一致します。最後の一致譜面が消えたら、フォルダ・作者・題名の空の入れ物を残しません。
- 全置換では、索引を破棄し、無効化の版を進めます。未構築の索引は、変更のためだけには構築しません。

### 全構築

[起動後](../runtime/startup.md)の `playlist_library_index_prewarm` で参照解決索引の準備に続けて構築します。別の予約や表示は設けません。

1. 集合排他の中で所持譜面のビューと無効化の版を一緒に捕捉し、構築中の確定を受け付けます。
2. 排他外で生の題名と作者を別々に重複除去し、取消可能な並列処理（CPU数−1、最小1）で正規化します。譜面ごとに集計し、同じ親フォルダの文字列は構築内で共有します。結果は並列度に依存しません。
3. 設置時に版が違えば破棄し、同じなら構築中の局所差分も反映して、その時点の全構築と一致させます。設置・排他解放後に画面へ再評価を依頼します。

起動・全再初期化・差分再読込みで目録読込みや走査結果の全置換があると、次の設置まで候補はありません。

| 条件 | 準備の扱い |
| --- | --- |
| 操作の成功を公開（スコアだけの再読込みを除く） | 差分0件・表の再読込みでも予約する。構築済みなら再構築せず、データ元交換時は新しいデータ元で予約する。 |
| 失敗・終了要求 | 予約しない。全置換済みなら次の成功後の準備まで候補なし。 |
| 同じデータ元の準備中に全置換と完了が重なる | 実行中の準備へ合流し、結果は版違いで破棄。次の操作完了まで候補なし。 |
| 構築の取消 | 再試行せず未構築で終わる。 |

### 行の判定

元行 `PlaylistDetailSourceRow` が項目の比較キーと判定 `BaseCandidateState` を持ちます。判定はURL1・URL2の有無によらず、数値が並べ替え順です。

| 値 | 条件 |
| --- | --- |
| `Available`（0） | 未所持で候補あり。右クリックメニューで候補を表示する条件と同じ。 |
| `None`（1） | 未所持で候補なし（空の題名キー・未構築の索引を含む）。 |
| `Owned`（2） | 所持している。 |

- 比較キーは、未所持行でだけ、元行を作るときに一度作ります。同じ元行から作る複製（編集値・スコア・参照表示の差替え）は、比較キーと判定を引き継ぎ、正規化を繰り返しません。所持と未所持が入れ替わる差替えでは、`Owned` との間だけを切り替えます。
- 候補の有無は、`CatalogBaseCandidateIndex.HasAny` で判定します。照合の規則は `Find` と共有し、一件見つかった時点で打ち切ります。
- 表示・並べ替え・絞込みは、どれも元行の判定だけを読みます。表示行 `PlaylistDetailRow` は、索引へ問い合わせて判定を作りません。

### 列

- 列の識別子は `BaseCandidate`、見出しは `BASE` で、プレイリスト詳細にだけ置きます（[一覧の列](../ui/table-columns.md#プレイリスト詳細)）。
- `Available` の行に、フォルダのアイコンを一つ、中央に描きます。アイコンは取得アイコンと同じ線の太さ・端の形の線描画で、タブのあるフォルダの輪郭です（セルの種類 `FolderIcon`）。`None` と `Owned` の行は空欄です。文字色は他の列と同じ規則で、専用の色は使いません。
- セルをクリックしても操作を起こさず、編集もできません。
- ツールチップは、`Available` の行でだけ、表示する時点の索引から引いた候補（最大5件）のフォルダのフルパスを、一行に一件ずつ並べます。候補が0件なら表示しません。
- 昇順は[判定の値](#行の判定)の順です。同じ値では他の列と同様に題名、表の基準順で並べます。
- URL1列は、本体候補によって色を変えません。

### 検索

- プレイリスト詳細の検索項目 `base` は、未所持行の判定を真偽値として扱います。`base:true` は `Available`、`base:false` は `None` の行に一致します。真の語は `1` / `true` / `yes` / `y`、偽の語は `0` / `false` / `no` / `n` で、大文字小文字を区別しません。これ以外の語はどの行にも一致しません。
- `Owned` の行は値を持たず、`base:true` にも `base:false` にも一致しません。否定（`-base:true`）は、他の項目と同じく一致を反転するため、`None` と `Owned` の行に一致します。
- 正規表現は、検索候補値（未所持行は `true` または `false`、所持行は空欄）へ適用します（[正規表現の表示候補](../ui/keyword-search.md#正規表現の表示候補)）。
- 項目指定のない検索語は、この値を対象にしません。
- 値の候補は `true`、`false` です。検索項目の候補と検索ヘルプの項目一覧には、プレイリスト詳細でだけ `base` を載せます。通常の譜面一覧、プレイ履歴、プレイリスト一覧、統合候補一覧では未対応項目です（[キーワード検索](../ui/keyword-search.md)）。

### 索引の変化への追従

表示・並べ替え・絞込みは配送済みの索引に収束させます。行ごとの時機やカタログ版との一致は保証しません。順序に影響する判定は通知なしに変えず、元行の差替えとして届けます。

| 参照 | 保持・更新の条件 |
| --- | --- |
| 配送済み（`PlaylistWorkspaceViewModel`） | ライブラリ変更の適用（`ApplyLibraryChanges`）で全差分の反映後、同じ排他内で更新。索引設置の完了時にもUIスレッドで更新する。 |
| 反映済み（`PlaylistDetailDependencies`） | 元集合の構築開始時に一度読んで全行に使った配送済み索引。元集合の複写では行と同じ排他内で写す。 |

版番号・履歴は持ちません。配送時には表示中の元集合を照合して公開し、ライブラリ変更では適用と同時に公開します。索引設置時は構築中・採用待ちの要求にも変化を知らせ、`TryPrepareDetailCandidate` の最後に要求の元集合と一覧を同様に照合します。

- 両参照が同じなら照合しません。異なれば反映済みを更新し、キーのある未所持行だけを再正規化せずに再判定します。処理量は開いている元集合の未所持行数に依存し、ライブラリ全体の譜面数には依存しません。
- 判定が変わった行だけを `ReplaceDetailProjection` から `PlaylistDetailVirtualView.ApplyChange` へ渡し、移動・出入り・セル編集中の位置保留・通知は通常の局所更新に従います。`BASE` で並べ替えず `base` で絞らない場合は表示だけを変えます。
- 局所差替えでは保留済みの古い判定を戻さないよう、差替え後の行を元集合の反映済み索引で再判定します。全置換では索引を破棄して詳細を作り直し、次の設置まで未所持行を `None` とします。

### 右クリックメニュー

- 未所持行の右クリックメニューに「本体候補」のサブメニューを置きます。メニューを開いた行の候補（最大5件）を、開いた時点の索引から引いて並べます。見出しはフォルダのフルパスです。`_` をアクセスキーにせずそのまま表示します（[メニューの見出し](../ui/table-view.md#見出しとメニュー)）。候補が0件（未構築を含む）なら表示しません。
- 項目を選ぶと、そのフォルダをエクスプローラーで開きます。ライブラリのフォルダツリーの「エクスプローラーで開く」と同じく、構成が注入するフォルダの存在確認と起動の関数を使います。呼出し前に存在を確認し、なければ何もせず、起動結果は破棄します。
- 候補の算出は `PlaylistWorkspaceViewModel` が持ち、`MainWindow` には置きません。行が持つ比較キーで問い合わせ、正規化は行いません。
- メニューとツールチップは開いた時点の索引を読むため、配送の前後では、アイコンの有無と一時的に食い違うことがあります。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 照合の規則、並び、上限、正規化の適用 | [`CatalogBaseCandidateIndex`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogBaseCandidateIndex.cs)、[`InstallEstimationMetadataNormalizer.BuildPairKey`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Install/InstallEstimationMetadataProfile.cs) | [`CatalogBaseCandidateIndexTests`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/CatalogBaseCandidateIndexTests.cs) の `FullBuild_AppliesTitleAndArtistMatchingRules` は、題名・作者の各条件、Dice係数の境界、BMS・bmsonの射影、親フォルダの集約と並びをリテラルの期待値で確認する。 |
| 差分の反映と全構築との一致、無関係な変更 | [`CatalogOwnedCollectionOwner.BaseCandidates`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.BaseCandidates.cs)、[`CatalogMetadataDependency`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogMetadataDependency.cs) | `LocalCommits_MatchFullBuildAfterEachDependentChange`（変更の種類ごと）は、各確定の後に全構築と内容・入れ物の数が一致し、期待する候補とも一致することを確認する。`UnrelatedChanges_KeepContents` は索引の参照が変わらないことを確認する。 |
| 全置換と未構築、構築中の確定・全置換・取消 | 同上 | `FullReplacement_DiscardsAndNextPrepareRebuilds`、`ColdIndex_LocalCommitDoesNotBuild`、`CommitDuringBuild_InstalledContentMatchesCurrentFullBuild`、`FullReplacementDuringBuild_DiscardsResult`、`CancelledBuild_RemainsCold`、`ParallelAndSequentialBuilds_AreEqual`、`SingleChange_WorkDoesNotScaleWithBackground`（背景16件・128件）。 |
| 索引準備の仕事の中での構築と取消 | [`PlaylistWorkspaceViewModel.LibraryIndexPrewarm`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.LibraryIndexPrewarm.cs) | [`PlaylistWorkspaceDetailRefreshTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceDetailRefreshTests.cs) の `PlaylistLibraryIndexPrewarm_BuildsBaseCandidatesAfterResolveIndexInSameWork` と `PlaylistLibraryIndexPrewarm_CancelledWorkDoesNotBuildBaseCandidates`。 |
| 行の判定（3値）、`HasAny` と `Find` の規則の共有、メニューの候補 | [`PlaylistDetailSourceRow`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistDetailSourceRow.cs)（`BaseCandidateState`・`BaseCandidateKey`）、[`PlaylistWorkspaceViewModel.DetailSource`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.DetailSource.cs)、[`CatalogBaseCandidateIndex.HasAny`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogBaseCandidateIndex.cs) | [`PlaylistDetailBaseCandidateTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistDetailBaseCandidateTests.cs) の `BaseCandidateState_ClassifiesRowsIndependentOfUrlsAndAgreesWithMenu`（URLの組み合わせ・未構築・メニューとの一致・状態が変わらない行への通知なし）、`MenuCandidates_UseContextRowIndependentOfUrl2`（正規化なし）、`CopiedAndSwitchedRows_KeepKeyAndResolveStateWithoutNormalizing`（複製の引継ぎ・所持と未所持の入替え）。`CatalogBaseCandidateIndexTests` が、全ての照合の条件で `HasAny` と `Find` の件数が一致することを確認する。 |
| 列の表示・ツールチップ・並べ替え・検索 | [`PlaylistDetailRow`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistDetailRow.cs)、[`CustomTableColumnFactory`](../../../BeMusicSeeker/Views/CustomTable/CustomTableColumn.cs)、[`GridKeywordSearchQuery`](../../../BeMusicSeeker/ViewModels/Search/GridKeywordSearchQuery.cs) | `PlaylistDetailBaseCandidateTests` の `BaseColumnTooltip_ListsCurrentIndexCandidatesOnlyForAvailableRows`、`SortByBaseColumn_OrdersAvailableNoneOwnedWithTitleAndEntryOrderTies`。列の描画と文字色は [`CustomTableColumnFactoryTests`](../../../tests/BeMusicSeeker.Core.Tests/CustomTable/CustomTableColumnFactoryTests.cs) の `BaseCandidateColumn_IconOnlyForAvailableWithDefaultColorAndNoEdit` と [`CustomTableRenderingTests`](../../../tests/BeMusicSeeker.Windows.Tests/CustomTable/CustomTableRenderingTests.cs) の `BaseCandidateColumn_DrawsCenteredIconOnlyForAvailableAndKeepsSelectionForegroundRules`、検索は [`GridKeywordSearchQueryTests`](../../../tests/BeMusicSeeker.Core.Tests/Search/GridKeywordSearchQueryTests.cs) の `BaseSearch_TrueFalseNegationRegexAndUnqualifiedTerms` が確認する。 |
| 索引の変化への追従（設置・確定・構築中と採用待ちの要求・保留中の投影・セル編集中・全置換・データ元の交換） | [`PlaylistWorkspaceViewModel.DetailChanges`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.DetailChanges.cs)（`ReconcileBaseCandidates`・`ReplaceDetailProjection`）、[`PlaylistWorkspaceViewModel`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.cs)（`SetDetailDataSource` が配送済みの索引を破棄する）、[`PlaylistWorkspaceViewModel.LibraryIndexPrewarm`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.LibraryIndexPrewarm.cs)（`DeliverInstalledBaseCandidateIndex`）、[`PlaylistDetailDependencies`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistDetailDependencies.cs) | `PlaylistDetailBaseCandidateTests` の `IndexInstall_ConvergesRowsWithoutMovingUnlessSortedOrFilteredByBase`、`CatalogCommits_ConvergeStateOrderAndFilterOnlyWhenIndexChanges`（背景16件・128件）、`PendingRequests_AdoptCandidatesReconciledToDeliveredIndex`、`HeldProjection_DoesNotRestoreStaleStateAfterReconcile`、`CellEditPositionHold_DefersBaseOrderUntilEditEnds`、`FullReplacement_RowsStayNoneUntilNextInstall`、`DataSourceReplacement_RowsStayNoneUntilReplacementIndexInstalled`（データ元の交換の後は旧データ元の索引で判定せず、新しいデータ元の設置まで `None`、設置後に `Available` へ収束し、メニューの候補とも一致する） |
| サブメニューの表示と、候補のフォルダを開く操作 | [`MainWindow`](../../../BeMusicSeeker/Views/MainWindow/MainWindow.cs)、[`MainWindowPlaylistBaseCandidateTerminal`](../../../BeMusicSeeker/Views/MainWindow/MainWindowPlaylistWorkspaceTerminals.cs) | [`MainWindowSelectedChartContextMenuWpfTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowSelectedChartContextMenuWpfTests.cs) の `MissingPlaylistBaseCandidateSubmenu_ListsCandidatesAndOpensClickedFolder`（`_` を含むパス）と `MissingPlaylistBaseCandidateSubmenu_HiddenWithoutCandidates`。 |
| 表示文言の6言語の整合 | `Playlist_base_candidates`（[`Resources.resx`](../../../BeMusicSeeker/Properties/Resources.resx)と `lang/`） | 既存の `LocalizationResourceParityTests`。 |

## 関連資料

[データと索引](../core/data-and-indexes.md)、[導入先の推定](../library/install-estimation.md)、[操作の競合ポリシー](../core/operation-concurrency-policy.md)、[起動](../runtime/startup.md)、[一覧の表示](../ui/table-view.md)、[一覧の列](../ui/table-columns.md)、[URL・外部APIからの取得と導入引渡し](downloads.md)を参照します。
