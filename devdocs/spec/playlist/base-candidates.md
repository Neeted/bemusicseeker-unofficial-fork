# 未所持行の本体候補

## 目的と適用範囲

プレイリスト詳細の未所持行について、その曲の本体フォルダを所持していると推定できるとき、`BASE` 列のアイコンと右クリックメニューで示します。差分だけを入手すればよいと分かるようにする、読取り専用の目印です。`BASE` 列での並べ替えと、検索欄の `base:` での絞込みにも使います。

次は対象外です。

- 題名の類似照合、`org_md5`、URLの一致による推定。
- 件数の集計、一括取込みへの利用。
- DBへの保存と設定項目。
- 候補フォルダが外部で消えていた場合の新しい扱い。開く操作は既存のエクスプローラー起動の契約に従います（[パス長とI/O](../core/path-length-and-io.md)）。
- 同じ物理フォルダが大文字小文字の違う表記で混在する場合の統合。表記ごとに別のフォルダとして扱います。

## 用語

[共通用語集](../glossary.md)に従います。

- **本体候補**: 項目の題名・作者に合う所持譜面の、直接の親フォルダです。
- **比較キー**: 導入先の推定と同じ正規化で作る、題名・作者の小文字の比較用の値です（[導入先の推定](../library/install-estimation.md)）。

## 仕様

### 照合

- 項目側の入力は、プレイリスト項目が持つ題名と作者です。表示のために譜面情報で補った値は使いません。
- 所持譜面側の入力は、導入先の推定と同じ射影です。BMSは原題と元の作者、bmsonは原題と現在の作者を使います。BMSの表示用の題名・作者や、bmsonの元の作者だけが一致しても使いません。
- 両側とも、題名・作者の比較キーを使います。題名の比較キーが空の譜面・項目は、照合の対象外です。項目側と索引側の比較キーの定義は、題名と作者それぞれの正規化の合成として一か所にまとめ、ずらしません。
- 候補の条件は、題名の比較キーが完全一致し、かつ作者の比較キーが次のいずれかを満たすことです。
  - 完全一致する。
  - 項目側の作者の比較キーが空である（譜面側の作者によらない）。
  - 作者の比較キー同士の文字2-gramのDice係数が0.50以上である（ちょうど0.50を含む）。

  項目側が空でなく、譜面側の作者の比較キーが空なら成立しません。
- 候補は、一致した所持譜面の直接の親フォルダです。同じフォルダの一致譜面は一件にまとめ、一致した譜面数を合算します。
- 並びは、一致した譜面数の降順で、同数ならフォルダパスの大文字小文字を区別しない昇順です。最大5件を返します。
- 所持行には候補を出しません。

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

全構築は、起動後の索引準備の仕事 `playlist_library_index_prewarm` の中で、参照解決索引の準備に続けて実行します。新しいレーン・予約・表示名は作りません（[起動](../runtime/startup.md)）。

1. 集合排他の一回の保持で、所持譜面のビューと無効化の版を同時に捕捉し、構築中の確定の受取りを始めます。
2. 排他の外で、生の題名と生の作者を別々に重複除去し、並列に正規化します。出力は添字付きの配列へ書き、辞書は並列の処理の後に単一のスレッドで作ります。並列度は CPU数−1（最小1）で、取消を接続します。
3. 排他の外で、譜面ごとに集計します。同じ親フォルダを表す文字列は、この構築の中で一つのインスタンスへ集約し、譜面ごと・（題名, 作者, フォルダ）の組ごとに別の文字列を残しません。
4. 設置時に無効化の版を照合し、違えば結果を破棄します。構築中に局所の確定があれば、受け取った差分を設置前に反映し、設置される内容を設置時点の所持譜面からの全構築と一致させます。
5. 設置して排他を解放した後に、画面へ再評価を依頼します。

再試行は行わず、取消されたら未構築のまま終わります。結果は並列度によりません。本番で全置換が起きる入口は、保存済みの目録の読込みと、ファイル走査の結果の置換です。どちらも、起動・全再初期化・差分再読込の操作の中で行います。これらの操作が成功して完了を公開すると、共通の完了処理が、スコアのみの再読込を除く操作の完了ごとに、この仕事を予約します（差分が0件の再読込と表の再読込でも予約し、構築済みなら何も構築しません）。ライブラリを作り直してデータ元が交換された場合は、新しいデータ元で予約します。したがって、全置換の後は、その操作の完了までの間だけ候補がなく、完了後の準備で再構築します。

予約されないのは、操作が失敗・終了要求で終わった場合です。全置換の後に操作が失敗すると、次に成功した操作の完了まで候補がありません。また、同じデータ元の準備が実行中の間に全置換と完了が重なると、予約は実行中の準備へ合流し、その準備は構築結果を破棄します。この場合も、次の操作の完了まで候補がありません。

### 行の判定

- 元行 `PlaylistDetailSourceRow` が、判定 `BaseCandidateState` と、項目側の比較キーを持ちます。判定は次の3値で、値の順が並べ替えの順です。

  | 値 | 条件 |
  | --- | --- |
  | `Available`（0） | 未所持で、候補が1件以上ある。 |
  | `None`（1） | 未所持で、候補がない（題名の比較キーが空の項目、未構築の索引を含む）。 |
  | `Owned`（2） | 所持している。 |

