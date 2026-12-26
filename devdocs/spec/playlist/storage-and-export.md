# プレイリストの保存と更新

## 目的と適用範囲

プレイリストの正本、外部同期の取得と変更判定、手動編集、JSON出力、SQLバックアップと復元を定めます。LR2向けの出力は[LR2カスタムフォルダ出力](lr2-custom-folders.md)、beatoraja向けの出力は[BMT出力](bmt-export.md)で定め、DB保存の成否と区別します。

## 用語

[共通用語集](../glossary.md)に従います。この仕様では次の語も使います。

| 用語 | 意味 |
| --- | --- |
| P | [操作の競合ポリシー](../core/operation-concurrency-policy.md)が定める、プレイリストの正本と必要な管理出力の変更受付。Lはライブラリ側の変更受付。 |
| 項目 | 表に属する一件の譜面の記録（`playlist_entry` の一行と、そのアプリ内の表現）。 |
| 所属 | 項目が属するフォルダと、その中で項目を識別する所属キーの組。 |
| 項目版 | 項目の表示内容の更新を識別する世代番号。所属・解決キーへの依存とは分ける。 |
| 削除履歴 | `is_removed` が1の項目。生存する所属としては数えないが、行として保持する。 |
| 下書き | 保存前の編集内容。新規プレイリストの下書きは、保存するまで正本に含めない。 |
| 確定結果 | DB保存の成功後に、変更前後の値・所属・順序を変更不能な形で記録した結果記録。項目では `PlaylistEntryCommitReceipt`。 |

## 仕様

### 正本と識別

#### 保存する表

永続化の正本は本アプリの `playlist`、`playlist_entry`、`playlist_course` の三表です。共通の `app_schema=1` に含まれ、プレイリスト専用のスキーマ版は持ちません。LR2連携・スタンドアロンの両方で保存します。

| 表 | 主な列と意味 |
| --- | --- |
| `playlist` | `playlist_id`、`name`、`symbol`、`tag`、`page_url`、`header_url`、`data_url`、比較用の `header_sha256` と `data_sha256`、互換フォルダ名の `compat_prefix`、更新日時 `last_update` を保持する。 |
| `playlist` の表示・出力設定 | `output_dir`、`custom_folder_output_base_name`、`is_root_folder`、`ignore_folder_output`、`folder_order`、`folder_sort_key`、`folder_sort_ascending`、`is_external_sync`、`bmt_sort`、`is_bmt_output`。 |
| `playlist_entry` | 所属ID、`md5`、`sha256`、`title`、`artist`、`folder`、`level`、`url`、`url_diff`、`name_diff`、`org_md5` と、ローカル状態の `memo`、`adddate`、`is_removed`。 |
| `playlist_course` | `course_id`、所属ID、元の順序 `course_order`、正規化した `course_json`。 |

アプリ内の現在値・所属・明示順序は、管理主体の `BMSPlaylist`、`PlaylistAggregatePersistenceOwner`、`BMSTable` が所有します。DB保存が成功した後に、同じ項目の参照へ確定値を採用します。

#### 起動時の項目読込み

