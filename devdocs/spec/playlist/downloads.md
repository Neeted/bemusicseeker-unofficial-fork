# URL・外部APIからの取得と導入引渡し

## 目的と適用範囲

プレイリスト詳細の本体・差分URL、または譜面MD5からファイルを取得し、一回の導入要求へまとめて渡す契約を定めます。

## 用語

[共通用語集](../glossary.md)に従います。

## 仕様

### 受付とURIの境界

取得は変更不能入力の確保です。導入との受付分離は[競合ポリシー](../core/operation-concurrency-policy.md#音声と独立した読取り)に従います。取得した全ファイルのパスとその所有情報を一つの導入要求にまとめ、導入の受付へ一度渡します。未受理なら導入不可の警告を一度表示し、導入の予約、ブラウザー代替、自動再試行へは変換しません。取得成功と導入受理・確定を別々に報告します。

アプリが所有する一時保存領域は、未受理のとき要求が一回だけ回収し、取得処理は回収の終端を待ちます。受理した入力の寿命は待ち行列へ移します。導入開始前の取消・世代退役でも、未消費の入力の回収と待ち行列が空になるまでを待ちます。導入開始直前に導入側へ所有権を移し、その後は[導入側の保全・回収規則](../core/managed-temp-files.md#削除の時機)に従います。取得処理の終端では無条件に削除しません。

導入先の推定後も保留に残る単体譜面は、保留理由によらずファイルとその内容を保持し、後の明示的な手動導入に使えます。導入が入力を使い終えることは、保留入力の寿命の終端ではありません。持込み入力や利用者が指定した保存物へは、削除を広げません。

初期URI、HTTP転送後の最終URI、HTML/JSONから辿る各URIはHTTP(S)だけを許可します。ローカルパス、UNC、`file:`、FTP、独自スキームは入力エラーとして取得・一時保存・ブラウザー代替・登録を始めません。これは保存済み表の外部同期元がローカルパスを扱う契約とは別です。

### 単体URLと複数行

右クリックの「本体URLをブラウザで開く」「差分URLをブラウザで開く」は、有効行が1行なら指定列の元の絶対HTTP(S) URLをブラウザーで一度開きます。`AutoInstall` に依存せず、取得用の共有URLの正規化、通信、一時保存、導入、確認、取得進捗、ツリー展開は始めません。0行、空・相対・非HTTP(S) URLは無作用です。ブラウザーの起動は既存のUI配送を使ってその終端を待ち、起動・配送の失敗は呼出元の通知経路へ返します。取得中の入口抑止とメニュー可否は維持します。

URLセルクリックの単体操作は、`AutoInstall` が有効で起動時ファイル検査を省略していなければ、自動取得を先に試みます。対応ファイルを得たら導入へ渡します。サイズ上限超過と不対応スキーム、導入未受理ではブラウザーを開きません。自動取得条件を満たさない場合も、通常取得失敗や未対応ページの場合も、許可済みHTTP(S)の元URLをブラウザーで開きます。

有効行が2行以上の右クリックは「選択中の本体URLを取り込む」「選択中の差分URLを取り込む」となり、開始時の行を固定し、選んだ列だけを使います。空・非絶対URI・非プレイリスト行を除き、URL文字列の完全一致で重複を除きます。重複除去後が1URLでも複数行の確認・一括取得として扱います。解決後はDrive/MediaFireのファイルID、その他はフラグメントを除いた正規化URIで同じ実体を除きます。

開始前に確認し、50件以上では一時領域の空き容量と取得・展開時間、本体が大きくなりやすい点を追加警告します。逐次取得して進捗を表示し、取消後は新しいURLを開始しません。進行中の接続・HTML読取り・保存にも取消を渡し、実処理が観測して終わるまで待ちます。

取消までに取得したファイルも共通受付へまとめて渡します。一括取得ではブラウザーを開かず、要ブラウザー・取消未処理を件数で示します。結果の成功件数はダウンロード成功であり、解凍・譜面検出・導入確定の件数ではありません。導入拒否の警告と取得結果を混ぜません。

引渡し後の入力の寿命は[導入後の入力の寿命](../library/drop-install.md#導入後の入力の寿命)と[一時ファイル](../core/managed-temp-files.md)を参照します。

### 外部APIによる候補取得

「外部APIから入手先を探す」はURL欄でなくMD5を使います。開始時の選択行から、表のMD5、なければ解決した譜面の有効なMD5を選びます。32桁の16進数だけを許可し、空フォルダ用の仮MD5を除き、大小文字を無視して選択順に重複除去します。対象なしは警告、同じ取得機能の実行中は未開始とします。導入中でも取得そのものは可能で、引渡し時の受理を別に判定します。

毎回、外部へMD5を送ること、再配布許諾が不明な場合があること、作者・正規配布元を優先すべきこと、一時容量・時間、本体パッケージ取得後は必要に応じて保留画面から統合することを確認します。

このメニューはMD5ごとに、まずGingerの `https://gingerrush.com/download/package/{md5}` で `downloadURL` を照会します。候補なし・取得失敗ならKonmaiの `https://bms.alvorna.com/api/hash?md5={md5}` へ進み、成功応答の `data.song_url` を使います。配布先の応答から対応ファイルを直接保存できた時点で、そのMD5の処理を終えます。共有ページのHTMLは解決しません。

同じ操作内の成功済み・失敗済みURLは再取得せず、次回操作へその状態を持ち越しません。MD5ごとに逐次処理し、取消後は新しい問合せ・取得を始めません。取得済みファイルは通常と同じ導入受付へ渡します。結果は対象数、成功、候補なし、成功済み重複、失敗済み重複、サイズ上限、対象外、失敗、取消を区別します。

### 収集サービスの取得元と候補

`PlaylistExternalPackageLookupService.LookupCandidatesAsync` は、指定した取得元について、対象譜面の候補URLとその役割を返します。収集用のページ解析は、その候補の応答から作品の配布リンクや難度表を解決します。

| 取得元 | 問合せ先と候補 |
| --- | --- |
| GingerRush | `https://gingerrush.com/api/v1/files/package/{md5}` の `downloadURL` をパッケージ候補にする。配布停止の応答は採用しない。`songs[].md5` から32桁の16進MD5だけを正規化し、重複を除いた同梱候補を得る。 |
| Konmai | `https://bms.alvorna.com/api/hash?md5={md5}` の成功応答にある `data.song_url` をパッケージ候補にする。 |
| 行URL | 選択行が示す本体URLと差分URLを、それぞれ本体と差分の候補にする。 |
| BMS SEARCH | `https://api.bmssearch.net/v1/patterns/{md5}` に `file.hashMd5` があれば対象と照合し、直下の `downloads[].url` を差分候補にする。`bms.id` があれば `/v1/bmses/{id}` を照会し、応答に `id` があれば一致を確認してから作品の `downloads[].url` を本体候補にする。差分が省略されても作品を照会する。関連リンクや別作品は採用しない。 |
| LR2IR | `https://lr2ir.com/api/charts/{md5}` の `chart.md5` があれば対象と照合し、`body_url` と `diff_url` をそれぞれ本体と差分の候補にする。 |

APIや行に明示されたHTTP(S)の候補は拡張子で限定せず、配布物か共有ページかは取得応答で判定します。メタAPIの本文は宣言長・展開後の実長ともに2 MiBまでです。明示照会ごとに、送信開始から本文完了までクライアント生成時の既定期限（本番30秒）を適用します。期限切れと利用者取消は区別し、どちらも本文の読取りが終わって応答を解放するまで待ちます。404ではその照会から候補を得られなかったものとし、429・503等は応答コードと実応答URIを持つ通信失敗として扱います。APIの明示照会ごとに送信可否を確認し、後続照会を停止しても読取り済みの候補は保持します。

### ファイル判定と上限

対応譜面は `.bme`、`.bms`、`.bml`、`.pms`、`.bmson`、アーカイブは `.zip`、`.7z`、`.rar`、`.lzh` です。保存名は `Content-Disposition` を最優先とし、その指定がなければ、対応する名前を持つ最終応答のURI、`Location`、要求URIの順に求めます。元URLのクエリの有無で優先を変えません。最終応答のURIの名前が無効なら `Location`、`Location` の名前も無効なら要求URIの名前を使います。取得済み応答の候補だけを使い、名前を得るための追加通信や拡張子の推測は行いません。既知の共有ページでは末尾の拡張子よりページ解決を優先します。HTML型の応答をアーカイブとして保存しません。

`Content-Length=0` は要ブラウザー、宣言長または実コピー量が1ファイル上限（既定512 MiB、設定で1〜16384 MiB）を超えた場合はサイズ上限です。宣言長と実コピー量はそれぞれ独立に判定し、どちらも上限ちょうどは許可します。宣言長で拒否する場合は書込みを始めず、拒否した取得物は残しません。共有ページのHTML解析は、1ファイル上限と独立に2 MiBまでで、宣言長が2 MiB以下ならその上限が小さくても解決します。`filename*` をRFC 5987として優先し、`filename` がUTF-8をLatin-1として読んだ文字化けなら復元します。URIの名前はパーセント復号します。

### URL正規化と共有ページ

| 対象 | 処理 |
| --- | --- |
| Driveの `file/d/{id}`、`open?id=`、Docsの `uc?id=` | `drive.usercontent.google.com/download?id={id}&export=download` へ変換する。元URLの `resourcekey` は不透明なクエリ値として保持し、最初の取得要求から渡す。既存downloadにも `export=download` を付け、キーと確認用クエリを保持する。 |
| Dropbox | `/scl/fi/` に `dl=1` を設定し、旧直リンクは `dl.dropboxusercontent.com` へ変換する。 |
| OneDrive | `onedrive.live.com/redir` を `download` へ変換する。 |
| Pixeldrain | `pixeldrain.com` と `www.pixeldrain.com` の共有パス `/u/{id}` を `https://pixeldrain.com/api/file/{id}` へ変換する。ファイルIDの大小文字を保持し、別ホストや複数のパス要素をIDとみなさない。 |

正規化できない場合は元の許可済みURLを使います。

Driveのキーは一度復号した値をクエリ値として符号化し、繰り返し正規化しても欠落・二重符号化させません。[Googleのresource key仕様](https://developers.google.com/workspace/drive/api/guides/resource-keys)にある、キーが必要なリンク共有ファイルの取得条件を保ちます。キーのないURLへの推測や再試行は追加しません。

取得実体の比較ではscheme/hostの大小文字を正規化し、fragmentを除きます。HTTPのpath/query（キーと値）とDrive/MediaFireの不透明なファイルIDは大小文字を保持し、有意な差がある別内容を省略しません。同じ共有ファイルは対応済みの共有URL・直接URLや揮発tokenの別表記でも重複保存しません。MD5の重複除去やWindowsパスの比較とは別の契約です。

通常一括・外部API一括の成功済み集合、外部APIの失敗済み集合、共有ページの循環、venueの非CORE除外に同じ大小文字の意味を使います。先行失敗はcaseが異なる別実体を塞がず、同じ失敗実体は操作内で再取得しません。循環にはfragmentを除いたURI全体を使い、確認フォーム等に必要なquery遷移を保ちます。成功・失敗・非CORE除外には共有ファイルID等の実体キーを使います。比較のための通信・再試行・操作をまたぐキャッシュは追加しません。

取得済みのHTMLとJSONは、構造として解析します。文字コードは、BOM、有効なHTTPの `charset`、本文先頭の `meta`、UTF-8の順に決めます。不明な `charset` は `meta` へ進み、`http-equiv` のShift-JISも扱います。属性とJSON文字列は一回だけ復号し、解析器に通信を委ねません。

当該作品の配布候補とそのscheme検査は同じ集合を使います。無関係な `mailto` や `javascript` を理由に、取得や元ページへのブラウザー代替を拒否しません。通常のURL取得では、本体候補が非HTTPだけなら入力エラーとし、非HTTPへ要求しません。対応候補を選んで通信を開始した後は別候補へ再試行しません。外部取得元からの収集では、同じ配布構造が示す複数のHTTP(S)ミラーを掲載順に候補とします。

| HTMLの取得元 | 解決方法と制限 |
| --- | --- |
| Google Drive / usercontent | `download-form` のGETフォームとhidden入力。actionはDrive系ホストのHTTP(S)だけ。 |
| MediaFire | `downloadButton` または `popsok` のリンク。MediaFire自身またはそのサブドメインだけ。 |
| `manbow.nothing.sh/event.cgi` | 大小文字・空白を正規化したDownloadAddress見出しの隣接配布セル。通常URL取得は先頭のリンクと後続の明示本体ミラーのうち、従来の解決条件に合う先頭候補を使う。省略タグでも次項目へ探索を広げない。 |
| `venue.bmssearch.net` の末尾が数値の作品ページ | 埋込みの `type: CORE` の `downloadURL` またはリンク。イベント全体の `packages` を除き、リンク経由でも復活させない。 |
| `bmssearch.net/bmses/` | 埋込みの `downloads[].url` またはリンク。 |

通常のURL取得では後二者の解決先を直接アーカイブまたは既知の共有ページに限定し、他の作品・会場ページへ再帰しません。再帰は最大4段、フラグメントを除いたURIで循環を止めます。解決先にも同じURI・サイズ・ファイル判定を適用します。

収集ではvenue・BMS SEARCHの当該作品の明示配布欄に加え、ManbowのDownloadAddress欄の本体・明示ミラーも、拡張子やホストを問わずHTTP(S)候補とします。Manbowでは取得先の `href` を持つアンカーをリンクとして扱います。リンク本文と同じ行の説明から追加BGA・差分（英語では単語 `DIFF`）などを除き、残った先頭の本体と後続の明示本体ミラーを掲載順に選びます。リンクの直前にある説明はそのリンクに、行末にある後置の説明は直前のリンクに適用します。同じ行の二つのリンクに挟まれた説明は後ろのリンクに属します。差分候補からこのページに到達しても解決先は本体とし、パッケージ候補から到達した場合は対象譜面の実照合を要するパッケージの役割を保ちます。Driveのフォルダは候補から外します。識別子なしの旧埋込みや旧anchorには従来の解決先条件を適用します。

Driveフォルダ、JavaScript操作、CAPTCHA、ログイン、同意フォーム、ブラウザーの取得イベントが必要な配布元は自動解決しません。埋込み解析は現在の形式に依存し、形式変更を成功と推定しません。

venueはURLのaliasとnumberに一致するbms.downloadLinksのCORE、BMS SEARCHはURLの作品IDに一致しdownloads[].urlを持つ完全データを使います。同ID省略形・relatedLinks・別作品・イベントpackagesは除きます。当該配布構造が読めたら除外物をanchorで復活させません。収集では、BMS SEARCHの作品IDとタイトルを持つ省略形だけがある場合も、関連リンクや任意のanchorを配布候補に加えません。既知Next文字列を文書順に連結し、通常JSONレコードだけを読み、I/HL等や汎用Flight参照解決は扱いません。純JSONとHTMLの埋込みJSONはそれぞれ一度だけ読み、配布候補の掲載順を保ちます。識別子なしの旧埋込みとanchorだけの既存入力は維持します。

既知の作品・共有ページでは、そのページ専用の配布構造から候補を取得します。それ以外の一般HTMLでは、作者が明示した `meta[name=bmstable]` の `content` を難度表ヘッダーとして読みます。`data_url` の指す表を一度解析してMD5で索引化し、対象MD5に一致する行の `url` を本体、`url_diff` を差分とします。HTML、ヘッダー、表データの各段で、相対参照はその応答の最終URIから解決します。作者HTMLの任意リンクは候補にしません。

venueの作品ページにある `bndlr://manifest/bms?url=...` では、同じ作品に対応するvenueのマニフェストだけを読みます。v1の `resources` のうち `type=core` は本体、`type=diff` は差分として、応答の最終URIから `url` を解決します。作品識別情報があるvenueとBMS SEARCHのページでは、別作品や紐付けのないanchorを採用しません。作品の配布構造が示す本体・差分の役割を使います。パッケージ候補から作品ページとマニフェストを解決する場合は、対象譜面が含まれることを作品の一致だけから判断できないため、パッケージの役割を維持します。対象MD5に一致した難度表の行では行が示す本体・差分の役割を使います。

### URL本文の無受信期限と終了

単発・一括・外部API候補のURL取得は、ヘッダー受信まで設定の応答待ち時間（既定30秒、5〜600秒）を使い、共有ページを解決した後の2本目以降の要求にも同じ値を使います。時間切れは通常失敗で、利用者取消にしません。本文は各読取りに同じ秒数の無受信期限を設け、受信するたびに更新し、ヘッダー待ちの期限を持ち越しません。1ファイル上限と応答待ち時間は操作の開始時の設定値を最後まで使い、設定を変えた後の次の操作から新しい値を使います。総転送時間、ローカル書込み、解析はこの無受信期限に含めません。単発取得も進捗行から取消できます。利用者・終了の取消を通常失敗やブラウザー代替へ変換せず、遅延Dispatcher配送でも取消を再確認します。

取得表示と新規取得の抑止は導入引渡し待ちの前に終了し、先行要求の導入待ち中に次の取得を許可します。終了では、その表示状態とは別に、取得開始から導入引渡し・未受理入力の回収までの全処理を取り消して回収します。応答・一時入力・受付は、実際のI/Oと必要な後片付けが終わるまで保持します。

### 外部表の転送と相対参照

外部難度表は、取得したHTMLの実最終URIから相対headerを、headerの実最終URIから相対dataを、dataの実最終URIから相対entry本体・差分を解決します。各文書の論理取得回数を維持し、参照先の確認のための追加通信、HTMLの再帰探索、拡張子推測は行いません。

利用者の同期元と保存後の参照の扱いは[外部取得と公開の境界](storage-and-export.md#外部取得と公開の境界)に従います。必要BMTにも実data基準を渡し、変更回の生成と次回の同入力省略は[BMTの管理台帳](bmt-export.md#管理台帳と未変更判定)に従います。取得済み本文だけを解析し、HTTP転送があっても以下の本文上限、要求期限、取消と応答解放、失敗時の旧表保持を維持します。

### 外部表の本文上限

外部難度表はHTMLを設定のHTML上限（既定10 MiB、1〜512 MiB）、header・data JSONを設定のJSON上限（既定100 MiB、1〜512 MiB）まで、文字列化・解析前に実展開済み本文バイト数で制限します。上限ちょうどは許可し、1バイト超過を拒否します。`Content-Length`、MIME、拡張子を根拠に上限を変えません。HTTP圧縮の展開後とローカル入力に同じ上限を適用します。

初回はBOMと既存の空白を除く先頭`{`または`[`をJSON候補、それ以外をHTMLとします。BOM・空白は累積量に含め、種別不明中はHTML上限とJSON上限の大きい方まで読みます。確定した時点で、それまでの累積量を該当する種別の上限と比較します（既定では、10 MiB超の空白後にJSONが始まれば100 MiB以内で許可し、HTMLと確定した場合は10 MiBと比較します）。HTML上限とJSON上限の大小関係は制約しません。JSON候補の不正入力をHTMLのmeta探索へ戻しません。取得失敗した対象の値・hash・更新日時・ローカル編集を保持し、独立した成功対象は反映します。URL導入の共有ページHTML 2 MiB・1ファイル上限とは別の制限です。

### 外部表の通信期限

外部難度表のHTML・header・dataの各HTTP要求は、送信開始から本文読取り完了まで、設定の取得期限（既定300秒、10〜3600秒）を総期限として使い、ローカルファイルには適用しません。同時に取得する表の数は設定（既定32、1〜64）を超えず、登録と再読込みの両方に適用します。取得期限・同時取得数・本文上限は操作の開始時の設定値を最後まで使います。表一覧APIは従来の300秒のままです。

要求期限は共有クライアントの設定を書き換えず、要求ごとに時計で計時します。期限を指定しない要求はクライアント生成時の既定期限を使い、ヘッダー待ちの時間切れは `TimeoutException` を内部例外に持つ `TaskCanceledException` です。通常の外部難度表のHTTP GETと汎用のフォームPOSTは、送信開始から本文読取り完了まで一つの要求期限と呼出し元の取消を使います。ヘッダー受信で期限を更新せず、本文 I/O を取り消してから応答・ストリームを破棄します。途中本文を成功で返しません。同じ全文読込み方式の同期GET・フォームPOST・テキストPOSTにも適用します。大容量取得、multipart送信、ストリームを返すAPIの期限とは区別します。

内蔵の推定表・リコメンド表は通信せず、[ローカル計算の契約](local-recommendations.md)に従います。一般の外部表取込み、URL補完、利用者のダウンロードの通信と取消は維持します。

### 失敗と事後通知の境界

通常の通信・本文I/O・入力形式の失敗は取得対象内で扱い、単体のブラウザー代替や外部APIの次候補という既存の条件を維持します。内部故障・資源不足・未解決の一時保存領域の回収は通常取得失敗へ変換せず、操作を止めて所有する入力を回収します。所有する取消し要求がない例外を利用者取消し件数へ加えません。

進捗、結果・受付拒否の案内、診断の失敗は局所で記録し、取得済みファイルの導入引渡しや取得結果へ戻しません。進捗は購読先ごとに分離し、他の購読先への終端通知を妨げません。開始確認、導入への引渡し、入力使用の実終端、必要な回収は任意通知ではありません。

取得途中の読取り・書込み失敗、サイズ超過、取消しでは、自分が作成した未完了ファイルを回収します。保存と応答の解放を終える前に取得成功を返しません。応答破棄で取得物を渡せなかった場合も回収し、回収自体が失敗した場合は元の取得失敗と未回収を隠しません。

### 任意のURL補完

補完元の取得前キャッシュと取得済み候補の代入前には、同じURI比較を使います。従来の絶対URI全体を `SafeUnescaped`・大小文字無視で比較する条件を維持した上で、HTTP(S)のpath/queryは通常文字を大小文字まで区別します。queryのキーと値も対象とし、有意な差がある取得元は実取得し、候補の差はURL1/2のランタイム値・実効値・正規の確定差分と表示へ反映します。同じ取得元は既存キャッシュを使い、比較のための通信や常時再取得は追加しません。

path/query内の実際の `%hh` は16進数字の大小文字だけを同一とし、`%2f` と `%2F` は同値、`%252f` と `%252F` の末尾の通常文字は別値です。従来の `SafeUnescaped` と同じく、非予約文字の `%53ong` と `Song` は同値、予約文字の `%2F` と `/`、query内の `%26` と `&` は別値として扱います。scheme/host、fragment/userinfoの大小文字だけの差、およびWindows file URIやその他の非HTTP URIの従来の同値条件は保ち、fragmentの実内容差は消しません。既存文字列の追加の復号・再エスケープや入力拒否は行いません。

通常補完では永続化済みURLを直接書き換えず、既存URL優先・上書き設定と明示保存時の材料化を維持します。TSVに同じMD5があればStellaより優先し、候補が同値なら不要な確定差分を作りません。空の取得元設定ではその取得元の候補を解除します。

補完元の通常の通信・ファイル読取り・JSON形式の失敗では、利用可能な既存補完を保持します。内部故障や資源不足を取得元不在へ読み替えず、予約された作業を失敗として終えます。モデルが所有する停止要求は取消しとして返し、退役した表へ結果を適用しません。

TSVとStellaの開始済み取得はともに終端まで待ちます。複数の取得元が失敗した場合の元例外はその合流で診断し、UI用に保持しません。診断故障は予約、キャッシュ適用、必須参照更新の成否を変えません。既存の同一取得元キャッシュと明示要求による再取得を維持し、自動再試行は追加しません。

### 診断と検証境界

`playlist_url_download` と `playlist_external_package_lookup` で解決、対象外、重複、サイズ、保存、失敗、取消を記録します。引渡し後の展開は `auto_install extract_start` / `extract_done` / `extract_failed` に対象、展開先、項目数、経過時間を記録します。

通信期限のテストは、要求ごとのHTTPクライアントと時計の差替えで、送信・ヘッダー・本文の到達を観測しながら時計を進めます。実時間の競争ではなく、実際の読取りの取消とストリームの解放を確認します。切断の確認は後片付けより先に行い、試験側の接続終了を成功に数えません。共有設定やグローバルな時計は変更しません。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 単体右クリックの元URL配送と取得なし | `PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | `PlaylistUrlAcquisitionOwnershipTests.ContextMenuSingleUrl_*` は本体・差分、自動導入ON/OFF、元の共有URL、UI配送一回、取得・保存・導入等の無作用、空・不正入力、配送待機を確認する。起動・配送の例外伝播は `BrowserFallbackSinkExceptionIsNotSuppressed` / `BrowserFallbackPresentationFailureIsPropagatedThroughAwaitableScheduler` でセルクリックと分担する。 |
| 複数行の重複除去と取得中抑止、セルクリックの維持 | 同上 | `ContextMenuDuplicateRows_ConfirmsAndImportsOnceWithoutBrowser` は同じURLの別二行で確認前未取得・一回取得と引渡しを確認する。既存の取消・入力所有権・二取得物の集約は維持する。`PlaylistUrlContextMenuAvailability_DisablesActionsWhileDownloading` は通信待機中の単体右クリックも抑止し、`WorkspaceSizeLimitDoesNotBrowserFallback` は宣言サイズ超過を小さい応答で確認する。 |
| 実メニューの表示とセル・右クリックの別配送 | `MainWindowPlaylistWorkspaceTerminals`、`MainWindow` | `MainWindowPlaylistWorkspaceWpfTests.PlaylistUrlBulkImport_IsOwnedByWorkspaceAndShellForwarded` は通常・未所持の実メニューの表示・Click、単体・複数行の固定行と列区分、選択外行、セルの別入口への配送を確認する。辞書整合は `LocalizationResourceParityTests`、取得用URL正規化は `MainWindowContextMenuResourceTests` に分担する。 |
| 進捗・結果・診断の失敗、通常通信と内部故障、未引渡し入力の回収 | `PlaylistWorkspaceViewModel.PlaylistUrlAcquisition`、`PlaylistUrlAcquisitionWorkflow`、`PlaylistExternalPackageLookupService` | `PlaylistUrlAcquisitionOwnershipTests` の単体・一括引渡し、結果表示失敗後の次要求、`DownloadFailureReclaimsUnpublishedInputAndPreservesUnresolvedCleanup`、`PlaylistExternalPackageLookupServiceTests` の通常期限切れ・内部故障・回収不能。確認失敗と導入利用終端の既存保証を維持する。 |
| URI境界・共有ページ・サイズ・保存 | [`PlaylistUrlAcquisitionWorkflow`](../../../BeMusicSeeker/Models/Playlist/PlaylistUrlAcquisitionWorkflow.cs) | [`PlaylistUrlAcquisitionOwnershipTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) / [`PlaylistUrlAcquisitionOwnershipTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) |
| Content-Dispositionと有効な最終URI・Location・元URIの保存名優先、query非依存 | `PlaylistUrlAcquisitionWorkflow.ResolveDownloadedArchiveFileName` | `DownloadCandidate_ChoosesResponseFileNameAndPreservesExactBytes` は9条件でheader優先、queryなし/あり、有効な元名より最終名の優先、最終名無効時のfallback、HTTP 200のLocation競合と無効名を実保存のbasename・拡張子・完全bytes、一回の取得・書込みで確認する。全対応種別は `DownloadCandidate_SupportedChartAndArchiveNamesWriteExactBasenameExtensionAndBytes`、filename*・文字化け復元は `MainWindowContextMenuResourceTests.PlaylistUrlDownload_ResolvesContentDispositionFileName` が分担する。 |
| queryなしURLの実HTTP転送から保存・一回の導入引渡し | `PlaylistUrlAcquisitionWorkflow`、`PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | `SingleRedirectedPackage_UsesFinalNameAndInstallSinkBeforeTreeExpansionPresentation` は `/download/123`→`/song.zip` の実HTTP→実保存→sinkを通し、各request target一件、最終名・完全bytes、変更不能snapshot、sink→展開、進捗終端、ブラウザーなし、受理後保持を確認する。進捗・診断故障の有無でも同じ結果を保つ。応答解放中の取消と導入の実所有・利用終端は下記の既存ケースへ分担する。 |
| path caseの二本文の実取得と一回引渡し、通知故障時の保持 | `PlaylistUrlAcquisitionWorkflow`、`PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | `BulkDownloadedPackages_UsesCopiedInstallSnapshotBeforeTreeExpansionAndSummary` は同じoriginのpath caseだけ違う二URLを実HTTP→実保存→sinkへ通し、request target、別path・別本文、変更不能snapshot、sink→展開→summary、進捗終端、受理後保持を確認する。 |
| Driveのresourcekeyを保持する正規化・初回要求・保存と導入引渡し | `PlaylistUrlAcquisitionWorkflow.NormalizeDownloadUri`、`PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | `MainWindowContextMenuResourceTests.PlaylistUrlDownload_NormalizesCloudStorageShareUrls` は四形式・キー有無・予約文字・繰返し正規化を確認し、`PlaylistUrlDownload_ResolvesKnownSharedDownloadPages` は確認フォームのhidden値を分担する。`PlaylistUrlAcquisitionOwnershipTests.GoogleDriveResourceKey_FirstRequestSavesAndHandsOffFromSingleAndBulk` はセルと設定非依存の複数行本体取得から初回gateway要求・完全な保存bytes・一回の導入引渡しを確認する。HTTP転送自体と実WPF配送は既存の各代表へ分担する。 |
| queryキー/値・共有IDの有意なcaseと同実体抑止 | `PlaylistUrlAcquisitionWorkflow.CreatePlaylistUrlDownloadKey`、`DownloadCandidateAsync` | `DownloadCandidate_PreservesSignificantUrlCaseAndSuppressesSameFile` はqueryキー/値、Drive/MediaFire IDを別本文・実書込みで区別し、scheme/host/fragment・共有別表記・resourcekeyや揮発tokenの差は一保存へ抑止する。 |
| 循環と非CORE除外でのcase保持 | `PlaylistUrlAcquisitionWorkflow` | `DownloadCandidate_SharedPageDistinguishesCaseAndStopsFragmentCycle` はcase別ページの実保存とfragment循環の早期停止を要求順で区別する。`DownloadCandidate_NonCoreExclusionPreservesCaseDistinctAnchor` は同じ非COREの表記違いを除外し、case別anchorだけを取得・保存する。 |
| 作品の配布構造に一致する候補の採用 | `PlaylistUrlAcquisitionWorkflow` | `PlaylistUrlAcquisitionOwnershipTests.DownloadCandidate_SelectsOnlyCurrentWorkDistribution` と既存の共有ページのケース。 |
| 収集候補の取得元・役割・対象照合とHTTPの失敗 | `PlaylistExternalPackageLookupService.LookupCandidatesAsync`、`AppPlaylistExternalPackageLookupHttpClient.GetStringAsync` | [`PlaylistCollectionLookupTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistCollectionLookupTests.cs) は取得元ごとの照会先、対象・役割、送信抑止、応答コードとメタ本文上限を確認する。手動時計と保留中の本文を使い、総期限と利用者取消の区別、読取り終端と応答解放を確認する。 |
| 収集向けの共有ページ、作者表、venueマニフェスト | `PlaylistCollectionPage`、`PlaylistUrlAcquisitionWorkflow.ShouldReadCollectionPage` | [`PlaylistCollectionPageTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistCollectionPageTests.cs) は対象作品、複数ミラー、最終URIからの相対参照、MD5索引、候補役割、本文判定とPixeldrain正規化を確認する。 |
| API候補・優先順・重複・取消 | [`PlaylistExternalPackageLookupService`](../../../BeMusicSeeker/Models/Playlist/PlaylistExternalPackageLookupService.cs) | [`PlaylistExternalPackageLookupServiceTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistExternalPackageLookupServiceTests.cs) |
| 失敗実体の再試行抑止とcase別候補への続行 | `PlaylistExternalPackageLookupService`、`PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | `LookupService_TriesNextProviderWhenDownloadFails` / `LookupService_DoesNotRetryFailedUrlInSameRun` は優先順、別MD5での同実体抑止とcase別候補の成功を確認する。`LookupService_DoesNotRetryRedirectedFailedUrlInSameRun` は元・最終失敗キー、`LookupService_SkipsAlreadyDownloadedUrlWithoutTryingLowerPriorityProvider` は成功重複後の下位照会なしを維持する。`ExternalPackageLookup_FailedUrlSuppressesOnlySameCaseFile` はworkspace所有集合から実取得・保存・一回sinkまでを確認する。 |
| 取得完了と取消の交差、取得済み入力の集約 | [`PlaylistExternalPackageLookupService`](../../../BeMusicSeeker/Models/Playlist/PlaylistExternalPackageLookupService.cs)、[`PlaylistWorkspaceViewModel.PlaylistUrlAcquisition`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistUrlAcquisition.cs) | `LookupService_StopsAtFirstProviderWhenDownloadSucceeds` は成功返却直前の取消でも成功pathを保持する。`DownloadedPackages_CancellationDuringResponseDisposalHandsOffCompletedDownloadsOnce` はAPI・URL一括双方でquery値のcaseだけ違う二本文を保存し、二件目の応答解放中に取り消す。解放前の未引渡し、開始済み取得の終端、二取得物の一回引渡し、次対象の未開始と受理後保持を確認する。導入の受理・利用終端は既存の所有テストへ分担する。 |
| 通信中の許可と取得後の導入拒否 | [`PlaylistWorkspaceViewModel`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.cs)、[`PackageInstallWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Install/PackageInstallWorkflowOwner.cs) | [`PlaylistUrlAcquisitionOwnershipTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) / [`PlaylistUrlAcquisitionOwnershipTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) |
| 受理後の保留入力と後の明示導入 | `PlaylistWorkspaceViewModel.PlaylistUrlAcquisition`、`DroppedInstallBatchRequest`、`PackageInstallWorkflowOwner` | `PlaylistUrlAcquisitionOwnershipTests.DownloadedChart_RealEstimationRetainsPendingBytesForLaterManualInstall` は単体・複数URL・APIから実導入・推定、SQLiteとFSを通し、取得Taskと実idle後の保留正本・install行・バイト列、後の手動導入先・song行・所持を確認する。 |
| 未受理と開始前取消・世代退役の回収終端 | 同上 | `DownloadedInput_UnacceptedWaitsForCleanupAndPreservesBothFailures` は実削除gateで取得Taskの待機、一回の回収、元故障と回収原因の保持を確認する。`DownloadedInput_CancellationBeforeStartReclaimsOwnedSourceBeforeIdle` はURLが生成した所有要求を実queueへ入れ、開始前の取消／退役でport未呼出し、入力削除、実idle後の次の明示受付を確認する。 |
| 開始後の入力保持と導入の実終端 | `PlaylistWorkspaceViewModel.PlaylistUrlAcquisition`、`PackageInstallWorkflowOwner` | `DownloadedInput_HoldsStagingUntilActualInstallTerminalWhilePlaylistIsBusy` はP中の読取り取得、実ownerの導入中の可読性と取得Taskの待機、通常／故障終端後の入力保持を確認する。適用前の管理入力回収と適用後の保全は[導入側の検証](../library/drop-install.md#実装とテストの対応)に分担する。 |
| 単一期限・本文取消・接続解放 | [`AppHttpClient`](../../../BeMusicSeeker/Ribbit/Net/AppHttpClient.cs) | [`AppHttpClientTests`](../../../tests/BeMusicSeeker.Core.Tests/Runtime/AppHttpClientTests.cs) |
| 実HTTP fixtureの有限要求不足時の回収 | [`SingleRequestHttpServer`](../../../tests/BeMusicSeeker.TestSupport/Components/SingleRequestHttpServer.cs) | `AppHttpClientTests.FiniteServer_DisposeReclaimsUnrequestedResponse` は一要求だけで後続acceptを残し、Dispose後の実serverTask終端を確認する。有限二要求の正常系は上記の二本文引渡し代表、既定一接続の応答・本文停止・peer切断は既存HTTP/URL期限ケースへ分担する。 |
| 外部表の本文上限、先頭判定、失敗対象保持 | `ExternalPlaylistContentReader`、`PlaylistExternalSyncOwner` | `ExternalPlaylistContentReaderTests`（HTML上限が大きい行を含む）、`BmsPlaylistExternalLimitTests` はローカル入力の設定上限・大小逆転・gzip展開後、`PlaylistExternalFailureBoundaryTests` |
| 譜面取得の1ファイル上限と全入口の開始時設定 | `PlaylistUrlAcquisitionWorkflow`、`PlaylistUrlAcquisitionOptionsSnapshot`、`PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | `PlaylistUrlAcquisitionOwnershipTests.NetworkSettings` の宣言長・実受信量の独立判定（1 MiB・16384 MiB）、共有ページHTML、単発・一括・外部APIの開始時の値と次の操作 |
| 応答待ち・無受信期限の設定秒数 | `PlaylistUrlAcquisitionWorkflow`、`AppHttpClient.OpenReadAsync` | `PlaylistUrlAcquisitionDeadlineTests` は本番gatewayと手動時計で5秒・600秒、共有ページ2本目、定期受信後の停止 |
| 要求ごとの期限（既定・明示の併走・ストリーム系） | `AppHttpClient` | `AppHttpClientTests.DefaultDeadline_*`、`ExplicitDeadline_*`、`StreamingRequests_*` |
| 外部表の取得期限と同時取得数 | `PlaylistExternalSyncOwner`、`PlaylistExternalNetworkOptionsSnapshot` | `BmsPlaylistExternalLoadTests.ExternalRequest_TotalDeadline*`（10秒・3600秒、HTML・header・data）、`BmsPlaylistExternalReloadTests.ExternalTableFetch_*`（登録・再読込み、1と3、進行中は開始時の値） |
| 無受信期限・単発取消・全取得Taskの終了回収 | `PlaylistUrlAcquisitionWorkflow`、`PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | `PlaylistUrlAcquisitionOwnershipTests.BodyDeadline_ResetsOnDataAndJoinsCancelledRead`、`BodyDeadline_DoesNotLimitLocalWrite`、`SingleBodyCancellation_JoinsIoBeforeRemovingProgressAndNeverFallsBack`、`WindowClose_JoinsEarlierCleanupAndLaterBodyIndependently`、`SingleBodyCancellation_DisconnectsRealPeerBeforeFixtureDisposal`、`BrowserFallback_DeferredPresentationObservesShutdown` |
| HTMLの再取得なし・通常の相対表現保持 | [`PlaylistExternalSyncOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistExternalSyncOwner.cs) | `BmsPlaylistExternalLoadTests.LoadExternalTableAsync_UsesFetchedHtmlWithoutParserNetworkRequests` はraw相対header/data、取得集合と回数、別表・外部DTDの未取得を確認する。BOM・ローカル入力、drive/file/UNC解決は同クラスの既存ケースが分担する。 |
| 実転送後の相対header/data/entryと同期元保持 | `PlaylistExternalSyncOwner.LoadExternalTableAsync` | [`BmsPlaylistExternalLoadTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistExternalLoadTests.cs) の `LoadExternalTableAsync_RedirectedPageResolvesRelativeHeaderAndData`、`LoadExternalTableAsync_RedirectedDirectHeaderPreservesSourceAndResolvesData` はslash付きページ・直接headerの実HTTP転送から要求pathと回数、既知のentry本体・差分を照合する。data転送の登録・DB読戻しは[保存仕様](storage-and-export.md#実装とテストの対応)へ分担する。 |
| 転送先本文の取消と応答解放 | `PlaylistExternalSyncOwner.GetExternalContentAsync` | `BmsPlaylistExternalLoadTests.LoadExternalTableAsync_RedirectedBodyCancellationDisposesResponse` は実本文prefix到達後に取り消し、取得Taskの取消終端とfixture解放前のpeer切断を確認する。上限は `ExternalPlaylistContentReaderTests` と、[`BmsPlaylistExternalLimitTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistExternalLimitTests.cs)、全対象の寿命・確定済み結果保持は `BmsPlaylistExternalReloadTests.ReloadPlaylistTargetsAsync_PartialCancellationRetainsConfirmedReferenceUntilAllTasksEnd` が分担する。 |
| 補完元の通常失敗・内部故障と退役 | `BMSPlaylist.UrlCompletion` | `PlaylistUrlCompletionTests.BMSPlaylist_UrlCompletionDistinguishesUnavailableSourceFromInternalFailure` は旧補完と次の明示要求、`BMSPlaylist_UrlCompletionUsesInjectedOptionsAndRetiredResultDoesNotApply` は停止token、取消終端と旧行への適用拒否を確認する。 |
| 補完元と候補のHTTP有意case・percent・既存同値条件 | [`PlaylistUrlCompletionSupport.UriEquals`](../../../BeMusicSeeker/Models/Playlist/PlaylistUrlCompletionSupport.cs)、`BMSPlaylist.UrlCompletion`、`BMSTableEntry.UrlCompletion` | [`PlaylistUrlCompletionTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlCompletionTests.cs) の `BMSTableEntry_RuntimeUrlCompletionPreservesSignificantUriCase` はURL1/2個別にpath/queryキー・値、実percent-triplet・二重escape・予約/非予約文字、scheme/host・fragment/userinfo・file/非HTTP・nullを確認する。`BMSPlaylist_UrlCompletionFetchesSourcesOnceAndRefetchesTsvWhenUriChanges` は専用設定への保存・別readerの再読込みから実HTTPのcase別targetと新本文の両実効URLまで、同一元cacheとTSV優先を確認する。 |
| 候補case差の確定差分と同じ表示行への通常配送、保存の分担 | `BMSPlaylist.UrlCompletion`、`BMSTableEntry.UrlCompletion`、`PlaylistWorkspaceViewModel.DetailChanges` | `PlaylistUrlCompletionTests.PlaylistDetailVirtualView_CandidateCaseChangesFlowThroughReceiptAndUpdateSameRow` はcase以外も異なる別名sourceのTSV取得からURL1/2のruntime/effective・版と旧新値のreceipt・実VirtualView同一行を確認し、同値候補では差分を作らない。空の保存URLでも両実効値を表示する保証を含む。永続URL優先/上書き・解除は同クラスのentryテスト群、通常補完のDB非材料化・日時保持は `BMSPlaylist_StellaFullSettingDisablesFetchAndClearsStellaRuntimeCompletion`、明示保存と外部非材料化は `DetailEdit_LocalPlaylistMaterializesEffectiveUrlsIntoDatabase` / `DetailEdit_ExternalSyncPlaylistDoesNotMaterializeEffectiveUrls`、編集中の通常配送は `DetailDraft_NormalUrlCompletionThenMemoCommitUsesLatestInput` に分担する。 |
| 外部同期のURL補完とローカルURIの区別 | [`BMSPlaylist`](../../../BeMusicSeeker/Models/Playlist/BMSPlaylist.cs) | [`PlaylistUrlCompletionTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlCompletionTests.cs) |

## 関連資料

[ライブラリ変更](../library/mutations.md)、[ドラッグ入力](../library/drop-install.md)、[一時ファイル](../core/managed-temp-files.md)、[正本の保存](storage-and-export.md)を参照します。