- 判定は、URL1・URL2の有無に依存しません。右クリックメニューに候補が出る行と、`Available` の行は同じ条件です。
- 比較キーは、未所持行でだけ、元行を作るときに一度作ります。同じ元行から作る複製（編集値・スコア・参照表示の差替え）は、比較キーと判定を引き継ぎ、正規化を繰り返しません。所持と未所持が入れ替わる差替えでは、`Owned` との間だけを切り替えます。
- 候補の有無は、`CatalogBaseCandidateIndex.HasAny` で判定します。照合の規則は `Find` と共有し、一件見つかった時点で打ち切ります。
- 表示・並べ替え・絞込みは、どれも元行の判定だけを読みます。表示行 `PlaylistDetailRow` は、索引へ問い合わせて判定を作りません。

### 列

- 列の識別子は `BaseCandidate`、見出しは `BASE` で、プレイリスト詳細にだけ置きます（[一覧の列](../ui/table-columns.md#プレイリスト詳細)）。
- `Available` の行に、フォルダのアイコンを一つ、中央に描きます。アイコンは取得アイコンと同じ線の太さ・端の形の線描画で、タブのあるフォルダの輪郭です（セルの種類 `FolderIcon`）。`None` と `Owned` の行は空欄です。文字色は他の列と同じ規則で、専用の色は使いません。
- セルをクリックしても操作を起こさず、編集もできません。
- ツールチップは、`Available` の行でだけ、表示する時点の索引から引いた候補（最大5件）のフォルダのフルパスを、一行に一件ずつ並べます。候補が0件なら表示しません。
- 並べ替えは判定の値の順です。昇順は `Available`、`None`、`Owned` の順になります。同じ判定の行の並びは、他の列と同じ規則（題名、表の基準順）です。
- URL1列は、本体候補によって色を変えません。

### 検索

- プレイリスト詳細の検索項目 `base` は、未所持行の判定を真偽値として扱います。`base:true` は `Available`、`base:false` は `None` の行に一致します。真の語は `1` / `true` / `yes` / `y`、偽の語は `0` / `false` / `no` / `n` で、大文字小文字を区別しません。これ以外の語はどの行にも一致しません。
- `Owned` の行は値を持たず、`base:true` にも `base:false` にも一致しません。否定（`-base:true`）は、他の項目と同じく一致を反転するため、`None` と `Owned` の行に一致します。
- 正規表現は、検索候補値（未所持行は `true` または `false`、所持行は空欄）へ適用します（[正規表現の表示候補](../ui/keyword-search.md#正規表現の表示候補)）。
- 項目指定のない検索語は、この値を対象にしません。
- 値の候補は `true`、`false` です。検索項目の候補と検索ヘルプの項目一覧には、プレイリスト詳細でだけ `base` を載せます。通常の譜面一覧、プレイ履歴、プレイリスト一覧、統合候補一覧では未対応項目です（[キーワード検索](../ui/keyword-search.md)）。

### 索引の変化への追従

索引の設置と、所持譜面の確定による索引の差分は、元行の判定の差替えとして一覧へ届けます。一覧の順序は元行の比較値に依存するため、判定を通知なしに変えません。

- `PlaylistWorkspaceViewModel` が、画面へ配送した索引への参照（配送済みの索引）を一つ持ちます。`PlaylistDetailDependencies` は、その元集合の判定がどの索引に照らした値かを示す参照（反映済みの索引）を持ちます。どちらも索引そのものへの参照で、版の番号や履歴は持ちません。
- 元集合の構築は、開始時に配送済みの索引を一度読み、全行の判定に使い、同じ参照を反映済みの索引にします。元集合を複写して使う要求は、行と同じ排他の中で反映済みの索引も写します。
- 照合は、反映済みの索引が配送済みの索引と違うときだけ行います。反映済みの索引を配送済みの索引へ更新し、比較キーを持つ未所持行の判定を引き直し、値が変わった行だけを既存の局所更新（`ReplaceDetailProjection` から `PlaylistDetailVirtualView.ApplyChange`）へ流します。移動・出入り・セル編集中の位置の保留・通知は、既存の経路に従います。照合では正規化を行いません。
- 局所更新で元行を差し替えるときは、差替え後の行の判定を、その元集合の反映済みの索引で引き直します。照合の前に作って保留していた投影が、照合の後に古い判定を戻すことを防ぎます。
- 配送済みの索引を更新して照合する契機は二つです。
  - ライブラリ変更の適用（`ApplyLibraryChanges`）。既存の差分をすべて反映した後、同じ排他の中で配送済みの索引を現在の索引へ更新し、表示中の元集合を照合します。公開は、その適用の既存の公開と同じ時点です。
  - 索引の設置の完了。UIスレッドで、配送済みの索引を更新し、構築中・採用待ちの要求へデータの変化を知らせ、表示中の元集合を照合して公開します。
- 構築中・採用待ちの要求は、採用前の候補の準備（`TryPrepareDetailCandidate`）の最後に、要求の元集合と一覧を同じ関数で照合します。
- 索引が変わらない確定では、差分の適用が同じ参照を返すため、照合は行いません。照合の処理量は、開いている元集合の未所持行の数で決まり、ライブラリの譜面数には依存しません。
- `BASE` 列で並べ替えていない一覧と、`base` で絞り込んでいない一覧では、判定が変わっても行は移動も出入りもせず、その行の表示だけが変わります。
- 全置換では索引が破棄され、詳細は既存の流れで作り直されます。次の設置まで、未所持行は `None` です。
- 行ごとの厳密な時機と、カタログの版との一致は保証しません。保証するのは、契機の後に、表示・並び・絞込みが配送済みの索引へ収束することです。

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