起動時は[型付きの生値読取り](../core/performance-and-scale.md#全件処理と局所処理)で項目を読み、読取り専用の最終集合を作ります。読込みのために保存値を書き換えません。

| 保存値 | 読込み結果 |
| --- | --- |
| REAL型の `level` | doubleのビット列を保つ。 |
| `adddate` | 1tickまで保つ。旧スキーマの `adddate TEXT` には通常の書込みもticksをTEXTで保存するため、固定形式のTEXT ticksを受理する。ticks以外の日付文字列を地域設定から推測しない。 |
| 所属IDがNULL・範囲外・REAL型・型不適合の行 | 除外する。削除履歴の行は保持する。 |
| 型が合わない `level` | null とする。 |
| 型が合わない真偽値 | false とする。 |
| 型が合わない追加日 | 項目を生成したときの既定日時を保つ。 |

#### 親MD5の遅延解決

親MD5（`org_md5`）の保存生値は、必要になるまで解決せずに保持します。公開の読取り（`Org_md5`）、複製・再読込み用の複製、JSON出力、BMT出力は、同じ一回の遅延解決を通して、同じ親の列と入力順を読みます。

- MD5あり・SHA-256のみの項目、親が0・1・複数件のいずれでも、既存の解析・正規化、空とnullの意味、外部形式を保ちます。
- JSONの `org_md5s` は全親の列、`org_md5` は先頭の親または空文字です。
- 読取りのために元DBを補正せず、起動時に全件を展開しません。

BMTの出力と、旧生成物の通常再生成は[BMTの形式とハッシュ](bmt-export.md#形式とハッシュ)に従います。

#### 項目集合の取込み

JSON解析、内蔵リコメンド・難度推定、DB読込みで完成した項目の集合は、共通の `BMSTable.entries` の設定処理で一度に取り込みます。外部JSONや旧DBの取込みでは、各フォルダの同じ所属キーから一件を採用し、外部JSONに同じ所属が複数ある場合は最初の行のコメントとURLを使います。取込みでは、項目の親、正規化、フォルダの派生状態、読込み状態、項目版を揃えます。

- 公開する所属の列は、構造を共有した読取り専用の列です。未変更の項目の参照と明示順序を保ちます。
- 項目自体は管理主体が更新します。変更不能な入力が必要な読取り側は、読取り区間の中で、必要な値と項目版を同時に捕捉します。
- 少数の追加・削除は対象だけを候補にし、全行の複製・退避・再取込みを行いません。
- MEMO・URL・levelだけの更新では、所持数を再集計しません。

#### 所持譜面の解決と所属キー

| 用途 | 使用する値 |
| --- | --- |
| 所持譜面の解決・集計、参照索引への登録 | MD5がなければSHA-256。MD5があって一致しない場合はSHA-256へ広げない。 |
| 表内の所属キー | 表・宛先フォルダごとに、空白だけでない最初の値をMD5、SHA-256、`lr2_bmsid`、titleの順で選ぶ。全て空なら空キー。ハッシュの設定・読込み時の正規化とOrdinal比較を維持する。 |

同じMD5ならSHA-256やtitleが違っても同じキーで、別フォルダなら別所属です。手動追加では判明した両ハッシュと、同じディレクトリの所持BMS・BMSONのMD5集合（`org_md5`）を保存します。外部同期では取得元の値を保存します。

#### 所持譜面の参照解決索引

所持譜面の参照解決索引はカタログの管理主体が所有し、候補の識別・ハッシュ・配置・候補順に依存します。

- 表示用の譜面の値は保持しません。候補の解決と、選んだ[所持項目の識別](../glossary.md)の現在値・カタログの世代番号を、共通の読取り区間で捕捉します。
- 無関係な内容の変更だけでは候補索引を再構築しません。取消と、ダイジェスト更新範囲の待機を維持します。
- 構築済みの索引へは変更事実を差分で適用し、未構築なら構築を起こしません。同じMD5の別配置と、捕捉済みの旧索引を保持します。

排他の境界は[データと索引](../core/data-and-indexes.md)に従います。

カタログが変わった後も、プレイリスト詳細は有効な項目を保持します。最後に一致していた配置が消えれば未所持にし、別の配置が残れば既存の代表選択で再解決します。サマリーの所持・未所持の集計も更新しますが、表の所属、総項目数の算定規則、同期STATUSは、カタログの変更だけでは変えません。表示の更新だけで、項目のDB値や出力ファイルを変更しません。詳細とサマリーの採用・再利用は[一覧表示](../ui/table-view.md)に従います。

#### ヘッダーの一括保存

現行参照の集合は保存要求ごとに一度だけ作ります。`requireCurrentTarget=true` で一件でも退役参照があれば、全件失効も含めDB変更前に失敗します。`false` なら現行参照だけを保存します。空入力は無作用です。受付時の全対象検証は[プロパティと一括編集](../ui/playlist-properties.md)に従います。

#### コース

コースはヘッダーに由来します。入れ子の配列もコースオブジェクトへ平坦化します。コース専用のハッシュは保存せず、ヘッダーハッシュで更新を判定します。DB内部でのコースの改ざん検出は目的にしません。

#### 数値の所属・順序

JSONの数値が有限のdoubleに収まらない場合や、既存DBのLEVELが非有限値の場合は、明細と所属名を保持してLEVELだけを未設定として読みます。

JSONの数値の `level_order` / `folder_order` と、データの数値の `level` / `folder` を所属・順序の文字列にするときは、Invariantの書式を使います。受理済みのJSONの基本型の範囲、文字列・装飾名・null、互換接頭辞の扱いは維持し、文字列を一律にJSON表記へ変換しません。数値levelから作るLR2のLEVEL分類は[LR2の出力種類](lr2-custom-folders.md#出力除外と種類)に従います。

#### LR2の出力先を変える保存

LR2の管理出力先を変える保存では、[出力配置条件](lr2-custom-folders.md#出力先と事前検査)に従い、新規・配置変更の表が他表と重なる場合だけ副作用前に拒否します。他表同士の既存衝突では該当表の出力・移行・整理・ROOT登録変更を凍結し、正本の保存や出力先の自動修正は行いません。

配置を変えない項目の追加・削除ではDBを先に確定します。衝突によるLR2出力停止は診断ログにだけ残し、編集済みのDB・モデルを保ちます。警告の対象は上記の出力配置条件に従います。出力以外の付随処理の失敗は確定後の失敗として通知します。

### 保存済みヘッダーの配送

DB保存の成功と現在値の採用を行う同じ保護区間で、次の値を小さな変更不能なヘッダーとして、既存の確定結果へ捕捉します。

- 表の参照とID
- 名前、記号、互換接頭辞、出力先、更新日時、URL
- 同期・ルート・BMTの各フラグ、順序、出力基点名

件数、STATUS、設定、全項目は載せません。ヘッダーだけの変更では、項目版と更新日時を保ちます。無変更、拒否、DB保存前の失敗では、存在しない変更を登録しません。

保護を解放後、同じまとまりの生存表ごとに最後のヘッダーだけを配送します。退役参照は同じIDの新しい表へ転用しません。ヘッダーだけの変更では詳細の再構築・再集計をせず、非表示を含む対象行とその絞込み・整列位置だけを更新します。初回構築・再表示も同じ投影です。

プロパティ、行内編集、一括属性、BMT順、項目更新、既存表への取込みでこの配送を共有し、必要な出力・表示の終端まで同じ操作権限で待ちます。一覧集計を始めた場合は、その採用・取消・後発の独立要求による不採用が終端です。後発の表示はその要求が担い、先行操作は待ちません。

- DB保存の後に出力が失敗しても表示を試み、元の失敗を保持します。
- 設定による表示名は公開済みの設定を使います。DB保存の後、設定の公開前に失敗しても、その時点の確定値を配送します。
- 前の操作の表示失敗を、次の操作へ持ち越しません。

### プロパティのURL

Page・Header・Dataは、nullによる明示的な解除を受理します。非nullの指定は次の値だけを受理します。

| URL | 受理する非nullの値 |
| --- | --- |
| Page | 有効な絶対URI |
| Header・Data | 有効な絶対URIまたは相対URI |

同期OFFでは、URLの未設定と、Header・Dataの片方だけの指定も許容します。不正な非nullの入力を、未設定や旧値へ置き換えて保存しません。画面での空欄・変換失敗と訂正・取消は[プロパティ画面](../ui/playlist-properties.md#単一プレイリストの編集)に従います。

外部同期のONは、優先取得元 `Page ?? Header` が絶対URIなら受理します。Pageだけ、絶対Headerだけ、絶対Pageと相対Header、ローカルURIも対象です。ONの操作は候補だけを変え、通信と保存はOKまで行いません。

OKで保存するとき、次のいずれかがあれば、既存の取得処理を一回だけ実行します。

- 保存済みのOFFからONへの変更
- 実効取得元の変更
- 保存済みのHeader・Dataを、今回の保存で新たに空欄にしたこと

非空のDataの変更、Pageに隠れた非空のHeaderの変更、同値の保存、取得失敗後の同値の再保存では取得しません。

取得が保存済みの空欄のURIを補完した場合もヘッダーを保存し、現在の表へ採用します。本文・項目が変わらなければ、本文ハッシュ・更新日時・項目の保存を変えません。Dataまで読めた完成した表だけを採用し、途中で失敗した場合は、確定した設定と旧項目を保持します。

### 互換フォルダ名

新規取得と明示的な外部データの初期化では、次の順で互換接頭辞を決めます。レベル値が数字か記号かでは決めません。

1. ヘッダーに `compat_prefix` があれば、空文字やCP932の範囲外の文字を含む場合も、その値を保存します。
2. なければ `tag`、次に `symbol` を候補とし、選んだ値をCP932で厳密に表せる場合だけ採用します。
3. 表せない場合は、文字を削ったり次の候補へ切り替えたりせず `LEVEL ` とします。候補がない場合も同じです。

明示的な接頭辞がないヘッダーの `folder_order` は、読込み済みのフォルダ名と一致する値をそのまま保持し、それ以外を互換レベル名として接頭辞付きへ変換します。保存時は接頭辞をヘッダーへ明記します。通常の外部同期では、取得元の明示値よりDBに保存済みの接頭辞を優先し、推定し直しません。

接頭辞の変更は、各フォルダ名の先頭にある旧接頭辞だけを除いて、新しい接頭辞を付けます。旧接頭辞がなければ元の名前全体へ付けます。既に新しい接頭辞で始まる名前も特別に扱いません。変換途中ではなく最終名の重複を検証し、重複すれば既存の構成を保持して失敗とします。

接頭辞の変更で項目のフォルダ名が変わる場合は、同じ保存単位で保存し、詳細表示の版を進めます。ツリー、FOLDER列、選択中のフォルダキーを同じ対応で更新します。接頭辞だけの変更では外部表を再取得しません。

### 既存DBの正規化

不足する `bmt_sort`、`is_bmt_output`、`custom_folder_output_base_name` は列の追加で補い、専用の表の再構築を行いません。

| 列 | 既存値の正規化 | 新規表の値 |
| --- | --- | --- |
| `custom_folder_output_base_name` | NULLは既定の通常出力先。 | NULL |
| `is_bmt_output` | NULLはtrue。 | true |
| `bmt_sort` | 既存の有効値を優先し、名前・IDで同順位を解消して、1始まりの一意な順序へ揃える。 | 最大の順序+1 |

通常の外部更新では、この3設定を保持します。出力除外ビットの既存値は維持し、新しく増えた種類まで除外するようには拡張しません。

### 外部取得と公開の境界

#### 取得元と相対参照

取得操作で受け付けるURIと、保存済みの表の外部同期元は別の契約です。取得操作は各転送でHTTP(S)だけを許可します。保存済みの外部同期元では、相対・ローカル・ドライブ・`file:`・UNCを維持し、HTTP専用の検証を流用しません。

ページ・ヘッダーJSON・データJSONは各一回取得します。HTMLの復号、DOM構築と `base` は[共有ページの規則](downloads.md#url正規化と共有ページ)に従い、解析中の通信・スクリプト実行は行いません。末尾にコメントや不完全なタグがあっても、DOM上の `meta[name=bmstable]` の `content` からヘッダーを参照します。

[転送後の相対参照](downloads.md#外部表の転送と相対参照)と次回の同期元は区別します。元の指定を一時的な転送先へ置き換えません。

| 入力 | 次回の同期元として保持する値 |
| --- | --- |
| HTML | 元の `Page_url`。HTMLにある生の相対ヘッダーを元ページで解決した先が、転送や `base` を適用した実際のヘッダー要求先と異なる場合だけ、既存の `Header_url` に実際のヘッダー要求先を保存する。 |
| ヘッダーJSONの直接指定 | 元の `Header_url`。 |

完成する表の `GetAbsoluteDataUrl()` が実際の最終データURIと異なる場合だけ、既存の `Data_url` にその実URIを保存してから項目を読み込みます。同じ参照なら、通常の生の相対表現を保持します。

- 返却する表、登録保存、DB再読込みと公開のデータ基準で、項目の本体・差分URLの意味を揃えます。最終URIを永続化する列を追加せず、本文ハッシュにも混ぜません。
- 参照が同じかどうかは `Uri.Equals` で判定します。HTTPのパス・クエリの有意な大小文字を保ち、フラグメントだけの差を変更として扱いません。
- 保存済みの同期元のfile・ドライブ・UNCの解決の意味も維持します。

#### 取得と画面反映の実行境界

取得・解析はUIスレッド外で行い、表集合の書込みロックは重複確認・採番・出力先算出などの短い変更に限ります。DB保存はその外で行い、[DB保存と画面反映の完了](#db保存と画面反映の完了)まで待ちます。受付・継続・必要出力・公開・後片付けは[競合ポリシー](../core/operation-concurrency-policy.md#プレイリストと必要出力)に従います。

#### URL指定の複数行取込み

URL指定の複数行の取込みは、取得を既存の上限内で並列化し、登録をまとめて行います。既存の名前、または同じ要求の中で先に予約した名前と重複する表は、改名せずに省略し、完了時に件数と名前を通知します。ライブラリ参照、サマリー、URL補完は、登録済みの集合へ一括で反映します。進捗には、取得の後の登録・参照・完了処理も含めます。

#### 出力名が空になる表の登録

通常のURL・JSON取込みでは、候補準備から単表・一括登録まで、実際のDB窓口から捕捉した動作モード（`OperationModeLR2DB`）で判定します。

- LR2連携では空の出力名を持つ表だけを失敗として除外し、有効な表は登録・必要出力を続けます。配置検査は[LR2出力](lr2-custom-folders.md#出力先と事前検査)に従います。
- スタンドアロンでは `한글` のようなUnicodeの実名とASCIIの `tag` からCP932用の `Output_dir` が空になっても登録・保存・再読込みを許可します。翻字・仮名・強制改名をせず、実名・タグ・項目行・JSONの意味値を保ちます。

URL・名前の重複判定と必要なBMT出力は変えません。

#### 取得失敗とSTATUS

全体同期、手動再取得、起動後の同期では、未採用の外部表の通信、ローカル同期元の読取り、解析の失敗を、取得境界での対象の失敗として扱います。

- 原因の許可リストを続行の条件にしません。未分類の通常の失敗も、既存の「その他のエラー」として残します。
- 詳細はログに記録し、失敗した表の既存データを保持します。取得できた他の表の確定を妨げません。
- 処理済みの取得失敗を、親が操作全体の例外へ再集約・再送出しません。全対象に失敗した場合も、完了通知を全件成功にはしません。

表ヘッダー・データのJSON形式の失敗だけを、対応する解析例外へ変換します。内部故障・資源不足を入力不良へ包装しません。任意の順序・ハッシュ・URL・親ハッシュの項目で従来許容していた不正値の省略は、その入力変換だけを囲む境界に残します。項目集合・フォルダ状態の必要な反映や、購読先の故障は解析失敗へ変換しません。

`last_update` と `adddate` は[JSON日時の読取り](#json日時の読取り)に従います。通常の新規登録では読めた時刻を1tickまで保存し、再同期では既存項目のローカル追加日を保持します。既存DBの誤った年を推測して補正しません。

STATUSは404、403、その他のHTTPエラー、通信失敗、ヘッダー未検出、ヘッダー形式不正、データ形式不正、URL不正を区別します。ローカルの読取り失敗は「その他のエラー」を使います。

同期STATUSは、分類・確認日時・取得元・失敗時の診断を事実として保持し、状態名と詳細の文言、整列順、失敗判定は、読取りのたびにその事実から作ります（`PlaylistSyncRuntimeStatus`）。

- 表示言語を変えると、同じ状態のまま、現在の資源（追加辞書を含む）の語に更新されます。詳細の先頭行は現在の状態名で、残りの日時・取得元・診断は変わりません。
- 詳細の日時は、保存値と時刻帯を変えず、Gregorianの `yyyy-MM-dd HH:mm:ss` で表示します。詳細は元例外の全階層を保持しません。
- サマリーの行は、状態の事実と、項目が読込み済みかどうかを保持し、STATUSとツールチップを現在の言語で作ります。項目が未読込みの行は、状態があれば現在の言語の区切り書式で読込み中の案内を付け、状態がなければ案内だけを示します。

この取得失敗の扱いを、DBの読込み・保存、必要な参照公開、出力、内蔵リコメンドの失敗へ流用しません。操作の取消しと、通信の期限切れも区別します。

- 単表のプロパティ保存では、再取得に失敗しても属性の保存と必要出力を進め、保存済みの編集値を採用してから同期の未完了を通知し、ダイアログを開いたままにします。一般の同期操作が処理済みの取得失敗を再送出しないことを、この未完了の結果を消す理由にしません。
- 元例外と取得元URLは取得境界で診断し、通常の取得失敗を再取得の対象境界で重複して記録しません。ワークスペースの診断コールバックが失敗しても、実処理の失敗一覧へ加えません。

自動選択の一括同期でおすすめ表のスコアが未設定の場合だけは、その表を見送り操作全体の集約失敗から除きます。STATUSの詳細と診断、名指し操作の扱いは[内蔵リコメンド](local-recommendations.md#選択スコアと方針)に従います。

#### DB保存と画面反映の完了

DB保存後、接続と表・集合・UIのロックを解放してからUIスケジューラーでの追加・置換完了を待ちます。予約の受付だけでは成功とせず、独自の時間切れや旧表示のままで成功を推定しません。

| 失敗の時点 | 結果 |
| --- | --- |
| 置換前の受付拒否・取消・中断・例外 | 現在の公開状態へ、既存のDB再整合を試みる。その失敗も結果へ残す。 |
| コレクションへの代入後の購読通知の例外 | 実際に採用された新しい参照を維持し、失敗を返す。 |
| 必要なLR2・BMT出力と参照公開 | 保存済みの事実を使って行う。公開の失敗で、実施済みのDBや出力を消さない。 |

外部再取得は、対象別の確定参照・変更・失敗と、取消や一括出力など操作全体の失敗を一つの結果で返します。後続処理や別の表で失敗しても、確定済みの参照・DBと成功結果を保ちます。呼出し元は確定参照を採用してから失敗を通知します。

| 時点 | 反映・報告 |
| --- | --- |
| 対象ごとの保存・必須参照反映後 | 手動再取得・任意の外部同期・表再読込み後の外部同期とも、最終結果と同じ対象結果を通知。他表を待たずサマリーの参照・更新日時・STATUSと選択中の詳細参照を更新する。 |
| 変更なし／通常の取得失敗 | 変更なしでは保存がなくても現行参照を返す。取得失敗では旧参照・DB・更新日時を保持してSTATUSだけ更新する。 |
| 全件の終端 | 重い詳細再構築を一度だけ要求し、採用済みの参照・STATUS・診断は再採用しない。後続のBMTなどの出力失敗は対象別の成功を変えず、操作全体の失敗とする。 |

対象ごとの通知ではBusyを解除せず、全件の取得・保存・必要なLR2・BMT出力の実終端まで受理した処理とPを保持します。プロパティ保存では保存サービスが取得済みの変更から必要出力を一度行います。[操作通知](../ui/dialogs.md#プレイリスト側の操作通知)はP解放後にまとめて依頼し、表示完了は待ちません。

| 区分 | 失敗時 |
| --- | --- |
| 必須の採用・結果記録の取得・セッションの寿命・参照や索引、詳細の公開 | ワークスペース内で集約し、全件終了後に元の対象・出力・取消の原因と合わせて返す。次の操作対象の詳細反映を求める `PlaylistDetailReloadRefreshRequested` も必須。 |
| モデルの任意の結果コールバック | 呼出し時の例外をその場で診断し、対象の結果は変えない。 |
| 画面の進捗・実行開始・参照反映・完了の表示イベント | 購読先ごとに診断し、残りの通知を続ける。進捗の所有と実際の参照反映は別に維持する。 |
| 手動再同期・任意の外部同期の結果記録の表示 | 共通の境界で元原因と操作経路を局所診断し、出力・取消・完了の成否には含めない。 |

表示失敗で同期を自動再実行しません。次の明示要求では新しい取得内容を通常どおり保存・公開・出力します。

内蔵難度推定表・リコメンドの入力と計算は[専用仕様](local-recommendations.md)に従い、生成結果を同じ登録・再読込みの統合へ渡します。

### 更新検知と更新日時

ヘッダーハッシュは、`compat_prefix` を除き、明示的な接頭辞付きの `folder_order` を比較用に正規化して計算します。`tag`、`course`、`level_order`、`symbol` などは含めます。データハッシュは、取得したデータJSON全体が対象です。

| 変化 | DB保存 | `last_update` |
| --- | --- | --- |
| 既知のヘッダーハッシュから別の値へ変化 | ヘッダーとコース。項目行は保存し直さない。 | 更新する。 |
| ヘッダーハッシュの初期化、または一致する旧形式からの変換 | ヘッダーとコース。 | 更新しない。 |
| 既知のデータハッシュから別の値へ変化 | ヘッダー・コース・項目行。 | 更新する。 |
| データハッシュの初期化 | ヘッダー・コース・項目行。 | 更新しない。 |
| 表示名 `name` または取得元名 `org_name` だけが変化 | ヘッダーとコース。項目行は保存し直さない。 | 更新しない。 |
| 本文ハッシュが同じで、解決済みのデータ参照だけが変化 | ヘッダーとコース。項目が空、または全項目が絶対URLでも保存し、URIの差だけを項目行の保存の原因にしない。 | 更新しない。 |
| 項目行の内容比較だけで差分を検出 | 一致する行のローカル状態を引き継いで、項目行を保存する。 | 更新しない。 |

いずれもBMT再出力の対象です。内容比較は、ハッシュが未初期化・古い状態でも項目の差分を反映するためのもので、更新日時の独立した根拠にはしません。外部表の初回登録では、取得元の日時があればそれを使い、なければ登録時刻を使います。空のローカル表は作成時刻を初期値とし、通常の保存でDBへ反映します。

解決済みのデータ参照が同じなら、生の相対・絶対表記や無関係なページ・ヘッダーの差だけで保存とBMTの対象を増やしません。参照だけの保存は `Updated=false`、`StatePersisted=true` の新しい確定表として、確定結果と新旧の参照差で公開します。

- 同期元、ID、手動の名前・記号、出力設定、ハッシュ、メモ・追加日時は保持します。相対URLの解決先が変われば行内容の比較で必要な行を保存します。実データ参照を含む入力指紋と省略条件は[BMTの管理台帳](bmt-export.md#管理台帳と未変更判定)に従います。
- 内蔵の難度推定表・推薦表のハッシュと実力通知は[内蔵リコメンド](local-recommendations.md#uriui取消と保存)に従います。翻訳名 `org_name` は生成ヘッダーに保存して公開しますが、`symbol` や並び順を含む比較用のヘッダーハッシュからは除きます。言語変更だけなら `last_update` は進めません。BMT再生成の要否は `name` も比較する管理台帳の未変更判定に従います。旧ハッシュと初回だけ食い違った場合の日時更新は許容します。
- 内蔵表は未修飾のヘッダー・データハッシュ確定後、未公開の完成した所属と明示順に保存済みの互換接頭辞を一度適用します。推薦内容が変わっても旧所属は残さず、接頭辞は保ちます。BMTは接頭辞を外した名前と既存のタグ・互換レベルで出力します。次の通常再読込みで入力・設定が同じなら不要な保存・BMT再生成を省きます。

フォルダの作成・改名、項目の追加・削除など構成の手動編集では、更新日時を編集時刻へ更新します。名前、記号、URL、出力先、整列・順序、接頭辞だけの保存では更新しません。接頭辞に伴う表示名の変換も、項目の所属の変更ではありません。

### 手動編集と失敗

#### フォルダ名と所属

正規の「フォルダ名なし」は、空文字の一つの所属です。保存済みの通常のフォルダ名は、前後の空白を含めてOrdinalで比較する所属キーとして扱います。`A` と ` A `、空文字と非空の空白名は別の所属で、表のルートを示すnullとも区別します。

DB読込み、復元、JSON・BMTの取込み、外部同期、出力、並べ替え、再選択、詳細の要求、既存ノードへの追加・移動・コピーは原値を使います。旧版の空白名の一括移行・統合やTrimは行いません。

名前付きの空フォルダかどうかは、削除履歴を除いた有効な所属で判定します。最後の項目の削除・移動後も、既存のダミー表現を残します。読込み、改名、空フォルダ同士の統合も同じ条件に揃えます。空文字は名前なし、受理済みの空白名は名前付きとして区別します。

ツリーの名前なしの案内（リソース `No_folder_name` の語を丸括弧で囲んだ表示）は表示だけの解決です。表示言語の変更に、同じノード・同じ部品のまま追従します。保存名、空白名、特殊ノードの `[NO SONG]` は変えず、保存・再読込み・再検索を起こしません。

#### 改名の入力

新しい手動の改名入力だけは、空欄・空白だけの入力を空文字へ揃えます。

1. 取消、または入力原文と保存キーのOrdinalでの一致を先に判定します。
2. 正規化した後も同じキーなら、保存・所属・順序・選択を変えません。旧版の空白名を無変更で確定・取消した場合は原値を保ちます。
3. 空欄や別の空白列への明示的な変更では、名前なしへ移します。非空白文字を含む入力は前後の空白も保持し、異なる場合だけ、同じ確定名を保存・選択・詳細表示へ渡します。

表示と編集の原値は[見出し編集](../ui/table-view.md#プレイリストツリーのフォルダ名編集)に従います。

名前なしへの改名・削除は既存の空文字の所属へ統合します。同じ所属キーの生存行があればコメントを含む既存値を優先します。空の通常フォルダを名前なしにしても空ノード・ダミーを作らず、最後の項目の移動・削除後もノードを残しません。空白名の所属は空文字の所属に数えません。

プロパティの自動判定、削除・名前なしへの改名、BMTの入力指紋 `folderOrder` は次の規則を共有します。

| 保存した順序 | 整列 | 削除・名前なしへの改名 |
| --- | --- | --- |
| 空の順序、空文字だけの順序（旧版の `[""]` を含む） | 自動 | 明示順を作らず、保存済みの空文字だけの順序も変更しない。 |
| `["", "A"]` など空文字以外を含む順序 | 手動 | 名前なしの指定位置を優先し、未指定なら先頭。 |

非表示になった名前なしの明示順は再出現時に利用できます。読込みや別項目の保存（プロパティ・概要のセル編集）だけでは並べ替えや明示順を書き換えず、表示順も固定しません。通常の名前への改名は元の順序を保ち、保存済みの非空の空白名も通常の所属として明示順・並べ替え・空フォルダを維持します。

#### 選択の追従

選択中の通常フォルダを改名した場合は、確定した名前の対応へ選択を移します。接頭辞の変更でも同じ対応を使い、別のフォルダと特殊ノードNO SONGの選択を保ちます。フォルダの削除では、内容の移動先の名前なしフォルダを選び、そのノードが残らない場合は表本体を選びます。

更新後に利用者が新しく明示的に選んだ項目には、旧構成の改名の対応を再適用しません。ツリー、ワークスペース、詳細の集合を一致させ、構造の置換による親の選択を、明示的な選択と混同しません。

#### 構成の公開と編集の確定

フォルダの作成・改名・削除、項目削除、ドロップは各一編集です。[競合ポリシー](../core/operation-concurrency-policy.md#プレイリストと必要出力)で受付と下書きの現行性を検査します。サマリーの一括変更も同じ確定境界を使います。

| 時点 | 変更と保証 |
| --- | --- |
| DB確定前 | 書込み区間で対象フォルダの行と移動先の衝突候補だけを準備。表・項目の参照、所属、順序、更新日時、項目版を変えず、準備中のプロパティ変更も通知しない。失敗時は索引・検索候補・整列・表示の更新、ダイアログ終了へ進まない。 |
| DB確定後 | 項目・ヘッダー・順序・版・確定結果を揃え、確定差分の表示、成功通知、`afterApply` へ進む。購読先の実行前に集合・表・DBのロックを解放し、同じ処理で必要な出力・公開を直接待つ。 |
| 確定後の出力・公開・通知失敗 | 保存済みの表・表示を戻さず同じ結果を配送し、現在の参照と表示を確定値に揃える。LR2・BMTの対象と元原因を警告・エラーに残し、BMT生成・削除・台帳・Table URL反映の失敗も元操作の部分失敗として返す。 |

フォルダノード、通常名の並び、明示順は書込み区間で完成した変更不能な入力として公開します。捕捉済みの旧入力は変更せず、読取り・選択受付・要求の複製では再構築・列の複製をしません。MEMO・URL・levelなど構成に依存しない編集も同じ入力を使います。

- 少数の変更では全項目の退避・再取込み、全表やDBの全置換、無条件の再読込み、永続的な取消履歴・再試行は使いません。追加・削除では旧新キーに関わるDB候補だけを同じトランザクションで取得・差替えし、DBのNULLと現在値の正規化、対象外の重複・削除履歴、空フォルダのダミー、未変更行の参照・順序を保ちます。
- 複数表の削除を含む受理済みのまとまりは一つのトランザクションで確定します。途中で失敗すれば全表の旧所属・日時・版とDBを保ちます。
- プロパティ保存・外部属性の一括初期化は編集属性だけを指定した変更不能な `PlaylistHeaderEdit` を `CommitPlaylistHeaderEdits` に渡します。接頭辞・明示順・対象項目のフォルダは書込み区間の現在値から準備し、古い複製で非編集属性を戻しません。接頭辞だけでは日時を変えず外部再取得もしません。
- 必要な索引・現行参照の公開と任意通知を区別します。プロパティ保存の進捗や事後通知の失敗は、保存失敗や次回の未完了出力にしません。必要出力の継続へ渡すのは保存値と未完了の事実だけで、次の明示保存に過去の例外を加えません。

#### 局所候補の照合キー

局所候補の取得は、非一意の候補索引 `playlist_entry_idx_candidate(playlist_id, md5 COLLATE NOCASE, sha256 COLLATE NOCASE, folder, lr2_bmsid, title, is_removed)` を使います。索引は[SQLiteの互換範囲](../core/data-and-indexes.md#sqliteの互換範囲)に従って列と `COLLATE` だけで定義し、次の正規化は局所候補のSQLの側で行います。起動時の読込み、生存項目だけの読込み、局所候補のSQL、LR2カスタムフォルダ生成のSQLは、次の照合と生存判定を揃えます。

| 値 | 照合 |
| --- | --- |
| ハッシュ | NULL・空・Unicodeの空白だけの値は同じ空キー。非空の値は前後を削らず、ASCIIの大小文字だけを同一視する。従来受理している最終LF付きのハッシュは、LFを保持した別のキー。 |
| folder | NULLと空は同値。それ以外は大小文字・前後の空白も区別する完全一致。 |
| title | NULLと空は、既存の項目の識別で同値。通常の読込みがNULLを空として読む場合も、起動時の生値読取りがNULLを保持する場合も、同じ対象を保存・削除する。それ以外は完全一致。 |
| `lr2_bmsid` | NULLと空も区別する完全一致。 |
| `is_removed` | NULLと0は同じ生存候補。1の削除履歴とは分ける。 |

旧版のMEMO編集では、外部表から登録した行と、所持譜面のタイトルで保存した行が同じフォルダ・MD5に併存する場合があります。表示される生存行の更新・削除では、その元の所属を表・フォルダ・MD5・生存状態で特定します。新しい追加・ハッシュ補完先の候補は従来どおり全キーで照合し、別所属と削除履歴を保持します。

局所候補は表の行を読まず候補索引だけで決めます。空キーの各表現を単純なSELECTに分け、`UNION ALL` で結合します。

| ハッシュ | 索引で絞る範囲と残る照合 |
| --- | --- |
| MD5が非空 | MD5の一点。表示元はフォルダと生存状態、書込み候補はSHA-256以降の列も照合。 |
| MD5がNULLまたは空、SHA-256が非空 | MD5の形ごとにSHA-256の一点。後続の列は少数の該当行だけを照合。 |
| 両方がNULLまたは空 | folder・`lr2_bmsid`・title・`is_removed` まで索引で絞る。同値になるNULLと値は別々に探索。 |
| 空白文字で始まる空キー | ハッシュ列の範囲を絞り、空白だけかどうかと後続の列を照合。 |

処理量は背景の行数ではなく、絞った範囲の行数に比例します。同じ表に同じSHA-256や空白始まりのハッシュが多数あれば、その範囲は全て照合します。次の制約を許容します。

- 両ハッシュが空キーの項目は通常少数のため、一件の探索で形の組合せに応じ最大62個のSELECTを `UNION ALL` で結合します。
- アプリが書き込まないBLOB型の空キーは空キーと同値に扱いません。

スキーマ準備では同名で定義が異なる索引（式の候補索引を含む）だけを作り直します。全表を保存しない再出力でもNULLを含む保存値をLEVEL・ADDDATE順に使い、NULLの一括書換えやUNIQUE条件の変更は行いません。

#### 削除履歴と明示的な追加

明示的な追加・移動・コピーでは、宛先の同じ所属キーについて、削除履歴と生存する重複を区別します。

- 削除履歴は今回の入力で置き換え、生存する所属を一件だけ成立させます。
- 生存する重複先がある場合は、その既存値を優先し、同じ所属キーの削除履歴を併存させません。
- 履歴の削除には、入力のtitle・SHA-256ではなく、履歴自身の保存値を使います。同じハッシュの別フォルダ・別ハッシュの無関係な履歴は保持します。

追加元によって、引き継ぐ値は次のように異なります。

| 追加元 | 値 |
| --- | --- |
| 所持一覧から同じ所属への再追加 | 通常の新規追加の既定MEMOと今回の追加時刻を使う。履歴のMEMO・追加日時を復帰しない。 |
| 現行のプレイリスト詳細からの移動・コピー | 現在の元行のMEMO・コメント・永続URL1/2・`name_diff`・level・追加日時を保持する。 |
| 同じフォルダへの詳細の再ドロップ | 所属・値・追加日時を変更しない。 |

移動元の削除と、宛先の履歴の置換・所属の成立は、既存の一つのトランザクションで確定し、一回の局所変更の配送へ渡します。DB保存前の失敗では、両側のDB・現在参照・値・日時・版・通知を保持します。DB保存後の必要出力・通知の失敗では、確定済みの事実を戻しません。受理したTaskとPは、必要出力・後片付けの終端まで保持し、通知は解放後に待たずに依頼します。

#### 新規プレイリストの初回保存

新規の下書きの初回保存は、登録前に旧出力配置がないことを捕捉し、DBへ一度登録したIDで、必要なLR2の初回出力、ROOTの検索ルートのディスク保存、BMT、表示を完了します。空の名前から求めた共通の基点を、旧出力先として移行しません。

出力や検索ルートの保存の失敗後は、登録済みのIDと未完了の部分を保持し、同じ画面の明示的な再保存で、捕捉済みの配置を使って継続します。既存の配置からの移行では、旧出力先の整理を行います。

#### 操作後の任意表示

共有の操作結果記録を使う次の操作では、操作後の任意表示だけを局所で診断します。フォルダの作成・改名、項目の削除、サマリーの一括変更、外部プロパティの初期化、手動再取得、任意の外部同期、JSON出力、設定の非同期処理とバックアップです。

- 表示先や診断先の故障を、保存・出力の結果へ加えず、例外履歴や次の保存の原因として保持しません。
- 結果記録の取得とセッションの実際の寿命、必要な参照・索引・確認、進捗の所有状態は維持し、表示先の故障とは区別します。
- 受理したTaskと、各入口が所有するセッション・操作権限・受付の既存の解放順を保ち、必要な後片付けを終端まで待ち、通知は受付の解放後に待たずに依頼します。
- 表示役（`PlaylistOperationNoticePresenter`）は結果記録の各要素を、見出しと重要度ごとに一件へまとめて窓口へ依頼し、空の結果記録では依頼しません。

#### 詳細セルの保存

再同期の後の古い詳細行からの保存は、[競合ポリシー](../core/operation-concurrency-policy.md#プレイリストと必要出力)のとおり拒否し、最新の行を選んで再操作するよう通知します。

詳細セルの保存は、正本の現行項目に限ります。

- セル編集は[一覧の共通基準](../ui/table-view.md#行のドラッグと編集)に従い、必要な表示と編集の後片付けまで受付を保持します。既存の単一の配送と実際の適用Taskを使い、確定結果ごとの完了管理や、構築候補の後継への完了の引継ぎは設けません。
- 現在表示の編集列は、正規化・補完後の確定値へ局所的に反映し、後からの参照投影で旧値へ戻しません。参照待ちの元の投影を採用するときは、その対象の現在の項目値を照合して、確定した編集属性を保ちます。全確定結果の完全な投影や、後発の構築の採用を、セル保存の完了条件にしません。
- 所持譜面によるハッシュ補完を含めて同じ項目を一意に保存し、BMSONの両ハッシュ・`Org_md5` を保ちます。MD5のない項目を編集するとき、同じフォルダ内で別の生存項目が所持譜面のMD5を使っている場合は、元の所属キーのまま編集値を保存します。levelの変更に必要なLR2出力も、同じ受理操作で反映します。

URLとlevelの入力は次のとおりです。

| 表・欄 | 規則 |
| --- | --- |
| ローカル表の本体・差分URL | 保存時に有効なURLをDBの原値として保存（材料化）し、更新日時を表のヘッダーと一致させる。単一属性の保存は書込み区間の中の最新値を基にし、URL補完後に古い表示行からmemoを保存しても、非編集のURLを戻さない。memoの保存では補完を材料化しない。 |
| ローカル表のURL1/URL2の空欄 | 空文字または空白だけの入力で未設定へ解除し、その欄の実行時の補完も解除する。保存直後や別属性の保存で旧補完を復活させない。他方のURLは有効な補完を材料化し、補完がなければ保存値を保持する。解除後に明示した別のURL補完は通常どおり適用でき、補完を恒久的に禁止する状態は保存しない。 |
| 非空の無効な絶対URI | 画面の受付と保存候補の双方で拒否する。 |
| 外部同期表のURL | 補完URLは派生値のまま保持し、既存のURL編集の制限を維持する。 |
| ローカル表の `ENTRY LEVEL` | 表示・F2の初期値・コピーにInvariantの往復精度の表現を使う。確定は `NumberStyles.Float` 相当の数値全体（固定のドット、小数・符号・指数・前後空白）で有限の値だけを受理し、空文字・空白だけはnull、取消は旧値を保持する。装飾、部分的な数値、カンマ小数・桁区切り、NaN・Infinity・桁あふれによる非有限値は保存前に拒否し、固定の書式を既存の通知から表示する。モデルの確定入口も同じ判定を使い、確定表示へ未保存の文字列を残さない。 |
| 外部JSONの `level` | 別の文法。JSONの数値は値を直接取得し、文字列は既存の一数値の抽出だけをInvariantで読む。`org_level` の優先、明示的なnull、元のfolder・装飾ラベルを保持する。 |

所持行の保存levelがnullの場合に、譜面のlevelを代わりに表示する既存の規則も維持します。

詳細セルは、DB確定から、必要なLR2・BMT出力と結果記録のセッションの終端までを、一つの確定後の境界として扱います。

| 時点・失敗 | 扱い |
| --- | --- |
| DB確定前 | 下書きは、生存する元の表、同じ項目の参照、属性名、入力値として渡す。書込み区間の中の現在値から候補を作り、DB確定まで現在の項目・ヘッダー・版を変更しない。失敗では旧正本を保持する。 |
| DB確定 | 必要な値、更新日時、項目版、変更不能な `PlaylistEntryCommitReceipt` を同じ書込み区間で揃え、配送キューへ登録する。 |
| 確定後の設定捕捉・準備・書込みの失敗、終了によるBMTの取消、結果記録の取得・セッションの実際の寿命の失敗 | 確定後の失敗の分類で、元例外・取消を保持する。登録済みの差分は取り消さない。先行するDB・出力の失敗を、二次的な結果記録・セッションの失敗で置き換えず、二次原因は局所で診断する。 |
| 任意の結果記録の表示とその診断だけの失敗 | 保存の成功を失敗へ変えず、実際の出力失敗や取消へ合成しない。 |

短い書込み保護の解放後に、既存の経路で差分を配送し、現在の表示へ必要な確定値を反映します。表示用の複製同士の手動の同期や、正本の巻戻しは行いません。

受理した処理と受付は、保存・必要出力の実終端まで保持します。編集セッションを必ず片付け、通知は受付解放後に依頼し、表示完了は待ちません。

- 後片付けとP解放を含む外側の処理が終わるまで、同じワークスペースで次の詳細編集の開始だけを拒否します。整列延期は保存終了まで延ばさず、表示元の交換で拒否を解除しません。
- 同値保存、取消、保存先の提供元の同期失敗、表示失敗も含め終端で拒否を解除し、次の明示編集は新しい保存として受理します。終了時は受付を閉じたままにします。

`PlaylistEntryCommitReceipt` は、表、元の版・確定版、対象項目の変更不能な旧新の値・所属・順序を持ちます。フォルダの明示順の変更も同じ結果に変更不能な値で含めます。表全体の置換は、旧表の退役と新表の再捕捉で扱います。URLの補完・解除も同じ項目版と差分を発行し、DBと永続化の世代番号は変えません。

設定画面からのLR2・BMT出力の確定と局所保存の単位は[設定変更](../runtime/settings.md)に従います。他のセクションの候補や通常項目の保存を、出力の開始条件にしません。

### 参照プレイリストの索引と表示

`BmsLibraryPlaylistReferenceOwner` は、選択された参照表から派生する索引と、その世代番号（`indexRevision`）を所有します。

- 表・キーごとの件数で多重配置を数え、同じ表の一件を削除しても、残る項目の参照を保持します。表を置換するときは、集計したキー別件数を新しい表の状態として保持し、旧表の除去後に逆引きへ登録します。ヘッダーとキー別件数が同じ表を再適用しても、参照の版は進みません。
- 項目の確定による旧新のキーだけを反映します。name・symbolの変更は、その表が参加する区分だけを更新します。
- 一件の変更のために、全表の捕捉や全参照キーの表示の再生成を行いません。初回の構築と、実際の参照集合の全置換では、その全体入力を扱います。

表示を構成する表の順序は、BMT SORTの昇順、同順位では正本の表リストの順です。0・負値も数値の順に扱い、欠損だけを末尾へ置きます。項目の編集やスコアの読込みで、表を末尾へ移しません。BMT SORTや正本の表順が変わる場合も、関係する区分だけを並べ直します。

表示の検索は、前後の空白を除いたMD5・SHA-256を、大小文字を区別せずに照合します。MD5の区分が存在すれば、表示文字列が空でもそれを返し、MD5の区分がない場合だけSHA-256へ進みます。この表示の検索を、項目の登録・所持候補の解決のMD5優先の規則と混同しません。

参照の確定結果は、既存の版の前後と、変更キーから変更不能な表示値への差分です。区分の削除はnull、存在する空の表示は非nullとして区別します。

- 同じ参照の管理主体の排他の中で、索引、変更不能な結果、既存の公開先への登録を揃え、その終端で単一の参照版を公開し、排他の解放後に配送を起動します。
- 画面が必要な版だけを読む場合はこの値を使い、索引の排他を待ちません。更新中は最後に公開した版を返します。値との安定した捕捉と、全体の同期の準備は既存のロックを保ちます。
- 結果の構築または登録が失敗しても、変更済みの索引の版は公開し、元の例外を維持します。
- 無変更と、通常のカタログのリセット通知だけでは、参照の版を進めません。

項目の確定結果を消費する第二のキューは置きません。元の操作が返した同じ確定結果の群を、全保護の解放後に参照の管理主体へ渡します。参照の派生状態を必要出力より先に反映し、DB保存後の失敗でも確定値と元原因を保持して、出力・配送の終端を回収します。画面への受渡しと処理済みの位置は[一覧仕様](../ui/table-view.md)を参照します。

### フォルダ単位のドロップ

通常の譜面、プレイリスト詳細、解決済みの `PlayHistoryRow.ResolvedChart` を受け付けます。未解決の履歴行を含む選択は全体を拒否し、物理ファイルは移動しません。

| ドロップ先 | 結果 |
| --- | --- |
| 実在する通常の子ノード | 保存キーのまま追加、同じ表では移動、別表ではコピー。空文字・空白名も禁止・Trim・自動改名せず、存在確認・元所属除去・再ドロップ判定でも区別。 |
| 特殊ノード、外部同期ONの表 | 追加を拒否。 |
| 表のルート | 追加先ノードがない場合だけMD5で自動分類。失効した子ノードはルートとみなさない。 |

自動分類は入力順にディレクトリ単位で行い、計画中は表示用の表を変更しません。

1. 既存と先に計画したフォルダ・項目から、非空白文字を含む名前の候補を使います。削除履歴だけのフォルダは除き、履歴は保持します。
2. `GetPlaylistFolderOrgMd5sForCharts` のパッケージMD5集合とフォルダ内MD5の重なりで分類し、複数なら一覧と同じフォルダ順・自然順で選びます。同じタイトルや空の親MD5集合だけでは統合しません。
3. 名前なし・旧版の空白名にしか一致しない場合も含め、分類先がなければ新しいフォルダを作ります。譜面タイトルから求めた名前が空または空白だけなら既定名を使い、衝突時は ` (2)` から順に接尾辞を付けます。元の所属に一致した入力は分類に使いますが、移動元の削除・追加は行いません。

同じ入力順なら一括と分割で所属と重複除去後の集合が一致します。異なる入力順の同一視や既存の手動分類の移行は行いません。

プレイリスト詳細からは未所持行も元の項目を複製します。所持詳細の再分類・別表へのコピーでは分類用譜面と元項目の対応を保ち、[通常の移動・コピー](#削除履歴と明示的な追加)と同じくメモ・コメント・永続URL1/2・`name_diff`・編集済みlevel・追加日時を引き継ぎます。実行時のURL補完は永続化せず、宛先の生存重複は既存値を優先します。ライブラリ・解決済み履歴は所持譜面から新規作成します。

### JSON出力・SQLバックアップと復元

#### JSON出力の保存先

JSON出力では、専用のウィンドウでヘッダーとデータの保存先を同時に指定します。

- 未入力、または正規化後のパスが大文字小文字を無視して同じなら、理由を表示し、出力ボタンを無効にします。`.` / `..` の表記差も同一の判定に含め、存在しない先でも同じ条件を使います。同じ名前でも別のディレクトリなら受理します。
- 画面と保存入口は同じ判定を使います。保存入口では、正本の遅延読込み、通知セッション、ファイルの生成に先立って再検査します。
- 取消・拒否では、DB・正本・既存のファイルを変更しません。自動改名、保存先の自動置換、外部リンクの差替えまで含むファイル同一性の保証は設けません。

#### データ参照の出力

必要な正本の入力を読取り境界の中で捕捉します。`Data_url` が空の場合だけ、出力するヘッダーから選んだ実際のデータへ解決できるURI参照を、出力用の値へ入れます。

| 保存先の関係 | 出力するデータ参照 |
| --- | --- |
| 同じドライブ・共有ルート | エスケープ済みの相対参照。別のディレクトリの同名ファイルや、両保存先の空白・日本語・`#`・文字列としての `%23` も区別する。 |
| 異なるドライブ・共有ルート | 明示的な `file:` の絶対URI。 |

この参照が成り立つことは、別の環境へ公開した場合の可搬性を保証しません。既存の非空の `Data_url` は、絶対・相対とも優先し、選んだローカルのデータへ置換・再基準化しません。正本の `Data_url`・`Header_url`・`Page_url` と同期元の参照の意味は変更せず、シリアライズ中も正本を一時的に変更しません。

#### JSON日時の書式

新しく書き出すJSONの日時は、Gregorian・Invariantの壁時計で、時刻と1tickを保持します。新たなオフセットや `DateTimeKind` は付けません。

| 項目 | 書式 |
| --- | --- |
| `output_date` | `yyyy-MM-dd` |
| `last_update`、`adddate` | `yyyy-MM-ddTHH:mm:ss.fffffff` |

#### JSON日時の読取り

モデルの直接読取り、URL・ローカルファイル（HTML・JSON）の初回取込み、再読込み・同期、外部プロパティの初期化、BMTの合成JSONに共通の規則を使います。BMTから転送する項目は[Table URL取込み](table-url-import.md#キャッシュからの復元)に従います。

前後の空白を除き、Gregorian・Invariantで値全体が一致する次の書式を読みます。

- `yyyy/M/d`、`yyyy/M/d H:m:s`、オフセットが直結した `yyyy/M/d H:m:szzz`
- ISOの日付 `yyyy-MM-dd`
- T区切りの秒までの日時（小数0～7桁、オフセットなし・`Z`・`±HH:mm`）
- `yyyy.M.d`
- 8桁のASCII文字列、または8桁の整数トークンの `yyyyMMdd`
- 秒が0の `yyyy/M/d H:m`
- 4桁の年が末尾にあるスラッシュ・ドット区切りの日付。日月順・月日順の有効な候補が同じ一日に定まる場合だけ採用する。
- `yyyy/M/d (曜日)`。曜日は日・月・火・水・木・金・土、またはSun・Mon・Tue・Wed・Thu・Fri・Satで、日付と一致する場合だけ採用する。

オフセットなしの値は `Unspecified` の壁時計として、オフセット付きの値は `DateTimeOffset.LocalDateTime` へ変換して、tickを保ちます。オフセットの前の空白は受理しません。

8桁の年月日と重ならない `883580400`（日本時間1998年1月1日0時）以上の整数トークンまたはASCII数字列は、UTCとローカル日時の両方で表現できる場合にUnix秒としてローカル日時へ変換します。ミリ秒への読み替えはしません。

曖昧な月日順、2桁の年、小数・指数のトークン、任意の文章からの抽出、範囲外の値、7桁を超える小数の丸めは受理しません。

表は有効な `last_update` を優先し、未指定・無効なら `update` を読みます。行は `adddate` を読み、入力の `output_date` と不採用行は検査しません。

| 条件 | 結果 |
| --- | --- |
| 空・null・省略・不適合 | 日時だけ未指定とし、採用行と他の値を保持。画面通知・失敗STATUS・失敗の結果記録は作らない。 |
| 日時未指定の新規表・新規項目 | それぞれ登録時・項目生成時の現在時刻。 |
| 登録済みの項目 | 取得元の有効日時より既存のadddate・memoを優先。 |

再同期の表の日時は[更新検知](#更新検知と更新日時)に従い、既知のヘッダー・データの差だけで進めます。日時以外の構文・取得・DB・内部故障の停止範囲は変えません。

日時の不適合は、既存の診断窓口から、文書ごとの警告へ集約します。

- 表、操作、元の取得元、実際の文書URI、項目、トークンの型、最初に現れた行の位置・識別値、理由を追えるようにします。
- 文字列はTrim前のデコード済みの値、数値はInvariantの値を記録します。項目・型・値が同じものは最初の出現と件数にまとめ、異なる値を件数の上限で捨てません。
- JSONの字句の完全な再現は保証しません。診断先の故障で、本来の読取り結果を変えません。集計は文書の中だけで保持します。

元のDOMの日時・未知のキーは削除・書換えしません。ヘッダーの生のSHA-256、既存のDOMの再出力による比較用ハッシュ、データ原文全体のハッシュの規則と、同じ原文の未変更の省略を保ちます。未知のキーの新たなDB保存・出力の保証や、既存DBの全件の日時補正は加えません。

#### JSONファイルの書込み

各JSONは、保存先と同じディレクトリの一時ファイルへ、UTF-8・BOMなしで書きます。書込みのバッファ排出と終了、基底ストリームの終了を済ませた後、既存の先は置換、新規の先は移動で公開します。

- 書込み・バッファ排出・公開の失敗では、旧内容を保持します。初回の失敗では、不完全な本番ファイルを作りません。
- 電源断に対する永続性（`Flush(true)`）は保証しません。
- 一時ファイルの削除の失敗は主原因を置き換えず、残ったパスとともに診断へ残します。

選んだヘッダーを先に書き、その正常完了後にデータを書きます。二つのファイルを単一のトランザクションにはしません。

| 失敗 | 結果 |
| --- | --- |
| ヘッダーの書込み | 後続のデータに着手しない。 |
| データの書込み | 新しいヘッダーと旧データ（初回はデータなし）を保持し、部分失敗を通知する。 |

書込みの失敗では、元原因、書込みの段階（ヘッダーまたはデータ）、選んだ保存先を既存の診断先へ渡すことを試みます。診断自体の失敗を分けて、一件のエラーの結果記録で処理を終えます。補償の削除や自動の再試行は行わず、表示や診断の故障でも、この部分状態と `Data_url` を変えません。処理済みの書込み失敗でTaskが正常に終わることは、停止と通知の実際の試行が終わったことを示し、両ファイルの出力の成功を意味しません。

選択画面、必要な項目の読込み、シリアライズ、結果記録の取得・セッションの実際の故障は、書込み失敗として扱いません。次の明示的な出力は、新しい二つの保存先へ通常どおり出力し、以前の書込み・表示・診断の例外を持ち越しません。

#### SQLバックアップ

バックアップは整合読取りを使い、選んだ先と同じディレクトリの一時ファイルへUTF-8・BOMなしで書き、閉じた後に置換または移動で公開します。先に既存の先を消したり、直接の上書きへ切り替えたりしません。

- 後片付けの失敗も診断に残し、成功通知は公開の後だけ行います。
- 書込み・公開の失敗は、ワークスペースで保存先と元原因を診断し、一回の失敗の結果記録へ渡します。
- 結果記録の表示失敗は局所の診断で終え、公開済みのバイト列や元の保存結果を変えず、表示のために失敗を再送出しません。

SQLのリテラルは、SQLiteの保存値と型から作ります。

- 数値に見えるTEXT、空文字、空白、引用符、日本語はTEXTのまま、NULLは空文字と区別して往復します。
- 埋込みのNULや、バックアップの区切りに使う垂直タブを含むTEXTは、引用時の切詰めや区切りとの衝突を避けるため、全バイトから同じTEXTを復元するSQL式へ変換します。
- INTEGERとREALも値・型を保ち、文化圏の数値解釈に依存しません。

旧形式のBMT設定を補正する場合も、`bmt_sort` と `is_bmt_output` の二列だけを更新し、他の列の保存値を保ちます。既存の有効なSQLバックアップも引き続き読み込みます。

#### SQL復元

復元は、ファイルの読込み、DBの復元、表示一覧への反映を分けます。DBの排他、トランザクション、確定後のヘッダーの読込み、接続の解放は、同じワーカーの同期範囲で完結させます。UIへの一覧反映を予約する前にその範囲を抜け、予約の受付だけでなく完了を待ちます。項目行は遅延読込みです。

復元の途中のSQL失敗では旧三表を保ち、`song` や未知の利用者の表は変更しません。SQLの読取りは `SQLITE_ROW` と `SQLITE_DONE` 以外を失敗とし、途中の行をダンプ・復元・表示へ公開しません。読取りの失敗を、解放の失敗より主原因にします。同期の `LoadPlaylistDump` は移行などのDB専用の入口に限り、設定画面は非同期の復元を使います。

既存のカスタムフォルダの出力済み状態は、三表の復元と同じトランザクションで無効にします。同じプレイリストID・ハッシュ・更新日時でも、復元前の項目と同じとは限らないためです。復元後の必須準備で、新しい正本から `.lr2folder` とLR2の `folder` 行を作り直します。復元の確定前の失敗では、出力済み状態も保持します。

LR2連携での旧配置の整理と、スタンドアロンでの扱いは[LR2の管理領域の整理](lr2-custom-folders.md#管理領域の整理)に従います。

受付の分類は[競合ポリシー](../core/operation-concurrency-policy.md#設定全体操作終了)に従います。復元の結果は次のとおりです。

| 時点 | 結果 |
| --- | --- |
| `Busy`・受付拒否 | バックアップを読まず、復元完了の結果を返さない。 |
| 読込み・復元の確定前の失敗 | 旧DBと一覧を保持する。 |
| 確定後のヘッダーの読込み・UI反映の失敗 | 復元済みのDBを保持し、元原因を診断して、終了不可の結果と失敗の結果記録を返す。UIの途中の適用は補償しない。 |
| 必須準備（出力先の同期など）の失敗 | 同じ元例外で準備を終端し、復元処理と、準備を待つ外部取込みの両方へ返して、待機を残さない。準備の開始前の失敗では、既存の準備状態を変えない。成功表示、追加の出力、設定画面の終了、アプリの終了の許可を出さない。 |
| 新しい正本と必須出力の成立後の、旧配置の整理だけの失敗 | 残存の警告を通知し、復元・利用可能性・終了の許可を成功のまま保つ。 |
| 実際の復元と、必要な公開・出力の成功 | 終了を許可する。任意の完了・終了の案内の失敗は、この許可を取り消さない。 |

必須の読込みと出力の修復は、同じ受理操作のTaskとして実際の終端を待ち、表示用の独立した版・対象の識別は維持します。ワークスペースは、必要な公開・出力の完了までLとPを保持し、最終の結果通知より先に解放します。下位の失敗の結果記録があれば、同じ事実を再通知せず、通知の失敗も元の復元結果へ合成しません。必要出力の後の任意のURL補完の予約・診断の失敗は局所で終え、成功済みの復元や必須準備の完了状態を失敗へ戻しません。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| スキーマ・既存設定の正規化・コース | [`BMSPlaylist`](../../../BeMusicSeeker/Models/Playlist/BMSPlaylist.cs)、[`BMSTable`](../../../BeMusicSeeker/Models/Playlist/BMSTable.cs) | [`PlaylistSchemaMigrationTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistSchemaMigrationTests.cs)、[`BmsPlaylistMigrationAndRegistrationTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistMigrationAndRegistrationTests.cs) / [`BmsPlaylistMigrationAndRegistrationTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistMigrationAndRegistrationTests.cs)。 |
| 起動時の項目読込みの型保持、旧TEXT ticks、行の採否 | [`PlaylistPersistenceRepository.LoadStartupPlaylistEntries`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistPersistenceRepository.cs) | [`BmsPlaylistMigrationAndRegistrationTests.LoadStartupPlaylistEntries_UsesPlaylistIdProjectionAndKeepsRemovedRows`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistMigrationAndRegistrationTests.cs): 旧TEXTスキーマへ通常の保存をした後、複数の文化圏でdoubleのビット列・1tick・原文・NULL・削除履歴・読取り専用を保つこと、所属IDの不適合な行の除外、無効値の既定値、保存値の不変。型変換と読取り失敗の条件は `SQLiteProviderRuntimeTests`、SQLバックアップの型保持は `PlaylistSchemaMigrationTests` が分担する。 |
| 親MD5の遅延解決と、公開読取り・複製・JSONの同値 | [`BMSTableEntry`](../../../BeMusicSeeker/Models/Playlist/BMSTableEntry.cs) | [`BmtTableExportServiceTests.HydratedParentMd5_FirstPublicReadCloneAndJsonPreserveSavedParents`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmtTableExportServiceTests.cs): MD5あり・SHA-256のみ×親0・1・複数で、各入口の最初の読取りが同じ親の列を返し、元DBが変わらないこと。受理文法は `BMSTableLoadTests` / `PlaylistUrlCompletionTests`、BMTの実ファイルは[BMTの対応表](bmt-export.md#実装とテストの対応)が分担する。 |
| 完成集合の取込み、公開構成の変更不能性 | [`BMSTable`](../../../BeMusicSeeker/Models/Playlist/BMSTable.cs) | [`BMSTableLoadTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BMSTableLoadTests.cs): 公開した列への変更の試行、入力集合の後続変更の非共有、行参照・順序・所属・フォルダ状態・版の維持、旧公開入力の不変。 |
| 数値の順序・所属のInvariant変換 | `BMSTable`、`BMSTableEntry` | `BMSTableLoadTests.LoadJson_NumericOrderAndFolderUseInvariantMembership`、`BmsPlaylistExternalReloadTests.ExternalNumericFolders_PreserveOrderAcrossCultureAndFreshDatabaseRead`: 逆順・所属・異なる文化圏でのDB読戻し。 |
| 所持参照解決索引の所有・版・差分と旧捕捉値 | [`CatalogOwnedCollectionOwner.Playlist`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.Playlist.cs) | [`PlaylistSummaryResolveIndexTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistSummaryResolveIndexTests.cs)、[`PlaylistSummaryMutationAndWarmTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistSummaryMutationAndWarmTests.cs)、[`PlaylistSummaryOwnedHashTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistSummaryOwnedHashTests.cs)。 |
| ヘッダー一括保存の失効拒否・空入力・非厳格の互換 | `BMSPlaylist.CommitBMSTableHeadersToDB` | [`BmsPlaylistPersistenceLifecycleTests.CommitHeaders_CurrentTargetRequirementRejectsAllAndPartialRetirementButAllowsEmpty`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistPersistenceLifecycleTests.cs): 一件でも失効していれば生存対象も保存しないこと、`false` では現行対象だけを保存すること。現行参照の集合を一度だけ構築することは静的確認。 |
| 保存済みヘッダーの配送と同版の保存 | `PlaylistAggregatePersistenceOwner`、`PlaylistPropertySaveService` | `PlaylistEntryCommitTests.CommitHeader_CapturesImmutableSavedHeaderWithoutEntryRevision`: 変更不能なヘッダーと項目版の不変。`PlaylistWorkspaceActionWorkflowTests.PlaylistPropertySave_PublishesHeaderOnlyChangesToCurrentSummary`: URIだけの変更の現在行への反映。同 `PlaylistPropertySave_ReplacementWaitsForItsSummaryPublication`: 保存自身の採用を止めた間の非終端・P保持・新参照とヘッダーの採用。同 `PlaylistPropertySave_DoesNotWaitForSupersedingIndependentSummaryRequest`: 後発の独立した要求を待たない終端。設定側の接続は `SettingDialogOutputConfirmationTests` の改名DB失敗・生成・LR2同期失敗の系列が分担する。 |
| プロパティURLのnull解除、相対参照、外部同期の必須条件 | [`PlaylistPropertySaveService`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistPropertySaveService.cs)、[`PlaylistPropertyDialogViewModel`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistPropertyDialogViewModel.cs) | [`PlaylistWorkspaceActionWorkflowTests.PlaylistPropertySave_UrlAcceptancePreservesClearRelativeSourcesAndSyncRequirements`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs): 同期OFFの解除・片側指定・相対参照、同期ONの必須URL・絶対の基点、相対Pageの拒否時のDB不変。画面の操作は[プロパティ画面の対応表](../ui/playlist-properties.md#実装とテストの対応)が分担する。 |
| 互換接頭辞の変更と選択・詳細の追従 | `PlaylistPropertySaveService`、`PlaylistWorkspaceViewModel` | `PlaylistWorkspaceActionWorkflowTests.PlaylistPropertySave_PrefixReceiptUpdatesExistingDetailAndLaterRequests`: 接頭辞の変更への詳細の追従と後続の編集。同 `PlaylistPropertySave_NewExplicitSelectionDoesNotApplyOldPrefixMap`: 確定後に明示的に選んだ項目へ旧対応を再適用しないこと。 |
| 内蔵リコメンドの保存済み接頭辞と生成内容の変更 | [`PlaylistRecommendedTableOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistRecommendedTableOwner.cs)、`BMSTable.PrepareHeaderMutation`・`ApplyEntryMutation` | [`PlaylistRecommendedTableOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistRecommendedTableOwnerTests.cs) の `LoadWalkureTable_RecommendedPreservesBasePropertiesAndIgnoresLegacyParameters`: 利用者属性と完成した所属・明示順。`ReloadPlaylistTargetsAsync_SavedRecommendedPrefixSurvivesSelectedScoreDatabaseChange`: スコアDBの切替を通した再読込みで、接頭辞付きの所属・明示順・未修飾のハッシュ・DB・BMTが揃い、次回の保存・出力を省略すること。 |
| 空文字だけの明示順の読取りと、フォルダの削除・名前なしへの改名 | [`BMSTable.IsAutoFolderOrder`](../../../BeMusicSeeker/Models/Playlist/BMSTable.EntryCommit.cs)、`BMSTable.PrepareFolderRename`、[`BmtTableExportService.BuildProjectionInputSha256`](../../../BeMusicSeeker/Models/Playlist/BmtTableExportService.cs) | [`PlaylistWorkspacePersistenceCommandTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs) の `PlaylistFolderMutation_AutoOrderTableKeepsEmptyExplicitOrder`: 自動整列の表でフォルダを削除・名前なしへ改名しても、メモリ・DB・再読込みで明示順が空のままで、続く名前だけの保存でも自動のまま。`PlaylistPropertySave_NameOnlyKeepsStoredFolderOrder`: `[""]` は自動、`["", "A"]` は手動で、BMT出力の入力の `folderOrder` が同じ規則に従う。手動順の表での名前なしへの挿入は `PlaylistFolderRename_NewInputUsesCanonicalUnnamedMembership` が維持する。 |
| 内蔵表の識別から表示言語を除く | [`PlaylistRecommendedTableOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistRecommendedTableOwner.cs) | [`PlaylistRecommendedTableOwnerTests.ReloadPlaylistTargetsAsync_LanguageChangeDoesNotUpdateBuiltInTable`](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistRecommendedTableOwnerTests.cs)（Windows、非並列）: ja-JPで取り込んだ推定表・推薦表をen-USで再読込みしても更新扱いにならず、`last_update` と `header_sha256` はDBで変わらず、`org_name` は英語へ保存される。★の変化による推薦表の更新は Core の同名クラスの `ReloadPlaylistTargetsAsync_SavedRecommendedPrefixSurvivesSelectedScoreDatabaseChange` が維持する。 |
| 内蔵表の名前の差と不要な保存の省略 | `PlaylistAggregatePersistenceOwner`、`PlaylistExternalSyncOwner` | `PlaylistReloadMergeTests`: 名前の差のヘッダー保存と日時の維持。`BmsPlaylistExternalReloadTests.LocalRecommendations_KeepUserStateAndAvoidUnchangedWritesThenReachLr2AndBmt`: DB再読込み・公開・同じ入力での不要な保存の省略。通知と表示は[内蔵リコメンドの対応表](local-recommendations.md#実装とテストの対応)が分担する。 |
| 一括同期でのおすすめ表のスコア未設定の見送りと集約失敗からの除外 | [`PlaylistExternalSyncOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistExternalSyncOwner.cs)（`PlaylistReloadOperationResult.Exception`、`PlaylistReloadTargetResult.IsSkippedRecommendationScoreNotConfigured`） | [内蔵リコメンドの対応表](local-recommendations.md#実装とテストの対応)の一括同期の行が分担する。予約した処理のTaskの正常終了・STATUS・DB・参照・受付の解放は `PlaylistExternalFailureBoundaryTests.ExternalSync_StartupWithoutScoreDatabaseCompletesAndKeepsRecommendedTable`、条件の組合せとLR2・BMTの出力対象外は `PlaylistRecommendedTableOwnerTests.UpdateBmsTablesInternalAsync_ScoreNotConfiguredSkipsOnlyRecommendedInAutomaticBatch` が確認する。 |
| 外部取得・変更判定・表示の完了 | [`PlaylistExternalSyncOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistExternalSyncOwner.cs) | [`BmsPlaylistExternalLoadTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistExternalLoadTests.cs)、[`BmsPlaylistExternalReloadTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistExternalReloadTests.cs) / [`BmsPlaylistExternalReloadTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistExternalReloadTests.cs)、[`PlaylistReloadMergeTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistReloadMergeTests.cs)。 |
| データ転送後の参照と、登録・DB再読込み | `PlaylistExternalSyncOwner.LoadExternalTableAsync` / `RegistrateExternalTableAsync` | [`BmsPlaylistExternalLoadTests.RegistrateExternalTableAsync_RedirectedDataPreservesReferencesAfterDatabaseReload`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistExternalLoadTests.cs): 直接ヘッダーとHTMLを実HTTPで取得する。Atharnal由来の記法を本文に含むHTMLで、実metaと後置baseから日本語・query付きのヘッダーを要求し、元ページを同期元として保持する。データ転送後の相対の本体・差分URLと公開のデータ基準が、取得した表・登録済みの集合・別接続のDB読戻しで一致することを確認する。 |
| 解決済みデータ参照だけの保存判断と同値の抑止 | `PlaylistAggregatePersistenceOwner.MergeReloadedBMSTableState`、`PlaylistReloadPersistenceDecision.EffectiveDataUriChanged` | [`PlaylistReloadMergeTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistReloadMergeTests.cs) の `MergeReloadedBMSTableState_EffectiveDataUriChangeSavesHeaderWithoutDateOrEntries`: ヘッダーだけの保存と日時の保持。`MergeReloadedBMSTableState_EquivalentDataUriDoesNotPersist`: 同じ参照の表記差では保存しないこと。`MergeReloadedBMSTableState_UnrelatedSourceContextDoesNotPersist`: 無関係なページ・ヘッダーの差と文脈のない表。 |
| データ参照だけが変わる再読込みの確定参照の公開 | `PlaylistExternalSyncOwner.ReloadPlaylistTargetsAsync`、`PlaylistAggregatePersistenceOwner.TryApplyReloadedTableAsync` | [`BmsPlaylistExternalReloadTests.ReloadPlaylistTargetsAsync_RedirectedDataContextPersistsWithoutUpdatedFlag`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistExternalReloadTests.cs): `Updated` と `StatePersisted`、新旧の表と確定結果、元の同期元・ハッシュ・日時・ローカル属性。画面側の接続は静的確認。 |
| 外部新規登録の空LR2出力名と捕捉したモード | `PlaylistExternalSyncOwner.RegistrateExternalTableAsync` / `RegistrateExternalTablesAsync` | `BmsPlaylistMigrationAndRegistrationTests.ExternalTableRegistration_EmptyDerivedOutputNameUsesCapturedMode`: 一般設定と逆の捕捉モード×単表・一括で、スタンドアロンの登録・DB読戻しとLR2連携の拒否時のファイル・XML・DB不変。`PlaylistWorkspaceExternalSourceTests.TryStartPlaylistImport_HoldsAdmissionThroughCommunicationAndRequiredOutput`: HTTP・ローカルJSONの混合での受付保持と実BMT生成。同 `TryStartPlaylistImport_AcceptsNextExplicitRequestAfterCompletion`: 次の明示的な要求の受付。 |
| LR2連携の混合取込みでの空出力名の除外 | `PlaylistWorkspaceViewModel.PrepareExternalPlaylistImportRegistrationItems` | `PlaylistWorkspaceExternalSourceTests.TryStartPlaylistImport_Lr2ModeRejectsOnlyEmptyOutputNameAndImportsValidTable`: 空の出力名の対象だけが失敗し、有効な表だけがDB・公開集合・LR2出力へ反映されること。 |
| 取得失敗の局所化、STATUS、正常表の確定と旧表の保持 | `PlaylistExternalSyncOwner.ReloadPlaylistTargetCoreAsync`、`PlaylistSyncAttemptResult`、`PlaylistWorkspaceViewModel` | [`PlaylistExternalFailureBoundaryTests.ExternalSync_SourceFailurePreservesStatusAndCommittedTables`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistExternalFailureBoundaryTests.cs): HTTP 400・403・404、形式不正、URL欠落、ローカル読取り失敗、未分類の失敗、全対象の失敗で、STATUS・旧表・正常表と、全件成功でない完了通知。起動時の同期では予約したTaskの終端も確認する。進捗の表示先が失敗しても、別の購読先への終端と次の受付が続くこと。 |
| 取得失敗とDB保存失敗の区別 | `PlaylistExternalSyncOwner.PlaylistReloadOperationResult` | `PlaylistExternalFailureBoundaryTests.ExternalReload_DatabaseSaveFailureRemainsUnhandledAndPreservesCommittedTable`: SQLiteの保存失敗を取得失敗として除外せず、旧正本・受付と次の要求を保持すること。 |
| 取得境界の診断と元原因の非保持 | `PlaylistExternalSyncOwner.LoadExternalTableAsync` | `PlaylistExternalFailureBoundaryTests.ExternalLoad_ReportsOriginalFailureWithoutRetainingItInStatus`: 元例外と取得元が診断先へ渡り、STATUSに元例外を持ち越さないこと。 |
| 手動再取得のSTATUS・現在参照・DB保持 | `PlaylistWorkspaceViewModel.ResyncPlaylistTableAsync` | `BmsPlaylistExternalReloadTests.PlaylistWorkspaceManualResync_UsesActiveTableAndPublishesLifecycle`: 不正JSONの分類・日時・取得元を表示状態に残し、詳細を再記録せず、直前の正常結果を保持すること。 |
| 同期STATUSの言語追従と日時の書式 | `PlaylistSyncRuntimeStatus`、`PlaylistSyncStatusMapper`、`PlaylistWorkspaceViewModel.RecordPlaylistSyncResult` | [`PlaylistSyncStatusLanguageTests.SyncStatus_AllBranchesFollowAdditionalAndBundledDictionaries`](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistSyncStatusLanguageTests.cs): 全分岐で、追加辞書・同梱辞書の切替後の状態名と詳細の先頭行、種別・整列順・失敗判定・日時・取得元・診断の不変。`PlaylistSyncStatusMapperTests`: ar-SA・th-THでの固定の日時書式。 |
| 単表のプロパティ保存の同期未完了 | `PlaylistPropertySaveService`、`PlaylistPropertyDialogViewModel` | `BmsPlaylistCustomFolderOutputTests.PlaylistPropertyDialog_ExternalSourceFailureAdoptsSavedValuesAndCompletesRequiredOutput`: 取得失敗でも属性のDB保存とBMT出力を完了し、保存値を採用して次の保存ができること。`PlaylistSyncAttemptResultTests.CreateReportedExternalFailure_PreservesFailureClassificationWithoutExceptionTransport`: STATUSの分類を保ち、例外を持ち越さないこと。 |
| 外部再取得の出力失敗・部分成功・置換後の通知失敗 | `PlaylistExternalSyncOwner`、`PlaylistAggregatePersistenceOwner` | [`BmsPlaylistExternalReloadTests`](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistExternalReloadTests.cs) の `ReloadPlaylistTargetsAsync_OutputFailureReturnsConfirmedReferencesAndSeparateTargetFailures`: 確定参照と対象別の失敗。`ReloadPlaylistTargetsAsync_CollectionNotificationFailureRetainsActuallyAdoptedReference`: 実際に採用された参照の維持。 |
| 再取得の逐次のサマリー反映と全体の終端 | `PlaylistExternalSyncOwner`、`PlaylistWorkspaceViewModel.Reload`、`PlaylistWorkspaceViewModel.ExternalPlaylistSync` | [`BmsPlaylistExternalReloadTests.PlaylistWorkspaceReload_PublishesEachSummaryBeforeOtherTargetsComplete`](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistExternalReloadTests.cs): 他の表の通信待ちの間に、完了した表の新参照・日時・STATUSがサマリーへ反映されること。全件終了までのP・Task、終端での一回の詳細要求、必須の購読先の例外の保持。 |
| 操作の全体取消しと確定参照の保持 | `PlaylistExternalSyncOwner` | [`BmsPlaylistExternalReloadTests.ReloadPlaylistTargetsAsync_PartialCancellationRetainsConfirmedReferenceUntilAllTasksEnd`](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistExternalReloadTests.cs): 確定済みの別対象の参照、全開始Taskの終端までのP・進捗の保持、取消対象のDB不変と次の要求。[`PlaylistRecommendedTableOwnerTests.ReloadPlaylistTargetsAsync_LocalReadFailurePreservesDataAndExitsUpdating`](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistRecommendedTableOwnerTests.cs): 通常の対象失敗との区別。 |
| 参照採用後の必要な詳細公開の失敗 | [`PlaylistWorkspaceViewModel.Reload`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.Reload.cs)、[`PlaylistWorkspaceViewModel.ExternalPlaylistSync`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.ExternalPlaylistSync.cs) | [`BmsPlaylistExternalReloadTests.PlaylistWorkspaceResync_PostAdoptionPresentationFailureRetainsOutputFailureAndConfirmedState`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistExternalReloadTests.cs): 台帳の書込み失敗と `PlaylistDetailReloadRefreshRequested` の失敗をともに返し、P・Taskを保持し、次の要求を受け付けること。 |
| 任意の外部同期の結果表示の失敗 | [`PlaylistWorkspaceViewModel.ExternalPlaylistSync`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.ExternalPlaylistSync.cs)、[`PlaylistWorkspaceViewModel.Mutations`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.Mutations.cs) | [`BmsPlaylistExternalReloadTests.ExternalPlaylistSync_ReceiptDisplayFailurePreservesCommittedResultAndNextRequest`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistExternalReloadTests.cs): 情報通知とBMT台帳の失敗の両方で、表示・診断の故障が同期結果へ加わらず、DB・参照・索引・P・Taskを保持し、次の明示的な変更が正しく反映されること。空の結果記録なら表示しないこと。 |
| 通知の依頼・表示内容・所有ウィンドウ | [`PlaylistOperationNoticePresenter`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistOperationNoticePresenter.cs)、[`PlaylistWorkspaceViewModel.ReportBmtOutputFailures`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.Mutations.cs) | [`MainWindowPlaylistWorkspaceWpfTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPlaylistWorkspaceWpfTests.cs) の `RecommendationReload_ThreeEntriesPublishAutomaticNamesAndPresentOnlyNumericSkillChanges`: リコメンドの情報通知と所有画面。`PlaylistPropertyDialog_ExternalReplacementBmtFailureKeepsOwnedDialogAndResavesSameId`: BMT警告の表示の成功・失敗、元Taskの終端、同じIDの再保存。 BMT 出力の失敗の通知（収集先があれば同じ操作の通知、なければ受付が空いた後に依頼）と、補完の判定から BMT 由来を除く規則、表示役がないときの破棄ログは、[PlaylistWorkspacePersistenceCommandTests（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs) の `BmtOutputFailure_WithoutOperationCollector_IsRequestedAfterThePlaylistIsIdle`・`BmtOrderOutputFailure_WaitsForSavedHeaderDelivery`・`PlaylistRestore_BmtOutputFailureDoesNotSuppressTheRestoreFailureNotice`・ドロップの `PlaylistDropAdmission_AwaitsRequiredOutputsAndPreservesCommittedFactsAcrossFailures` と、`PlaylistOperationNoticePresenterTests` の `Notify_WithoutPresenter_LogsTheDiscard` が確認する |
| 外部属性の一括適用のDB保存後の出力故障 | [`PlaylistWorkspaceViewModel.PlaylistSummaryBulkEdit`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistSummaryBulkEdit.cs) | [`PlaylistSummaryBulkEditTests.BulkExternalProperties_BmtFailureRefreshesCommittedPresentationAndPreservesPrimary`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistSummaryBulkEditTests.cs): BMT台帳の故障でも確定済みのDB・参照・表示を保ち、元の出力原因を返すこと。DB保存前の失敗の通知抑止は同クラスの既存ケースが分担する。 |
| フォルダの改名・削除と選択・詳細 | `PlaylistWorkspaceViewModel` | [`PlaylistWorkspaceActionWorkflowTests.PlaylistFolderMutation_PreservesOrRemapsSelectionAndDetail`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs): 改名、別のフォルダとNO SONGの選択保持、削除後の選択先、前後空白の名前でのDB・新しいDB窓口での読戻しと再選択。ツリーの選択同期は[一覧仕様](../ui/table-view.md#実装とテストの対応)が分担する。 |
| 所属名の要求識別と元集合の再利用 | `PlaylistRequestFactory.CreateIdentity`、`PlaylistDetailBuildDecisionService.Decide` | `PlaylistViewPipelineTests.CreatePlaylistRequestIdentity_PreservesFolderKeysAndNormalizesKeywordForDedup`: 空名・空白名・`A`・前後空白の `A` とnullの区別。同 `PlaylistDetailBuildDecision_WhenOnlyPresentationChanges_AppliesViewOnly`: 前後空白の名前での再利用。`PlaylistWorkspaceDetailRefreshTests.RequestDetailRefresh_PreservesExactFolderMembershipThroughSelectionAndPresentation`: 各所属の完全な集合と、検索・並べ替えで元集合を再取得しないこと。 |
| 構成の確定・旧捕捉値・局所SQLと複数表の原子性 | `PlaylistAggregatePersistenceOwner`、`PlaylistPersistenceRepository` | [`PlaylistEntryCommitTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistEntryCommitTests.cs): 接頭辞・改名の確定後の公開値、DB保存前の失敗での旧構成の維持、MEMO・URL補完での構成の再利用、二表目の保存失敗での全表の保持、背景16件と128件で捕捉・SQL対象が増えないこと。[`PlaylistCatalogViewChangeTests.WorkspaceRenameFolder_UsesReceiptAndRefreshesOnlyRemappedSelection`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistCatalogViewChangeTests.cs): 確定結果による通知の時点。 |
| 局所候補の照合キーと読込み側の整合 | [`PlaylistPersistenceRepository`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistPersistenceRepository.cs) | `PlaylistEntryCommitTests`: 旧版で同じMD5・所属に異なるタイトルがある場合のMEMO更新・削除後の物理件数、採用行のタイトルと対象外の保持。`EnsureSchema_ReplacesDevelopmentExpressionCandidateIndexWithoutRewritingRows` が、開発版の式の候補索引をプレイリスト・アプリ所有・修復の各準備入口で同名の互換索引へ置き換え、全行のrowidと列値・UNIQUE索引を変えず、二回目の準備で候補索引の定義行を作り直さないこと（修復以外は `schema_version` も不変）。`CommitDraft_ExactKeyColumnsKeepCaseAndBlankDistinctions` が、MD5のある行のfolder差と、両ハッシュのない行の `lr2_bmsid` のNULLと空・`'10'` と `'010'`、titleの大小文字・前後空白だけが違う生存行を、MEMO保存と削除の両方で変更しないこと。`CommitDraft_NullHashEmptyEquivalentKeyFormsAllMatchForSaveAndRemoval` が、両ハッシュがNULLの対象について、folder・titleのNULLと空、`is_removed` のNULLと0の全組合せの生存行を、MEMO保存と削除の両方で同値として消し、削除履歴の行を残すこと（両ハッシュが空キーのときの所属キー列の探索形の欠落を検出する）。`CommitDraft_OtherHashBlankFormsMatchWhenOneHashIsNonBlank` が、元にMD5のある生存所属はSHA-256に依存せずまとめ、元がSHA-256だけならMD5の空キーの表現をまとめて非空の別キーを保持すること。`CommitDraft_BlankHashLeadingWhitespaceRangesMatchOnlyWhitespaceOnlyValues` が、.NETの空白25文字それぞれについて、MD5側・SHA-256側で、その文字で始まる空白だけのハッシュの行を保存・削除で同値として扱い、同じ文字で始まり非空白が続く行を残すこと（空白文字の区間の境界と、区間の探索後の空白だけの照合の欠落を検出する）。`CommitDraft_CandidateLookupWorkDoesNotGrowWithBackground` が、同じ表・フォルダ・NULLのtitleでハッシュだけが違う背景と、両ハッシュがNULLでfolderまたはtitleだけが違う背景を16件と128件にし、正規の保存の候補SELECTのSQLiteの実行ステップ数（`VM_STEP`）が背景件数に比例しないこと。返却行数・変更行数と全走査ステップ数だけでは、索引の広い範囲を読む退行を検出できない。 |
| NULL生存行のLR2再出力と保存値による順序 | [`BMSPlaylist`](../../../BeMusicSeeker/Models/Playlist/BMSPlaylist.cs) のカスタムフォルダ生成SQL | [`BmsPlaylistCustomFolderOutputTests.ReOutputCustomFolder_RawNullLiveEntriesRemainIncludedAndUsePersistedSortValues`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistCustomFolderOutputTests.cs): 状態列NULL・0・1の行で、生存行の抽出、削除履歴の除外、LEVEL・ADDDATEの保存値による順序。 |
| ヘッダー編集の確定（接頭辞・プロパティ・一括） | [`PlaylistHeaderEdit`](../../../BeMusicSeeker/Models/Playlist/PlaylistHeaderEdit.cs)、[`PlaylistAggregatePersistenceOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistAggregatePersistenceOwner.cs) | [`PlaylistWorkspaceActionWorkflowTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs) / [`PlaylistWorkspaceActionWorkflowTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs)、[`PlaylistSummaryBulkEditTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistSummaryBulkEditTests.cs) / [`PlaylistSummaryBulkEditTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistSummaryBulkEditTests.cs): 配送と次の並べ替え・絞込み・編集の終端、DB保存前後の失敗。変換条件は [`BMSTableLoadTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BMSTableLoadTests.cs)、スタンドアロンの保存は [`BmsPlaylistPersistenceLifecycleTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistPersistenceLifecycleTests.cs) / [`BmsPlaylistPersistenceLifecycleTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistPersistenceLifecycleTests.cs) が分担する。 |
| DB失敗後の同一オブジェクトの保持と次の正常な編集 | [`PlaylistAggregatePersistenceOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistAggregatePersistenceOwner.cs) | [`BmsPlaylistPersistenceLifecycleTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistPersistenceLifecycleTests.cs) / [`BmsPlaylistPersistenceLifecycleTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistPersistenceLifecycleTests.cs)。 |
| 改名入力の正規化、名前なしと旧空白名の保存・順序・空状態 | [`PlaylistWorkspaceViewModel.RenameFolderAsync`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.Mutations.cs)、[`BMSTable.PrepareEntryMutation`・`PrepareFolderRename`](../../../BeMusicSeeker/Models/Playlist/BMSTable.EntryCommit.cs) | [`PlaylistWorkspacePersistenceCommandTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs) の `PlaylistFolderRename_NewInputUsesCanonicalUnnamedMembership`: 正規化・統合・重複の一行化・順序・選択。`PlaylistFolderRename_StoredWhitespaceAndNoChangeKeepExactKeys`: 原文一致・取消・正規化後の一致と旧値の明示的な変更。`PlaylistFolderLastEntry_PreservesOnlyNamedEmptyFolders` と `PlaylistFolderRename_EmptyDestinationDoesNotTreatWhitespaceAsEmptyMembership`: 空文字と空白名のノード・ダミー・選択の区別。 |
| 空名・空白名の実フォルダと表ルートの識別 | `PlaylistWorkspaceViewModel.AddRowsToFolder` | 同クラスの `PlaylistFolderDrop_EmptyNamedNodeKeepsExactMembership`: 空文字・空白名への追加・移動・コピーと再ドロップで、正確な所属・編集値・コピー元を保つこと。`PlaylistFolderDrop_RenamedEmptyNodeIsRejectedAsStale`: 改名後の旧ノードの拒否。画面のヒット判定は[一覧仕様](../ui/table-view.md#実装とテストの対応)が分担する。 |
| 表ルートへの分類とドロップの編集値 | [`PlaylistWorkspaceViewModel`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.cs) | 同クラスの表ルートへのドロップの系列: 一括・分割の入力順とフォルダ順、パッケージのMD5による分類・接尾辞・削除履歴の除外。`PlaylistRootFolderDrop_ExcludesUnnamedAndStoredWhitespaceCandidates`: 名前なし・空白名の除外。`PlaylistRootFolderDrop_PreservesEditedEntryValuesAndExistingDuplicates`: 再分類・別表へのコピー・未所持詳細と重複先の優先。入力種別と履歴の解決可否は `PlaylistViewPipelineTests` が分担する。 |
| 削除履歴の宛先への明示的な再追加・移動・コピー | `BMSTable.PrepareEntryMutation`、`PlaylistWorkspaceViewModel.AddRowsToFolder` | [`PlaylistEntryCommitTests.CommitLocalChanges_AddToRemovedDestinationReplacesHistoryAtomically`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistEntryCommitTests.cs): 履歴の置換と無関係な履歴の保持、宛先の挿入失敗での全状態の保持。[`PlaylistWorkspacePersistenceCommandTests.PlaylistDrop_RemovedDestinationUsesCurrentInputAndCompletesRequiredOutputs`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs): 追加元ごとのMEMO・追加日時、DB読戻し、LR2・BMTの出力で生存所属が一件になること。 |
| 新規下書きの初回登録と、出力失敗後の同じIDでの再保存 | `PlaylistPropertySaveService`、`PlaylistPropertyEditSession` | [`PlaylistWorkspaceActionWorkflowTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs) の `CreatePlaylistPropertyDialog_OutputFailureResavesRegisteredDraftWithoutDuplicateId`: 重複IDを作らない再保存。`PlaylistPropertySave_RejectsAStaleDetachedSessionWithoutOverwritingConcurrentChanges`: 古い編集セッションの拒否。 |
| LR2の初回出力と基点の保全 | `PlaylistPropertySaveService`、`BMSPlaylist.ReOutputCustomFolderWithSettings` | [`PlaylistWorkspaceActionWorkflowTests.CreatePlaylistPropertyDialog_FirstLr2OutputPreservesBasesAndResavesSameId`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs): 通常・追加・ROOTの出力、XML保存失敗後の同じIDでの継続。画面の保存ボタンと閉鎖は [`MainWindowPlaylistWorkspaceWpfTests.PlaylistPropertyNewDraft_CompiledNameAndSaveCompleteFirstLr2Output`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPlaylistWorkspaceWpfTests.cs) が分担する。 |
| 借用した読取りの解放、参照先の確定と操作の受付 | [`PlaylistWorkspaceViewModel`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.cs) | [`PlaylistWorkspaceActionWorkflowTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs) / [`PlaylistWorkspaceActionWorkflowTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs)。 |
| 詳細セルの保存、確定前後の失敗と受付 | [`PlaylistWorkspaceViewModel.DetailEditing`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.DetailEditing.cs)、[`PlaylistAggregatePersistenceOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistAggregatePersistenceOwner.cs) | [`BmsPlaylistCustomFolderOutputTests.DetailEdit_ReoutputsLr2FolderRowsForLevelProjection`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistCustomFolderOutputTests.cs): DB・LR2・BMTの出力、確定後の出力・準備失敗と終了による取消、確定前の失敗での旧値の保持、各Taskの終端後の開始拒否の解除。`PlaylistDetailEditing_DurableFailureDoesNotSynchronizeLiveSource`: 提供元の同期失敗の後の扱い。`EntryLevel_CurrentCultureRoundTripAndCancelKeepSavedNumber`: Escape・無変更の後のF2の受付。表・項目の削除後の拒否は [`BmsPlaylistPersistenceLifecycleTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistPersistenceLifecycleTests.cs) / [`BmsPlaylistPersistenceLifecycleTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistPersistenceLifecycleTests.cs) が分担する。 |
| 詳細編集の空の結果記録と、LR2警告の配送 | [`PlaylistWorkspaceViewModel.DetailTerminal`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.DetailTerminal.cs) | 同 `DetailEdit_ReoutputsLr2FolderRowsForLevelProjection`: 空の結果記録の購読の故障と、LR2出力の失敗による実際の警告の表示・診断の故障を区別し、配送中のDB・P・Taskの保持と、次のlevel変更の反映を確認する。 |
| 詳細セルの保存の複数経路での読戻し | `PlaylistWorkspaceViewModel.DetailEditing` | `PlaylistUrlCompletionTests.DetailEdit_LocalAttributesPersistThroughFreshPlaylistAndPresentation`: ローカル表のLevel・Url・Url_diff・comment・memoを一つずつ保存し、現在の項目・表示行・DB・新しく読み込んだプレイリストで一致し、未編集の属性と別の項目を保つこと。列の割当ては `CustomTableColumnFactoryTests`、F2・Enterの操作は `MainWindowChartPresentationWpfTests` が分担する。 |
| 古い詳細行からの保存の拒否 | `PlaylistWorkspaceViewModel.DetailEditing` | [`MainWindowPlaylistWorkspaceWpfTests.ResyncedDetailEdit_RejectsOldRowThroughOwnedNotificationAndSavesCurrentRow`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPlaylistWorkspaceWpfTests.cs): 再同期の後の旧行の拒否と通知、最新行からの保存。 |
| `ENTRY LEVEL` の入力と精度 | [`BMSTableEntry.EditDraft.ApplyTo`](../../../BeMusicSeeker/Models/Playlist/BMSTableEntry.cs)、`PlaylistDetailSourceRow`、`PlaylistAggregatePersistenceOwner.CommitEntry` | `PlaylistEntryCommitTests.CommitDraft_LevelUsesSavedNumberAndKeepsOtherValues`: 異なる文化圏での往復精度、数値全体・空のnull・拒否条件と、非編集値・日時・版・索引・確定結果の保持。外部JSONの別文法は `BMSTableLoadTests.LoadDataJson_ExternalLevelKeepsItsOwnGrammarAndOriginalFolder`、旧版の誤読値の再読込みでの訂正は `BmsPlaylistExternalReloadTests.ReloadPlaylistTargetsAsync_SameSourceHashRepairsOldRegionalLevel` が担う。画面操作は[一覧仕様](../ui/table-view.md#実装とテストの対応)が分担する。 |
| URL1/2の空欄解除・有効な置換・補完の再適用 | `BMSTableEntry.EditDraft`、`PlaylistWorkspaceViewModel.CompleteDetailEdit` | [`PlaylistUrlCompletionTests.DetailEdit_LocalUrlClearOrReplacePreservesOtherUrl`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlCompletionTests.cs): 空文字・空白・有効URIと他方の補完の有無で、DB・正本・実効表示。`DetailDraft_NormalUrlCompletionThenMemoCommitUsesLatestInput`: 補完の配送と解除後の別の補完の適用。非空の無効URIは `DetailEdit_InvalidUriPreservesSavedEntryAndReleasesEditing`（画面の受付）と `PlaylistEntryCommitTests.CommitDraft_InvalidUrlPreservesCurrentValues`（保存入口）が分担する。 |
| URLの材料化とDB原値 | `PlaylistWorkspaceViewModel.DetailEditing` | [`PlaylistUrlCompletionTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlCompletionTests.cs): ローカル表での材料化、外部同期表とmemo保存での非材料化。 |
| 項目の題名の永続化 | [`LR2SongDB`](../../../BeMusicSeeker/Models/LR2/LR2SongDB.cs) | [`Lr2PlaylistEntryPersistenceTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/Lr2PlaylistEntryPersistenceTests.cs)。 |
| 参照の区分の多重度・空表示・BMT SORT・確定範囲と局所更新 | [`BmsLibraryPlaylistReferenceOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/BmsLibraryPlaylistReferenceOwner.cs)、[`PlaylistReferenceIndex`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistReferenceIndex.cs) | [`BmsLibraryPlaylistReferenceServiceTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsLibraryPlaylistReferenceServiceTests.cs): 件数0→1→2→1→0、重複を含む表の置換・再適用とその後の増減、MD5の空表示とSHA-256への移行、表の順序・0・負値・欠損、背景16件と128件での処理量。`ReferenceRevision_DoesNotWaitForHeaderMutationLock`: 更新中も別スレッドが旧版を待たずに読めること。`ReferenceCommits_TrackMultiplicityAndRetainEveryCommitBoundary`: 確定結果との一致・無変更での不変・配送前の公開。`ReferenceQueue_PreservesGroupedCommitAcrossCatalogResetAndLegacyClear`: カタログのリセットだけでは版を進めないこと。失敗時の版の公開は静的確認。実登録・外部再取得からの参照結果は `BmsPlaylistMigrationAndRegistrationTests`・`BmsPlaylistExternalReloadTests` が分担する。操作から表示までの局所性は [`PlaylistCatalogViewChangeTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistCatalogViewChangeTests.cs) / [`PlaylistCatalogViewChangeTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistCatalogViewChangeTests.cs) が分担する。 |
| JSON出力の保存先の判定・専用画面・副作用前の拒否 | [`PlaylistJsonExportDialogViewModel`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistJsonExportDialogViewModel.cs)、[`PlaylistJsonExportDialog`](../../../BeMusicSeeker/Views/Dialogs/PlaylistJsonExportDialog.xaml)、[`PlaylistWorkspaceViewModel.PlaylistExport`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistExport.cs) | [`PlaylistJsonExportDialogViewModelTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistJsonExportDialogViewModelTests.cs): 未入力・正規化後の同一・別ディレクトリ。[`PlaylistJsonExportDialogTests`](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistJsonExportDialogTests.cs): 入力・説明・ボタンの有効化・確定の画面接続。[`PlaylistWorkspacePersistenceCommandTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs): 保存入口での無効な先と取消で、ファイル・DB・正本が変わらないこと。 |
| JSON出力のデータ参照・既存参照の優先・正本の保持 | [`PlaylistWorkspaceViewModel.PlaylistExport`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistExport.cs)、`BMSTable.HeaderToJson` | `PlaylistWorkspacePersistenceCommandTests.PlaylistWorkspaceExportPlaylistTableAsync_WritesJsonAndPreservesDataUrl`: 同じディレクトリ・別ディレクトリの同名・予約文字で、出力した参照が選んだデータへ解決されること。[`PlaylistWorkspacePersistenceCommandTests`（Compatibility）](../../../tests/BeMusicSeeker.Compatibility.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs) の `PlaylistWorkspaceExportPlaylistTableAsync_DifferentDriveWritesAbsoluteFileReference`: 別ドライブでの `file:` の絶対URI。`PlaylistWorkspaceExportPlaylistTableAsync_PreservesExistingDataReference`: 既存の非空参照の優先と、シリアライズ中・終端後の正本URLの保持。 |
| JSON出力の旧内容の保全・書込み順・部分状態と通知の故障 | [`PlaylistWorkspaceViewModel.PlaylistExport`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistExport.cs)、[`AtomicFileWriter`](../../../BeMusicSeeker/Models/Utils/FileOperations/AtomicFileWriter.cs) | [`PlaylistWorkspacePersistenceCommandTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs): 置換を失敗させ、新ヘッダーと旧データ、旧ヘッダーと未着手のデータ、初回失敗で不完全なファイルがないこと。元原因・段階・保存先、部分失敗の通知、表示・診断の故障後の終端と次の出力。一時ファイルの細かな失敗と主原因・残存パスの保持は [`AtomicFileWriterTests`](../../../tests/BeMusicSeeker.Core.Tests/FileOperations/AtomicFileWriterTests.cs) が分担する。 |
| 見出し・項目の型と不正なJSONの失敗 | [`BMSTable`](../../../BeMusicSeeker/Models/Playlist/BMSTable.cs) | [`BMSTableLoadTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BMSTableLoadTests.cs)。 |
| JSON日時の文法・tick・診断・取込み経路 | [`PlaylistJsonDate`](../../../BeMusicSeeker/Models/Playlist/PlaylistJsonDate.cs)、`BMSTable`、`BMSTableEntry`、`PlaylistExternalSyncOwner` | `BMSTableLoadTests` の `LoadJson_PreservesFixedGrammarTicksAndOffset`、`LoadJson_CompatibleAcceptsOnlyUnambiguousAdditionalDates`、`LoadJson_CompatibleOmitsInvalidDatesWithoutDroppingRows`、`LoadJson_CompatibleDateGrammarIsIndependentOfCultureAndCalendar`、`LoadJson_DateWarningsKeepEveryDecodedValueAndOriginalHashes`: 文法・トークン・文化圏・元の値の集約・独立したハッシュ。`PlaylistWorkspaceExternalSourceTests.TryStartPlaylistImport_ReadsDatesAcrossSources` は各経路の初回登録とDBを、`BMSTableLoadTests.LoadJson_UnixSecondsAndUpdatePriority` と `LoadJson_UnixSecondsRequireRepresentableLocalTime` はUnix秒の上下限と更新日時の優先順を確認する。`TryStartPlaylistImport_NewExternalTablePreservesFourDigitAddDateInDatabase`: 通常名・空名の登録とDBの1tick。 |
| 登録済みの表の同期・再取得・外部属性の初期化での日時 | `PlaylistExternalSyncOwner`、`PlaylistWorkspaceViewModel.PlaylistSummaryBulkEdit` | `PlaylistExternalFailureBoundaryTests.ExternalSync_CompatibleDatesPreserveAdoptedRowsAndLocalState`: 全行・DB・旧ローカル値の保持と、STATUS・結果記録を失敗にしないこと。`ExternalLoad_CompatibleDateWarningsUseExistingPortWithoutFailure`: 診断窓口とログの故障。`BmsPlaylistExternalReloadTests.ReloadPlaylistTargetsAsync_InvalidDatesKeepLocalValuesAndSkipUnchangedWrites`: ハッシュ初期化での日時の維持と、同じ原文での無書込み。`PlaylistSummaryBulkEditTests.BulkExternalProperties_InvalidOptionalDatesStillInitializeNameAndSymbol`: 外部属性の初期化。BMTの境界は[Table URL取込みの対応表](table-url-import.md#実装とテストの対応)が分担する。 |
| SQLバックアップの値・型・所属と旧世代の保全 | [`LR2SongDBExtended`](../../../BeMusicSeeker/Models/LR2/LR2SongDBExtended.cs)、[`PlaylistPersistenceRepository`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistPersistenceRepository.cs) | [`PlaylistSchemaMigrationTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistSchemaMigrationTests.cs): 三表の往復、二つの文化圏、途中のSQL失敗、対象外の表の保全。 |
| バックアップの公開結果と任意通知、復元の終了許可 | [`PlaylistWorkspaceViewModel.PlaylistBackup`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistBackup.cs)、[`PlaylistWorkspaceViewModel.PlaylistRestore`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistRestore.cs) | [`PlaylistWorkspacePersistenceCommandTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs) / [`PlaylistWorkspacePersistenceCommandTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs) の `PlaylistWorkspaceBackupPlaylistAsync_PublishesSuccessWarningAndFailureReceipts`: 既存内容の保護と結果通知。`PlaylistWorkspaceRestorePlaylistBackupAsync_AwaitsUiCompletionAndRejectsCompetingWrites`: 必須UIの終端、通知前のP解放、任意のURL補完の予約の失敗。`PlaylistWorkspaceRestorePlaylistBackupAsync_UiApplyFailureKeepsCommittedDatabaseAndOldCollection`: 確定後の失敗と終了の拒否。`PlaylistWorkspaceRestorePlaylistBackupAsync_RollsBackInvalidDumpAndReleasesLock`: 不正なSQLの巻戻しと次の保存。`PlaylistWorkspaceRestorePlaylistBackupAsync_ReportsReadFailureWithoutAuthorizingExit`: 読取り失敗後の保持、終了不可、通知前のLとPの解放。画面のボタンと閉鎖は[設定画面の対応表](../runtime/settings.md#実装とテストの対応)が分担する。 復元の失敗で BMT 出力の失敗が先に集まっていても、復元の失敗の通知を補い、BMT の警告と両方を表示すること: [PlaylistWorkspacePersistenceCommandTests（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs) の `PlaylistRestore_BmtOutputFailureDoesNotSuppressTheRestoreFailureNotice` |
| 復元の排他・DB待機・UI完了・準備失敗 | [`BMSPlaylist`](../../../BeMusicSeeker/Models/Playlist/BMSPlaylist.cs) | [`BmsPlaylistPersistenceLifecycleTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistPersistenceLifecycleTests.cs) / [`BmsPlaylistPersistenceLifecycleTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistPersistenceLifecycleTests.cs)、[`BmsPlaylistMigrationAndRegistrationTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistMigrationAndRegistrationTests.cs) / [`BmsPlaylistMigrationAndRegistrationTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistMigrationAndRegistrationTests.cs)、[`PlaylistWorkspacePersistenceCommandTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs) / [`PlaylistWorkspacePersistenceCommandTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs)。 |
| 復元から新しい正本・表示・必須出力と次の保存 | `BMSPlaylist`、`PlaylistWorkspaceViewModel`、`PlaylistPropertySaveService` | `PlaylistWorkspacePersistenceCommandTests.PlaylistWorkspaceRestorePlaylistBackupAsync_ReplacesTablesAndPublishesSuccess`: SQL復元後の正本・ツリー・サマリー・項目の読込みと、必要なLR2・BMT出力。次の編集の保存のDB読戻しと、別の表・`song`・利用者の表・管理外ファイルの保持。 |
| 復元時の旧配置の整理と出力の作り直し | `BMSPlaylist`、`PlaylistCustomFolderOutputMaintenanceOwner` | `BmsPlaylistPersistenceLifecycleTests.PlaylistRestore_CleansPreviousLocationsAndProtectsCurrentPlacement`: 配置・種類の条件と復元直後の物理出力・行。`PlaylistRestore_StandalonePreservesExistingFilesAndFolderRows`: スタンドアロンでのファイル・全行の不変。`PlaylistRestore_RebuildsCurrentOutputAfterPrefixOnlyChange`: 接頭辞だけを変えた表の復元後に、生成した検索条件が復元済みの項目を返すこと。`PlaylistWorkspacePersistenceCommandTests.PlaylistRestore_PreviousCleanupFailureWarnsWithoutBlockingReadinessOrExit`: 整理の失敗で警告し、利用可能性と受付の解放を保ち、過去の整理を再開しないこと。 |
| SQL復元の実アプリでの代表 | 設定画面、`BMSPlaylist` | [`RecoveryScenarioTests.PlaylistSql_RestorePublishesAAndExits_PreservesUnselectedB`](../../../tests/BeMusicSeeker.Scenarios.Tests/Recovery/RecoveryScenarioTests.cs): 設定画面の保存・復元、必要なDB・LR2出力、終了と別プロセスでの読戻しで、三表の全列値・型、生成したフォルダSQL、対象外の設定・`song` 利用者列・未知の表・スコア・譜面の保持。取消・拒否・失敗などの条件表は下位のテストに残す。 |
| 日常の保存操作の実アプリでの代表 | プレイリストの通常操作 | [`PlaylistDailyScenarioTests.PlaylistAndSettings_RealOperationsPersistAcrossNewProcess`](../../../tests/BeMusicSeeker.Scenarios.Tests/Playlist/PlaylistDailyScenarioTests.cs): 外部同期ONの表の取込みとMEMOの保存、ローカル表の作成・項目追加・Level・MEMO・フォルダの作成・改名・移動・順序、JSONの二ファイル出力を、同じディレクトリの `Sc09PlaylistOracle` の独立したSQLite・JSON・設定の読取りで照合し、別プロセスでも同じIDと値を確認する。下位の条件表はこの代表へ重複させない。 |

## 関連資料

[LR2出力](lr2-custom-folders.md)、[BMT出力](bmt-export.md)、[プロパティ画面](../ui/playlist-properties.md)、[データと索引](../core/data-and-indexes.md)を参照します。
