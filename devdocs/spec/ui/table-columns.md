# 一覧の列と既定値

## 目的と適用範囲

`CustomTableView` の列の保存値、初期表示、幅、ツールチップ、編集可能な項目を定めます。描画・操作・仮想化は[一覧表示](table-view.md)に従います。

## 用語

[共通用語集](../glossary.md)を参照します。コードの識別子は原表記を使います。

## 仕様

### 列設定の選択と保存

メイン一覧とプレイリスト一覧の列初期化は、所有する確認入口が明示的なOKを得た場合だけ、設定を置換します。否定、閉鎖、確認の表示失敗では初期化しません。表示失敗は、所有イベントで一度案内します。任意の失敗通知が失敗しても、初期化を実行したことにはしません。

列設定は、`ICustomTableColumnLayout` の `Width`、`DisplayIndex`、`Visibility` で表します。列は、可視のものを `DisplayIndex` の順に、同値なら `FallbackOrder` の順で作ります。幅・順序・表示状態の変更と明示的な初期化は設定へ反映し、[通常項目として非同期で保存](../runtime/settings-persistence.md#通常項目の非同期保存)します。統合候補一覧の列設定は起動中だけ保持します。

表示先ごとに使う列設定は次のとおりです。

| 表示先 | 設定 |
| --- | --- |
| 通常・フォルダ表示 | `STANDARD` |
| LR2互換性警告 | `UNREGISTERED` |
| プレイリスト詳細、未所持表示 | `PLAYLIST` |
| ゼロノート | `ZERO_NOTE` |
| 解析失敗 | `CHART_INFO_PARSE_ERROR` |
| リソース不足、音源不足、全件確認、新規導入済み | `FULLSCAN` |
| 重複 | `DUPLICATE` |
| 文字化け、修正済み | `ENCODING` |
| 導入保留 | `INSTALL` |
| 履歴 | `PLAY_HISTORY` |
| プレイリスト一覧 | 独立した `PlaylistSummaryColumnSettings` |
| [統合候補一覧](../library/duplicate-files.md#統合候補一覧) | 独立した `DuplicateMergeCandidateColumnSettings`。起動中だけ保持し、設定へ保存しない |

並べ替えや検索条件の変更は、表示先の変更ではありません。現在のツリー選択へ解決してから設定を選び、同じ表示先の設定が適用済みなら再適用しません。プレイリスト一覧の設定は、独立して互換性を補完します。

既定値は、設定オブジェクトがないときだけ作成します。利用者が保存した幅・順序・表示状態を、既定値で上書きしません。廃止された `dataGridColumnsSettings` は、現行の設定へ読み替えません。既知の廃止キー `*ColumnsSettings` と `BmsonColumnSettingsMigrationVersion` は、旧版から引き継いだ設定のコピーと保存時に除去しますが、未知の設定を一括して削除しません。

### 初期表示

次は、新しい設定オブジェクトを作成したときの初期の可視列です。幅は、`CustomTableColumnSettings` または `PlaylistSummaryColumnSettings` の既定値です。利用者が列幅、表示順、表示/非表示を変更した後は、保存済みの設定が優先されます。

#### 通常ライブラリ

`STANDARD`

| 順序 | 列の識別子 | 見出し | 幅 |
| ---: | --- | --- | ---: |
| 1 | `Status` | `♬` | 18 |
| 2 | `Title` | `TITLE` | 200 |
| 3 | `Artist` | `ARTIST` | 100 |
| 4 | `Genre` | `GENRE` | 100 |
| 5 | `Mode` | `KEYS` | 50 |
| 6 | `Folder` | `FOLDER` | 140 |
| 7 | `Path` | `PATH` | 250 |
| 8 | `Clear` | `CLEAR` | 90 |
| 9 | `Rank` | `DJ LEVEL` | 60 |
| 10 | `Rate` | `RATE` | 60 |
| 11 | `Bp` | `BP` | 40 |
| 12 | `Level` | `LEVEL` | 50 |
| 13 | `ChartDifficulty` | `DIFFICULTY` | 80 |
| 14 | `ChartJudge` | `JUDGE` | 70 |
| 15 | `ChartJudgePercent` | `JUDGE%` | 60 |
| 16 | `Notes` | `NOTES` | 40 |
| 17 | `ChartLongNotes` | `LONG` | 40 |
| 18 | `ChartScratchNotes` | `SCRATCH` | 40 |
| 19 | `ChartMainBpm` | `MAINBPM` | 40 |
| 20 | `ChartMinBpm` | `MINBPM` | 40 |
| 21 | `ChartMaxBpm` | `MAXBPM` | 40 |
| 22 | `ChartSoflan` | `SOFLAN` | 40 |
| 23 | `ChartTotal` | `TOTAL` | 40 |
| 24 | `ChartTotalPerNote` | `T/N` | 40 |
| 25 | `ChartDuration` | `DURATION` | 60 |
| 26 | `ChartFeature` | `FEATURE` | 60 |
| 27 | `ChartDensity` | `DENSITY` | 40 |
| 28 | `ChartPeakDensity` | `PEAK` | 40 |
| 29 | `ChartEndDensity` | `END` | 40 |
| 30 | `PlaylistSymbols` | `PLAYLIST` | 70 |

#### LR2互換性警告

`UNREGISTERED`

LR2互換性警告の画面は、LR2連携モードと単独動作モードの両方で表示します。通常のライブラリより警告内容の確認を優先するため、`Warning` を初期表示に含めます。

| 順序 | 列の識別子 | 見出し | 幅 |
| ---: | --- | --- | ---: |
| 1 | `Status` | `♬` | 18 |
| 2 | `Warning` | `WARNING` | 200 |
| 3 | `Title` | `TITLE` | 200 |
| 4 | `Artist` | `ARTIST` | 100 |
| 5 | `Genre` | `GENRE` | 100 |
| 6 | `Mode` | `KEYS` | 50 |
| 7 | `Folder` | `FOLDER` | 140 |
| 8 | `Path` | `PATH` | 250 |
| 9 | `PlaylistSymbols` | `PLAYLIST` | 70 |
| 10 | `CharcterEncoding` | `ENCODING` | 130 |

#### プレイリスト詳細

`PLAYLIST`

| 順序 | 列の識別子 | 見出し | 幅 |
| ---: | --- | --- | ---: |
| 1 | `Status` | `♬` | 18 |
| 2 | `Folder` | `FOLDER` | 80 |
| 3 | `Title` | `TITLE` | 200 |
| 4 | `Artist` | `ARTIST` | 100 |
| 5 | `Url1` | `URL1` | 40 |
| 6 | `Url2` | `URL2` | 40 |
| 7 | `BaseCandidate` | `BASE` | 40 |
| 8 | `Comment` | `COMMENT` | 200 |
| 9 | `Clear` | `CLEAR` | 90 |
| 10 | `Rank` | `DJ LEVEL` | 60 |
| 11 | `Rate` | `RATE` | 60 |
| 12 | `Bp` | `BP` | 40 |
| 13 | `ChartJudge` | `JUDGE` | 70 |
| 14 | `ChartJudgePercent` | `JUDGE%` | 60 |
| 15 | `Notes` | `NOTES` | 40 |
| 16 | `ChartLongNotes` | `LONG` | 40 |
| 17 | `ChartScratchNotes` | `SCRATCH` | 40 |
| 18 | `ChartMainBpm` | `MAINBPM` | 40 |
| 19 | `ChartMinBpm` | `MINBPM` | 40 |
| 20 | `ChartMaxBpm` | `MAXBPM` | 40 |
| 21 | `ChartSoflan` | `SOFLAN` | 40 |
| 22 | `ChartTotal` | `TOTAL` | 40 |
| 23 | `ChartTotalPerNote` | `T/N` | 40 |
| 24 | `ChartDuration` | `DURATION` | 60 |
| 25 | `ChartFeature` | `FEATURE` | 60 |
| 26 | `ChartDensity` | `DENSITY` | 40 |
| 27 | `ChartPeakDensity` | `PEAK` | 40 |
| 28 | `ChartEndDensity` | `END` | 40 |
| 29 | `PlaylistSymbols` | `PLAYLIST` | 70 |
| 30 | `AddDate` | `ADD DATE` | 130 |

`BaseCandidate` は、プレイリスト詳細の設定（`PLAYLIST`。未所持のみの表示もこの設定を使います）でだけ表示対象にし、列選択メニューにもプレイリスト詳細でだけ出します。保存済みの列設定にこの列の設定がない場合は、表示する状態で `Url2` の直後の表示位置へ補い、それより後ろの列の表示位置を一つずつ後ろへずらします。他の列の幅・可視性と、列どうしの前後関係は変えません。

`AddDate` は、プレイリスト項目の追加日時（`playlist_entry.adddate`）を `yyyy-MM-dd HH:mm:ss` で表示します。所持・未所持を問わず保存値を時刻帯の変換なしで使い、並べ替えは表示に出ない秒未満も含めて比べます。編集はできません。列の表示対象と列選択メニューの項目は、`BaseCandidate` と同じくプレイリスト詳細だけです。

保存済みの列設定に `AddDate` がない場合は、補完を行わず、初期値（表示、幅130、表示位置は未設定）のまま使います。表示位置が未設定の列は可視列の末尾に並ぶため、既存の設定では右端に表示されます。利用者が列を移動するまで位置は確定せず、幅・位置・表示状態を変更した後はその値を保ちます。日時の検索は[キーワード検索](keyword-search.md#正規表現の表示候補)を参照します。

#### ゼロノート

`ZERO_NOTE`

| 順序 | 列の識別子 | 見出し | 幅 |
| ---: | --- | --- | ---: |
| 1 | `Status` | `♬` | 18 |
| 2 | `Title` | `TITLE` | 200 |
| 3 | `Artist` | `ARTIST` | 100 |
| 4 | `Mode` | `KEYS` | 50 |
| 5 | `Warning` | `WARNING` | 200 |
| 6 | `Notes` | `NOTES` | 40 |
| 7 | `PlaylistSymbols` | `PLAYLIST` | 70 |
| 8 | `Folder` | `FOLDER` | 140 |
| 9 | `Path` | `PATH` | 250 |
| 10 | `Hash` | `MD5 HASH` | 240 |

#### 譜面メタデータ解析失敗

`CHART_INFO_PARSE_ERROR`

| 順序 | 列の識別子 | 見出し | 幅 |
| ---: | --- | --- | ---: |
| 1 | `Status` | `♬` | 18 |
| 2 | `PlaylistSymbols` | `PLAYLIST` | 70 |
| 3 | `WavHealth` | `WAV` | 40 |
| 4 | `BgaHealth` | `BGA` | 40 |
| 5 | `MovieHealth` | `MOVIE` | 40 |
| 6 | `Warning` | `WARNING` | 200 |
| 7 | `Title` | `TITLE` | 200 |
| 8 | `Artist` | `ARTIST` | 100 |
| 9 | `Mode` | `KEYS` | 50 |
| 10 | `Folder` | `FOLDER` | 140 |
| 11 | `Path` | `PATH` | 250 |
| 12 | `Hash` | `MD5 HASH` | 240 |

#### 全件確認・新規導入済み・ファイル不足

`FULLSCAN`

| 順序 | 列の識別子 | 見出し | 幅 |
| ---: | --- | --- | ---: |
| 1 | `Status` | `♬` | 18 |
| 2 | `PlaylistSymbols` | `PLAYLIST` | 70 |
| 3 | `WavHealth` | `WAV` | 40 |
| 4 | `BgaHealth` | `BGA` | 40 |
| 5 | `MovieHealth` | `MOVIE` | 40 |
| 6 | `Warning` | `WARNING` | 200 |
| 7 | `InstallDst` | `INSTL DST` | 250 |
| 8 | `InstallDstTitle` | `INSTALL DST TITLE` | 200 |
| 9 | `Title` | `TITLE` | 200 |
| 10 | `InstallDstArtist` | `INSTALL DST ARTIST` | 100 |
| 11 | `Artist` | `ARTIST` | 100 |
| 12 | `Mode` | `KEYS` | 50 |
| 13 | `Folder` | `FOLDER` | 140 |
| 14 | `Path` | `PATH` | 250 |
| 15 | `Hash` | `MD5 HASH` | 240 |

`InstallDstTitle` / `InstallDstArtist` は、導入先フォルダを代表するタイトル・アーティストの組です。実在する最頻ペアの整理済み表記を表示し、有効ペアがなければ両列とも空欄にします。集計と表示の契約は[導入先推定](../library/install-estimation.md#比較用の基本情報と導入先の代表ペア)に従います。

ヘッダーの文字列は、リソース `Header_InstallDstTitle` / `Header_InstallDstArtist` に定義されています。

#### インストール保留

`INSTALL`

初期列は `FULLSCAN` と同じ `ApplyInstallAndFullScanDefaults()` を使います。

#### 重複ファイル

`DUPLICATE`

| 順序 | 列の識別子 | 見出し | 幅 |
| ---: | --- | --- | ---: |
| 1 | `Status` | `♬` | 18 |
| 2 | `PlaylistSymbols` | `PLAYLIST` | 70 |
| 3 | `WavHealth` | `WAV` | 40 |
| 4 | `BgaHealth` | `BGA` | 40 |
| 5 | `MovieHealth` | `MOVIE` | 40 |
| 6 | `Warning` | `WARNING` | 200 |
| 7 | `Hash` | `MD5 HASH` | 240 |
| 8 | `Title` | `TITLE` | 200 |
| 9 | `Artist` | `ARTIST` | 100 |
| 10 | `Mode` | `KEYS` | 50 |
| 11 | `Path` | `PATH` | 250 |
| 12 | `Folder` | `FOLDER` | 140 |

#### 文字化け / 修正済み

`ENCODING`

| 順序 | 列の識別子 | 見出し | 幅 |
| ---: | --- | --- | ---: |
| 1 | `Status` | `♬` | 18 |
| 2 | `CharcterEncoding` | `ENCODING` | 130 |
| 3 | `Title` | `TITLE` | 200 |
| 4 | `Artist` | `ARTIST` | 100 |
| 5 | `Genre` | `GENRE` | 100 |
| 6 | `Mode` | `KEYS` | 50 |
| 7 | `Folder` | `FOLDER` | 140 |
| 8 | `Path` | `PATH` | 250 |

#### プレイリストサマリー

`PlaylistSummaryColumnSettings`

| 順序 | 列の識別子 | 見出し | 幅 |
| ---: | --- | --- | ---: |
| 1 | `PlaylistId` | `ID` | 60 |
| 2 | `OutputBase` | `OUTPUT` | 100 |
| 3 | `Name` | `NAME` | 220 |
| 4 | `CompatPrefix` | `PREFIX` | 80 |
| 5 | `Symbol` | `SYMBOL` | 70 |
| 6 | `LastUpdate` | `LAST UPDATE` | 145 |
| 7 | `TotalCharts` | `TOTAL` | 80 |
| 8 | `OwnedCharts` | `OWNED` | 80 |
| 9 | `MissingCharts` | `MISSING` | 80 |
| 10 | `OwnedRatio` | `OWNED %` | 80 |
| 11 | `Link` | `LINK` | 70 |
| 12 | `IsExternalSync` | `SYNC` | 70 |
| 13 | `Status` | `STATUS` | 90 |
| 14 | `IsRootFolder` | `ROOT` | 70 |
| 15 | `BmtSort` | `BMT SORT` | 80 |
| 16 | `IsBmtOutput` | `BMT OUTPUT` | 95 |

`FolderName` (`FOLDER NAME`, 160)、`Header` (`HEADER`, 70)、`Data` (`DATA`, 70) は初期非表示で保持します。`FolderName` は `Name` の直後、`Header` / `Data` は `Link` の直後の表示順を持ちます。`Status` のヘッダーは `Resources.Playlist_summary_status_header` に定義されています。

`FolderName` は、プレイリストの保存値 `output_dir` が未設定の場合でも、プロパティ画面と同じく、プレイリスト名に由来する実効のフォルダ名を表示します。この場合は、メイン一覧の未定義メタデータと同じ `UndefinedCellBackground` を、セルの背景に使います。

#### プレイログ

`PLAY_HISTORY`

プレイログ一覧は、通常の譜面一覧と同じ `CustomTableView` を使いますが、行の型は `PlayHistoryRow` です。プレイ時点、更新内容、プレイ時のスコアを確認するための列を、初期表示します。既定の `BEST RATE` は、単位 `%` を付けず、`66.67 -> 83.33` のように数値だけで表示します。

| 順序 | 列の識別子 | 見出し | 幅 |
| ---: | --- | --- | ---: |
| 1 | `PlayHistoryPlayedAt` | `DATE` | 130 |
| 2 | `PlayHistoryFolderLabels` | `FOLDER` | 90 |
| 3 | `Title` | `TITLE` | 200 |
| 4 | `PlayHistoryBestClear` | `CLEAR` | 120 |
| 5 | `PlayHistoryBestDjLevel` | `BEST DJ` | 90 |
| 6 | `PlayHistoryBestRate` | `BEST RATE` | 90 |
| 7 | `PlayHistoryBestExscore` | `BEST EXSCORE` | 90 |
| 8 | `PlayHistoryBestBp` | `BP` | 90 |
| 9 | `PlayHistoryBestCombo` | `COMBO` | 90 |
| 10 | `PlayHistoryKind` | `TYPE` | 70 |
| 11 | `PlayHistoryOption` | `OPTION` | 120 |
| 12 | `PlayHistoryOpHistory` | `OP HISTORY` | 90 |
| 13 | `PlayHistoryPlayExscore` | `PLAY EXSCORE` | 100 |
| 14 | `PlayHistoryJudges` | `JUDGES` | 180 |

`ARTIST`、`MD5 HASH`、`SHA256`、`RAW HASH`、`FINALIZED` などは、ヘッダーの右クリックメニューから表示できる補助列として保持します。MD5は既存の `Hash` のレイアウトを使い、履歴の `Md5` の値を、表示・並べ替え・通常のコピーへ渡します。SHA256と取得元の生ハッシュは、別の列として維持します。既存設定の幅・位置・可視性は変えず、未設定の表示位置だけを補完します。`PROVIDER` / `SOURCE` 系は、内部判定用の列設定として保持しますが、利用者向けの通常のメニューには出しません。

### 初期非表示の列

メイン一覧の列設定は共通です。主な初期非表示列と幅は次のとおりです。

| 列 | 幅 |
| --- | ---: |
| `EntryLevel` | 80 |
| `Tag` | 50 |
| `Memo` | 200 |
| `Sha256` | 480 |
| `Ranking`（`RANKING`）・`RankingLastupdate`（`RANK UPDATE`） | 各95 |
| `Score`・`Combo` | 各40 |

順位と更新日時は[LR2IR順位の反映](../integration/lr2-ranking.md#一覧への反映)に従います。

譜面一覧とプレイリスト詳細の `BP%` は初期非表示、幅60で、`BP` の直後に配置します。旧設定でもこの列の位置が未設定のときに一度だけ補い、既存列の相対順・幅・表示状態を保持します。以後は他の列と同様に、利用者が保存した位置・幅・表示状態を使います。

分子は一覧に表示する最小BP、分母は `NOTES` に表示する譜面の解析ノーツ数です。BPが未記録・負値、またはNOTESが未取得・0以下の場合は空欄です。その他は `RATE` と同じ小数点以下2桁の百分率で右寄せし、0は `0.00%`、100%を超える値もそのまま表示します。並べ替えには丸める前の比率を使い、成績または解析ノーツ数が変わったときは表示と並び順を更新します。

`EntryLevel`、`Url1`、`Url2`、`Comment`、`Memo` など、プレイリストの編集に関係する列は、プレイリスト詳細に限って、ヘッダーの右クリックメニュー（列選択メニュー）へ表示します。通常のライブラリには、編集機能だけを露出させません。

旧版で保存した `TScore` と `ScoreDifficulty` は読み飛ばし、残る列の幅・表示順・表示状態を保持します。

### 幅の制約

`CustomTableColumn` の既定の制約は、`MinWidth=40`、`MaxWidth=unbounded`、`CanResize=true`、`CanReorder=true` です。次の列だけ、個別に指定します。

#### メイン一覧

| 列 | 見出し | MinWidth | MaxWidth | CanResize | CanReorder | 備考 |
| --- | --- | ---: | ---: | --- | --- | --- |
| Status | `♬` | 18 | 18 | false | false | 固定アイコン列 |
| Mode | `KEYS` | 50 | 50 | false | true | 幅固定 |
| Url1 | `URL1` | 40 | unbounded | true | true | 40 DIPは取得アイコン、広幅は元URLの通常セル |
| Url2 | `URL2` | 40 | unbounded | true | true | 40 DIPは取得アイコン、広幅は元URLの通常セル |
| BaseCandidate | `BASE` | 40 | 40 | false | true | 幅固定。プレイリスト詳細にだけ置き、本体候補のある未所持行にフォルダのアイコンを描く（[未所持行の本体候補](../playlist/base-candidates.md#列)） |
| AddDate | `ADD DATE` | 120 | unbounded | true | true | 中央揃え。プレイリスト詳細にだけ置き、項目の追加日時を表示する |
| Hash | `MD5 HASH` | 40 | 240 | true | true | 最大幅のみ制限 |
| Sha256 | `SHA256 HASH` | 40 | 480 | true | true | 最大幅のみ制限 |
| WavHealth | `WAV` | 40 | 50 | true | true | リソース健全性 |
| BgaHealth | `BGA` | 40 | 50 | true | true | リソース健全性 |
| MovieHealth | `MOVIE` | 40 | 50 | true | true | リソース健全性 |
| CharcterEncoding | `ENCODING` | 40 | 130 | true | true | 文字コード表示 |

上記以外のメイン一覧の列は、既定の制約を使います。`Ranking` も既定の制約で、初期幅は95ですが、`MinWidth=40`、`MaxWidth=unbounded` でリサイズできます。`Rate` と `ChartDuration` は初期幅を60にしますが、個別の最小幅と最大幅は指定しません。

URL1/URL2の役割は、保存済みの `Width` だけから復元し、別の表示モードは保存しません。幅を40 DIPへ戻すと、取得アイコンへ戻ります。広い幅では、元のURLを左寄せで表示し、通常のテキストと同じ、省略時のツールチップと再クリックによる編集を使います。クリック・F2・文字入力・空のURL・権限と、幅の変更中の編集の終端は、[一覧の編集仕様](table-view.md#行のドラッグと編集)に従います。設定の読戻し後の既定値の補完で、利用者のURL列の幅を上書きしません。

#### プレイリスト一覧

プレイリストサマリーの列は、すべて既定の制約（`MinWidth=40`、`MaxWidth=unbounded`、`CanResize=true`、`CanReorder=true`）を使います。

### ツールチップ

`TooltipSelector` が返す意味付きの説明は、文字列が省略されていなくても表示します。その他の通常テキスト列では、`AutoTrimTooltip=true` で実際に省略される幅の場合だけ全文を表示します。省略判定は描画と同じ書体、スコア用書体、DPI、言語設定を使います。

| 対象 | 説明 |
| --- | --- |
| メイン一覧の `Status` | `PLAY`、`LOADING`、`PAUSE`、`FORWARD`、`BACKWARD`、`SEARCHING` の説明。`NONE` は出さない |
| `Url1` / `Url2` | `UrlToolTipText` / `UrlDiffToolTipText` |
| `Warning` | 詳細な `WarningTooltipText`。セルは短い `WarningDigestText` |
| `Comment` / `Memo` | それぞれの文字列 |
| `PlaylistSymbols` | セルの記号に対応する `RefTablesNames` |
| プレイリスト一覧の `Link` / `Header` / `Data` | 開く先の `LinkUri` / `HeaderUri` / `DataUri` |
| プレイリスト一覧の `Status` | `StatusDetail` |
| 履歴の `FOLDER` | `PlaylistNames`。他の履歴テキスト列は省略時に全文を表示 |

ツールチップの幅は列ごとに決めます。幅の指定がない列は、文字列をそのまま表示します。`Comment`・`Memo` は、420 DIPの固定幅で折り返します。統合候補一覧（分裂配置の一覧を含む）と整理候補一覧の `STATUS` は、420 DIPを最小幅として内容の幅まで広げ、フルパスを含む行を途中で折り返しません。上限は主モニターの作業領域の幅から48 DIPを引いた幅で、これを超える行だけを折り返します。

意味付きの説明がない通常のテキスト列は、原則として省略時に全文を表示します。次の列は対象外です。

| 一覧 | 対象外の列 |
| --- | --- |
| メイン | `Status`、`Mode`、`Clear`、`Rank`、`Rate`、`ChartDifficulty`、`ChartJudge`、`WavHealth`、`BgaHealth`、`MovieHealth` |
| プレイリスト | `PlaylistId`、`OutputBase`、`CompatPrefix`、`Symbol`、`IsExternalSync`、`IsRootFolder`、`BmtSort`、`IsBmtOutput` |

### リソース健全性の3列

保留の各健康度列は[設定先・先頭候補・入力元の優先順位](../library/warnings.md#リソース状態の評価)で評価し、設定先・候補では同梱を加算します。通常所持・新規導入済みは実配置の評価です。

`WAV`・`BGA`・`MOVIE` は、各カテゴリの照合可能な使用キーと名前付き非照合の個別件数を合成した存在数／要求数を百分率で表示します。未使用定義の欠損を分母へ加えず、同一ファイルへの複数ID参照は一件です。不足が一件でもあれば100%と表示しません。要求0件は対象外の `-`、未検査・未解決で数値を求められない場合も `-` とします。内部の検査済み判定は表示値から決めません。

不足警告の詳細は `WARNING` のツールチップで確認します。列の表示やツールチップのために譜面の再読取りや広域走査を開始しません。計数・保存は[リソース健全性](../core/data-and-indexes.md#リソース健全性)、警告の投影・更新は[警告仕様](../library/warnings.md#リソース状態の評価)に従います。

### 導入先候補の表示

候補を持つ `InstallDst` のセルは、候補を選べる印「▼」を表示します。導入先が未設定なら翻訳済みの「候補を選択…」を、設定済みなら現在のパスを添えます。印の位置は固定せず、通常の列幅で長いパスが省略されても、印をセル内に残します。候補がないセルは、パスだけを表示します。装飾は描画用の文字列だけに付け、編集の初期値、セルのコピー、TSV、候補項目、モデルの導入先、ソートキーには混ぜません。この印があるセルは、[最初のクリック](table-view.md#セル編集の開始と終端)で候補一覧を開きます。

### 列定義と変更時の整合

`CustomTableColumn` は識別子、見出し、設定、並べ替え項目、文字列・色・説明・チェック状態の取得方法、セルの種類、編集先と候補取得方法を定義します。セルの種類は `Text`、`DownloadIcon`、`FolderIcon`、`StatusIcon`、`ActionText`、`CheckBox` です。`FolderIcon` は表示だけのアイコンで、クリックしても操作を起こしません。`SortMemberPath` がなければ並べ替え不可、`EditPropertyName` がなければ編集不可です。

列を追加・変更しても、設定プロパティ・生成される列・列選択メニューの対応を保ち、並べ替え・説明・表示形式・編集・操作の可否と保存値の互換性を揃えます。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 列変更と初期化の非同期保存 | [`CustomTableView`](../../../BeMusicSeeker/Views/CustomTable/CustomTableView.cs)、[`Settings`](../../../BeMusicSeeker/Properties/Settings.cs) の列設定の変更受付 | [`MainWindowChartPresentationWpfTests.ColumnEditsAndConfirmedReset_RoundTripThroughDeferredSave`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowChartPresentationWpfTests.cs) が、主一覧とプレイリスト一覧の実操作で変更した列と、初期化後の設定の再読込みを確認する。 |
| 保存済み列設定の保持と欠損補完 | [`CustomTableColumnSettings`](../../../BeMusicSeeker/Models/Settings/CustomTableColumnSettings.cs)、[`PlaylistSummaryColumnSettings`](../../../BeMusicSeeker/Models/Settings/PlaylistSummaryColumnSettings.cs)、[`ICustomTableColumnLayout`](../../../BeMusicSeeker/Models/Settings/ICustomTableColumnLayout.cs) | [`CustomTableColumnSettingsTests`](../../../tests/BeMusicSeeker.Core.Tests/CustomTable/CustomTableColumnSettingsTests.cs) は保存済みの選択・幅等を保持し、欠損した設定だけを補うことと、新規設定で非表示列を含む表示位置が一意になることを確認する。`SavedColumnSettingsFromPreviousVersion_AreReadWithoutRevertingUserChoices` と `SavedColumnSettingsFromPreviousVersion_ResaveRemainingElementsAndPreserveUserChoices` が、列設定の型を `BeMusicSeeker.ViewModels` に置いていた版が保存した実XMLの固定入力から全表示先とプレイリスト一覧の利用者の値を読み、残る列の要素名・列挙名を保持し、廃止した列の設定が再保存されないことを確認し、`ColumnLayouts_NotifyWidthDisplayIndexAndVisibilityChangesSynchronously` が両方の `ColumnLayout` の幅・表示位置・表示状態の同期の通知を確認する。既定値の全一覧・全順序は固定しない。 |
| 列の定義、意味付きの説明、表示と編集の値 | [`CustomTableColumnFactory`](../../../BeMusicSeeker/Views/CustomTable/CustomTableColumn.cs) | [`CustomTableColumnFactoryTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/CustomTable/CustomTableColumnFactoryTests.cs)、[`CustomTableColumnFactoryTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/CustomTable/CustomTableColumnFactoryTests.cs) |
| ツールチップの幅（固定幅での折り返し、最小幅から内容の幅までの拡大と上限） | [`CustomTableColumn.TooltipTextWidth`・`TooltipGrowsToContent`](../../../BeMusicSeeker/Views/CustomTable/CustomTableColumn.cs)、[`CustomTableView.CreateCellToolTipContent`](../../../BeMusicSeeker/Views/CustomTable/CustomTableView.cs) | [`CustomTableColumnFactoryTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/CustomTable/CustomTableColumnFactoryTests.cs) の `CandidateStatusColumns_GrowTooltipToContentWhileCommentAndMemoStayFixed` は、二つの `STATUS` が広げる指定を持ち、`Comment`・`Memo` が固定幅のままであることを確認する。[`CustomTablePhase6CacheTests`](../../../tests/BeMusicSeeker.Windows.Tests/CustomTable/CustomTablePhase6CacheTests.cs) の `CustomTableView_CreatesWrappedTooltipContentWhenWidthIsSpecified` は固定幅の折り返しを、`CustomTableView_GrowingTooltipContentKeepsMinimumWidthAndWrapsOnlyBeyondTheScreenLimit` は実際に測った大きさで、最小幅、長い一行への拡大、上限を超える行の折り返しを確認する。 |
| WAV・BGA・MOVIEの未判定／対象外表示と数値の百分率表示 | [`CustomTableColumnFactory`](../../../BeMusicSeeker/Views/CustomTable/CustomTableColumn.cs) の各列の文字列取得 | [`CustomTableColumnFactoryTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/CustomTable/CustomTableColumnFactoryTests.cs)、[`CustomTableColumnFactoryTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/CustomTable/CustomTableColumnFactoryTests.cs) で実際の列formatterへnullと数値を渡し、3列の `-` と百分率を確認する。計数・検査済み判定は保守テストへ分担する。 |
| URL列の可変幅と保存後の役割復元 | `CustomTableColumnFactory`、`CustomTableColumn`、`CustomTableColumnSettings` | `CustomTableColumnFactoryTests.CreateMainColumns_UsesCurrentWidthForUrlDisplayAndRawEditing` は両URL列の可変幅と元URL、`CustomTableColumnLayout_ResizeHitPrefersResizableColumnBoundary` はURLのresize受理と状態列の固定を確認する。`CustomTableColumnSettingsTests.UrlWidths_SaveAndReloadThroughProviderRestoreColumnRoles` は専用パスの実Settings providerへ異なる幅を保存し、新wrapperの読戻し・既定補完後の実factoryから幅と役割を復元する。入力・描画・局所cacheの保証は[一覧](table-view.md#実装とテストの対応)へ分担する。 |
| 本体候補列（`BaseCandidate`）の表示・色・編集不可・幅固定・並べ替え項目、プレイリスト詳細以外では表示しない | `CustomTableColumnFactory`、`CustomTableColumn`、`CustomTableCellKind.FolderIcon`、`CustomTableSurface` | `CustomTableColumnFactoryTests.BaseCandidateColumn_IconOnlyForAvailableWithDefaultColorAndNoEdit`（Core、文字・既定色・URL1の色・表示種別）と `CustomTableRenderingTests.BaseCandidateColumn_DrawsCenteredIconOnlyForAvailableAndKeepsSelectionForegroundRules`（Windows、中央の描画・選択と現在セルの文字色・クリックで操作も編集も起こさない）。自身の色を持つアイコンが選択・現在セルでも保たれる汎用規則は `CustomTableRenderingTests.IconCellsWithOwnForeground_KeepItOverSelectionAndCurrentCell`。 |
| BP% の初期配置、旧設定の補完、表示切替 | `CustomTableColumnSettings`、`CustomTableColumnFactory`、譜面一覧の列選択メニュー | [列設定のテスト](../../../tests/BeMusicSeeker.Core.Tests/CustomTable/CustomTableColumnSettingsTests.cs)で初期化・旧XML・同じ位置の列がある場合の隣接・保存後の利用者の配置を確認する。[列メニューのテスト](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowChartPresentationWpfTests.cs)で通常一覧とプレイリスト詳細の設定切替を確認する。 |
| BP% の計算・表示と両入力の更新 | `ChartScoreSnapshot.GetBpRatio`、`ChartListOrder`、プレイリスト詳細の並べ替え | [表示とコピー](../../../tests/BeMusicSeeker.Core.Tests/CustomTable/CustomTableColumnFactoryTests.cs)で分母・欠損・0・100%超の表示を確認する。[通常一覧](../../../tests/BeMusicSeeker.Core.Tests/ChartList/RegularChartNormalLibraryRefreshTests.ScoreChanges.cs)と[プレイリスト詳細](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistCatalogViewChangeTests.cs)で、表示上同値の比率の整列と、BP・NOTES それぞれの変更後の表示と順序を確認する。 |
| 本体候補列の保存済み設定への一度だけの補完（`Url2` の直後、後ろの列を一つずつ後ろへ） | `CustomTableColumnSettings.EnsureChartInfoColumnDefaults` | `CustomTableColumnSettingsTests` の `SavedPlaylistColumnsWithoutBaseCandidate_InsertVisibleAfterUrl2KeepingOtherChoices`（旧版の保存XML、手組みの配置、`Url2` が非表示、他の表示種別）、`SavedBaseCandidateChoice_SurvivesSaveReloadAndRepeatedCompletion`（補完の重ね掛け・保存・読戻し）、`SavedColumnSettingsFromPreviousVersion_ResaveRemainingElementsAndPreserveUserChoices`（保存要素の集合） |
| 追加日時列（`AddDate`）の表示・編集不可・プレイリスト詳細だけの出現、秒未満を含む並べ替え | `CustomTableColumnFactory`、`PlaylistDetailSourceRow.AddDate`、`PlaylistDetailSortEngine` | `CustomTableColumnFactoryTests.AddDateColumn_ShowsStoredTimestampOnlyInPlaylistDetail`（文化圏・時刻帯によらない秒までの表示、所持・未所持行、他の表示種別）、`LibraryChartRowSortEngineTests.PlaylistDetailSortEngine_AddDateUsesStoredValueThenTitleAndEntryOrder`（列の並べ替え名からの実整列と同値順） |
| 追加日時列の設定がない保存値での右端の表示と、利用者の幅・位置・非表示の保持 | `CustomTableColumnSettings.AddDate`、`CustomTableColumnFactory` | `CustomTableColumnSettingsTests.SavedPlaylistColumnsWithoutAddDate_AppearRightmostAndKeepUserChoices`（旧版の保存XML、保存・読戻し、他の表示種別） |
| 列選択メニューの本体候補列の項目（`URL2` の直後）と追加日時列の項目（プレイリスト詳細でだけ表示、チェックと表示状態の連動） | [`MainWindow.xaml`](../../../BeMusicSeeker/Views/MainWindow/MainWindow.xaml) の `tableColumnHeaderContextMenu` | [`MainWindowChartPresentationWpfTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowChartPresentationWpfTests.cs) の `ColumnHeaderMenu_PlaylistOnlyItemsFollowPlaylistVisibilityAndToggleTheirLayouts` |
| 導入先候補0・1・2件と設定先有無、表示装飾と生パスの分離 | [`CustomTableColumnFactory`](../../../BeMusicSeeker/Views/CustomTable/CustomTableColumn.cs) の `InstallDst` | [`CustomTableColumnFactoryTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/CustomTable/CustomTableColumnFactoryTests.cs)、[`CustomTableColumnFactoryTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/CustomTable/CustomTableColumnFactoryTests.cs) の `InstallDestinationCell_DecoratesCandidatesWithoutChangingEditPaths`: 6通りの表示、編集初期値、セルコピー・TSVの生パス、モデルの導入先、候補項目を確認する。 |
| 候補の印と長い導入先の省略表示 | `CustomTableColumnFactory`、`CustomTableSurface` | [`CustomTablePhase6CacheTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/CustomTable/CustomTablePhase6CacheTests.cs)、[`CustomTablePhase6CacheTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/CustomTable/CustomTablePhase6CacheTests.cs) の `InstallDestinationCell_RendersCandidateMarkerInsideNarrowCell`: 幅250px・既定行高で実列を描画し、候補0・1・2件と設定先有無について、長いパスが省略されても候補の印の字形がセルのクリップ内に残ることを確認する。 |
| 省略判定と描画の書体・文字列の一致 | [`CustomTableTextLayoutCache`](../../../BeMusicSeeker/Views/CustomTable/CustomTableTextLayoutCache.cs) | [`CustomTableTextLayoutCacheTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/CustomTable/CustomTableTextLayoutCacheTests.cs)、[`CustomTableTextLayoutCacheTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/CustomTable/CustomTableTextLayoutCacheTests.cs) |
| 主一覧・サマリーの初期化確認と所有イベント終端 | [`MainWindowColumnResetTerminal`](../../../BeMusicSeeker/Views/MainWindow/MainWindowFeatureTerminals.cs)、[`MainWindow`](../../../BeMusicSeeker/Views/MainWindow/MainWindow.cs) | [`MainWindowChartPresentationWpfTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowChartPresentationWpfTests.cs) の `MainColumnResetClickConfirmsThroughInjectedDialogAndResetsOnlyOnExplicitOk` が、主一覧の確認が構成の共通の窓口へ1件届くこと、明示的なOKのときだけ初期化すること、取消・表示の失敗では初期化しないこと、失敗の案内が所有する入口から1回だけ出ることを確認する。サマリーの初期化確認と、呼出し前の失敗の所有`catch`は静的配線点検に分担する。`await`の失敗の所有`catch`は、同テストの表示失敗の行が確認する。 |
| 履歴MD5列の既存設定互換・表示切替 | `CustomTableColumnSettings.Hash`、`CustomTableColumnFactory`、履歴列メニュー | `CustomTableColumnSettingsTests.PlayHistoryHashLayouts_SaveAndReloadWithoutChangingExistingChoices` はMD5/SHA/RAW/Titleの専用provider保存・新wrapper読戻し・補完後の実列、`EnsurePlayHistoryColumnDefaults_CompletesMissingLayoutsWithoutOverwritingExistingChoices` は旧設定のHash位置未設定だけを補うことを確認する。実列メニューとhash値・通常コピーの分担は[履歴の対応表](../playlist/play-history.md#実装とテストの対応)へ集約する。 |

## 関連資料

[一覧表示](table-view.md)、[外観](appearance.md)、[設定](../runtime/settings.md)。
