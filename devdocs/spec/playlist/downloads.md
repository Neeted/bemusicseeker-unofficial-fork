# URL・外部APIからの取得と導入引渡し

## 目的と適用範囲

プレイリスト詳細の本体・差分URL、または譜面MD5からファイルを取得し、一回の導入要求へまとめて渡す契約を定めます。

共有URLの変換と配布候補の選び方の根拠は、[自動収集で外部の配布先をたどる条件](../../decisions/playlist-distribution-services.md)にまとめます。

## 用語

[共通用語集](../glossary.md)に従います。

## 仕様

### 受付とURIの境界

手動のURL取込みは変更不能入力の確保です。導入との受付分離は[競合ポリシー](../core/operation-concurrency-policy.md#音声と独立した読取り)に従います。採用した展開済み入力のパスとその所有情報を一つの導入要求にまとめ、導入の受付へ一度渡します。未受理なら導入不可の警告を一度表示し、導入の予約、ブラウザー代替、自動再試行へは変換しません。取得成功と導入受理・確定を別々に報告します。

セルの自動取込み、複数行のURL取込み、選択行の自動収集、表単位の自動収集・差分取込みは、対象の読取りより前に共通の受付を一件確保します。画面が選んだ行や表の参照はその時点のものを使います。受付は対象の解決・読取り、確認、取得、導入先への引渡し・回収と結果の通知が終わるまで保持し、その間に別の実取得が要求されても対象を読み取らず、確認・通信を始めません。対象なし、取得元なし、確認の辞退、失敗、完了、取消の各経路で実終端に達したら受付を解放します。進捗は取得の実行時に表示します。単体でブラウザーを開く操作は実取得の準備・確認中にも使えます。進捗の対象となる取得の実行中は起動を抑止し、進捗が終了すると利用できます。

アプリが所有する一時保存領域は、未受理のとき要求が一回だけ回収し、取得処理は回収の終端を待ちます。受理した入力の寿命は待ち行列へ移します。導入開始前の取消・世代退役でも、未消費の入力の回収と待ち行列が空になるまでを待ちます。導入開始直前に導入側へ所有権を移し、その後は[導入側の保全・回収規則](../core/managed-temp-files.md#削除の時機)に従います。取得処理の終端では無条件に削除しません。

導入先の推定後も保留に残る単体譜面は、保留理由によらずファイルとその内容を保持し、後の明示的な手動導入に使えます。導入が入力を使い終えることは、保留入力の寿命の終端ではありません。持込み入力や利用者が指定した保存物へは、削除を広げません。

初期URI、HTTP転送後の最終URI、HTML/JSONから辿る各URIはHTTP(S)だけを許可します。ローカルパス、UNC、`file:`、FTP、独自スキームは入力エラーとして取得・一時保存・ブラウザー代替・登録を始めません。これは保存済み表の外部同期元がローカルパスを扱う契約とは別です。

URLセルからの実取得を受付中のために開始できない場合と、セルがブラウザーを開く設定で進捗の対象となる取得が実行中の場合は、[明示要求の競合の案内](../core/operation-concurrency-policy.md#明示要求の競合の案内)に従います。拒否したセルのURLは読まず、確認・通信・ブラウザー起動も行いません。終了要求中のクリックと警告を表示中の重複には案内しません。警告の表示は実取得の受付を取らず、先行取得の進行・終端や、受付が空いた後の取得を妨げません。

### 単体URLと複数行

右クリックの「本体URLをブラウザで開く」「差分URLをブラウザで開く」は、有効行が1行なら指定列の元の絶対HTTP(S) URLをブラウザーで一度開きます。`AutoInstall` に依存せず、取得用の共有URLの正規化、通信、一時保存、導入、確認、取得進捗、ツリー展開は始めません。0行、空・相対・非HTTP(S) URLは無作用です。ブラウザーの起動は既存のUI配送を使ってその終端を待ち、起動・配送の失敗は呼出元の通知経路へ返します。複数行のURL取込みと選択行の自動収集のメニューは、準備・確認を含む実取得の受付中は無効です。単体でブラウザーを開くメニューは、進捗の対象となる取得の実行中は無効です。

URLセルクリックは行と列を捕捉します。`AutoInstall` が有効で起動時ファイル検査を省略していなければ、自動取得を試みます。自動取得条件を満たさない場合や、候補を使い切って取得できなかった場合は、許可済みHTTP(S)の元URLをブラウザーで開きます。配布物の1ファイル上限超過、禁止スキーム、取消、導入未受理ではブラウザーを開きません。配布ページの解析上限を超えたときの動作は[ファイル判定と上限](#ファイル判定と上限)に従います。

有効行が2行以上の右クリックは「選択中の本体URLを取り込む」「選択中の差分URLを取り込む」となり、開始時の行を固定し、選んだ列だけを使います。空・非絶対URI・非プレイリスト行を除き、URL、対象MD5、取得目的が同じ要求をまとめます。重複除去後が1件でも複数行の確認・一括取得として扱います。複数の要求で同じ実体を採用した場合は、一回だけ通常導入へ渡します。

開始前に対象範囲、URLの件数、通常導入への引渡しと要ブラウザーのスキップを確認します。50件以上では一時領域の空き容量と所要時間を追加で案内します。開始時に[本体・差分URL取り込みの並列数](../runtime/settings.md#通信設定)を固定します。ダウンロード・展開・実譜面の検査は、自動収集と共通の実作業枠でその上限まで並行し、取得物の共有やホストへの送信許可を待つ要求は枠を使いません。詳しくは[ホストごとの送信制御](#ホストごとの送信制御)を参照してください。進捗に完了した要求数を表示します。取消後は新しいURLを開始せず、進行中の接続・HTML読取り・保存・検査にも取消を渡し、開始済みの実作業が終わるまで待ちます。

採用した取得物を初出の選択順で一回の通常導入受付へまとめて渡します。取消時は取消までに採用が確定した分を渡し、結果を確定していない要求を取消未処理に数えます。採用した展開ディレクトリまたは実効名の単体譜面を引き渡し、書庫を再展開しません。分類できた内容不良の譜面は今回の私有展開先から除き、正常な譜面とその他の同梱物を通常導入に渡します。表示には配布名を使い、通常導入の設定と作品の扱いを適用します。一括取得ではブラウザーを開かず、採用できた配布物、要ブラウザー、取消未処理などを件数で示します。導入拒否の警告と導入の確定結果は取得結果と区別します。

引渡し後の入力の寿命は[導入後の入力の寿命](../library/drop-install.md#導入後の入力の寿命)と[一時ファイル](../core/managed-temp-files.md)を参照します。

### 表の未所持譜面の一括取得

特殊ノード `[NO SONG]` の詳細上部に「未所持譜面を自動収集」と「未所持差分を取り込む」を表示します。実名が `[NO SONG]` の通常フォルダではこの操作欄を表示しません。プレイリストツリーの表メニューとサマリーの行メニューにも、「ランプビューアで開く」の直下に同じ項目を並べます。詳細は所属する表、ツリーは右クリックした表、サマリーは右クリック時に選択した表すべてが対象です。行選択、スクロール、検索、表示フィルター、鍵盤数に関わらず対象の表全体を調べます。両ボタンとツリー・サマリーの各メニュー項目は、準備・確認を含む実取得の受付中は無効です。

サマリーではメニューを開いた時点の選択表を保持します。操作が始まると表名を保持し、確認を出す前に選択表だけの明細を必要に応じて読み込み、明細・所持・補完済み有効URLから候補を固定します。表示行を作らず、詳細と同じ所持判定で所持済み、削除履歴、空フォルダ用のダミーを除きます。自動収集は未所持明細の32文字のASCII十六進数に完全一致するMD5を表横断で一件にまとめ、URLのない対象も含めます。同じMD5の行ごとに本体・差分URLの対応を保ちます。差分の取り込みは有効な絶対HTTP(S)のURL2だけを既存の一括取得で使います。MD5が空または無効な行、本体候補がない行も対象になり、1件でも確認して取得します。

候補がなければ、自動収集と差分取込みそれぞれの対象表向け警告を表示し、通信を始めません。対象表を解決できない場合や明細の読取りが失敗した場合は、取得へ進まず操作の失敗として通知します。終了要求では、受理済みの明細読取りが実終端に達するまで待ち、後続の確認や取得は始めません。1表の確認には表名、複数表には表数と、確定した譜面数またはURL件数を表示します。確認・取得進捗・集約結果は一操作につき一つです。

### ホストごとの送信制御

セルや複数行のURL取込みと自動収集は、一回の操作の中で、索引API、配布ページ、ファイルのGETを実際の送信先ホスト名ごとにまとめます。BMS SEARCHのAPI（`api.bmssearch.net`）には同時に1件まで送り、前回の送信開始から600ミリ秒以上空けます。その他のホストには同時に3件まで送ります。応答本文の処理と解放が終わるまでそのホストの枠を使い、HTTP転送では中間応答を解放して転送先の枠を待ちます。

初回の送信許可を待つ時間は通信期限に含めません。送信開始後に転送先の枠を待つ時間は、その要求に設定した一連の期限に含めます。取消・終了時は待機中の要求を送信せずに解除し、送信済みの処理が終了するまで待ちます。

HTTP 429・503を返したホストへの新規GETは、その操作の残りの間停止します。HTTP 500・502・504、接続失敗、通信期限切れは、同じホストで合計3回連続したときに停止します。送信の結果は本文の受信も含めて1件として扱い、成功・404・通常の転送など、過負荷に該当しないHTTP応答で連続回数を戻します。送信見送り、利用者の取消、アプリ内の解析や回収の失敗は回数に加えません。転送先への送信前に期限を迎えた場合も、その転送先の失敗には数えません。停止しても、すでに開始した別の要求や他のホストの作業は続けます。同じ要求の自動再試行は行いません。

### 取得目的と候補の試行

URL1・URL2のセル取込み、複数行の右クリック取込み、自動収集は、ページ解析、候補順、実譜面の照合を共有します。同じURL・対象譜面・取得目的・応答であれば、同じ順で候補へ要求を送り、同じ取得物を選びます。ページで示された本体、差分、その役割の明示ミラーを区別します。一つの手動URL、一行のURL候補、または一回の照会で得た候補の中では、取得目的に合う通常の開始候補と、追加素材を経ずにたどれる通常候補を先に試します。後段で新たに行った照会にもこの順序を適用します。すべて不成立の場合は、通常候補の探索中に保留した追加素材を元の探索順、同じページ内では掲載順に試し、最後に照会結果が直接示した追加素材の開始候補を試します。追加素材に進んだ後は、各ページの候補を従来の役割順でたどります。通常候補の成立、所持の確定、取消や終了で探索を終えた場合は、保留した追加素材へ要求しません。別の行や取得元にまたがって試行順を変更しません。

後段用にまとめた既知の本体開始点と蓄積したGinger Rushの同梱ヒントは、由来が一つの場合も、開始候補を役割の順に並べて一つの根の配下を深さ優先でたどってから次の根に進みます。先の根にある追加素材が、後の根とその配下の通常候補より先に成立することがあります。

URL2は差分を探し、MD5が分かる場合は配布物に含まれる実譜面と照合します。URL1は対象譜面を含む本体を探します。同じ行に有効なHTTP(S)のURL2がある場合は、その差分の依存本体を探します。手動で依存本体だけを取得するときは、差分のMD5が含まれていなくても、実譜面を含む本体を採用できます。自動収集で差分を取得できた場合は、差分の使用音源と本体の配置を確認します。MD5が空の行も実譜面を含む取得目的に合った配布物を取り込めます。

HTTP 404、ヘッダー待ちや無受信の期限切れ、読めない書庫、対象MD5の不一致では、同じ作品・同じ役割の次候補を試します。利用者が取り消した場合と使える配布物を採用した場合は、その取得目的を終えます。取得物の導入先が未確定で保留へ登録された場合と導入が拒否・失敗した場合に、それを理由に別のミラーを試しません。

手動取込みは選んだ列のURLと、そのページが案内する配布先だけを試します。自動収集は各取得元の候補を使い切った後、設定された次の取得元へ進みます。手動の「ブラウザで開く」は元URLを開きます。

### 選択したBMSの自動収集

自動収集では32桁のASCII十六進数に完全一致するMD5を使います。選択行では明細の有効MD5を優先し、なければ解決した譜面の有効MD5を使います。非明細と空フォルダ用の仮明細を除き、MD5の大小文字を無視して一意にし、初出の順と各行の本体・差分URLの組を保持します。有効MD5がなく対象から外れる候補明細は行単位で数え、1件以上なら確認文に件数を添えます。表単位の自動収集が0件の場合も、対象なしの警告に除外件数を添えます。重複した有効MD5は対象を一件にまとめます。選択に収集対象がなければメニューを無効にします。

自動収集は確認前にライブラリ変更の受付の空きを調べ、取得元の設定を固定します。取得元がすべて無効なら警告を表示して確認・通信を始めません。承諾後にライブラリ変更の受付と、LR2連携時だけプレイリスト変更の受付を待たずに取得します。競合時はライブラリ使用中の警告を一回表示し、再生停止・通信・結果表示を行わずに終了します。閉鎖・終了・未接続では案内せずに終了します。確認までに固定した候補について、受理後に現在の所持を判定します。再生は最初の通信の前に一回停止します。

開始前に対象範囲と譜面数、取得した配布物から対象外の作品も導入すること、本体の新規導入、差分の追加、導入先不明の取得物の保留、正規配布元を優先する案内を表示します。50件以上では一時領域の空き容量と所要時間を追加で案内します。辞退時は取得・導入を始めません。開始した操作は、設定の有効取得元・優先順・並列数・1ファイル上限・配布ページの解析上限・応答待ち時間を終了まで使います。既定の順序はGinger Rush、Konmai、行のURL、BMS SEARCH、LR2IRです。有効な取得元だけを選択項目ごとにこの優先順で試します。

`PlaylistExternalPackageLookupService.LookupCandidatesAsync` は、指定した取得元について、対象譜面の候補URLとその役割を返します。共通のページ解析は、その候補の応答から作品の配布リンクや難度表を解決します。取得元が本体または差分を指定したときは、その役割の候補と追加素材に絞り、通常候補を先に並べてからページの件数上限を適用します。追加素材も1件として数えます。

| 取得元 | 問合せ先と候補 |
| --- | --- |
| GingerRush | `https://gingerrush.com/api/v1/files/package/{md5}` の `downloadURL` をパッケージ候補にする。配布停止の応答は採用しない。`songs[].md5` から32桁の16進MD5だけを正規化し、重複を除いた同梱候補を得る。名前とサイズは配布物のHTTP応答と実受信量で判定する。 |
| Konmai | `https://bms.alvorna.com/api/hash?md5={md5}` の成功応答にある `data.song_url` をパッケージ候補にする。 |
| 行URL | 選択行が示す本体URLと差分URLを、それぞれ本体と差分の候補にする。 |
| BMS SEARCH | `https://api.bmssearch.net/v1/patterns/{md5}` の `file.hashMd5` があれば対象と照合する。`bms.id` があれば `/v1/bmses/{id}` を照会し、応答の `id` があれば一致を確認する。両応答の `downloads` は作品ページと共通の分類を使う。`type` に明示された役割を優先し、役割指定のない明示ミラーは配布元の役割を継ぐ。未分類の通常リンクは譜面応答なら差分、作品応答なら本体とする。譜面配布が省略されても作品を照会し、作品照会の通常の通信失敗時は取得済みの譜面応答の候補を保持する。関連リンクや別作品は採用しない。 |
| LR2IR | `https://lr2ir.com/api/charts/{md5}` の `chart.md5` があれば対象と照合し、`body_url` と `diff_url` をそれぞれ本体と差分の候補にする。 |

APIや行に明示されたHTTP(S)の候補は拡張子で限定せず、配布物か共有ページかは取得応答で判定します。メタAPIの本文は宣言長・展開後の実長ともに2 MiBまでです。明示照会ごとに、送信開始から本文完了までクライアント生成時の既定期限（本番30秒）を適用します。期限切れと利用者取消は区別し、どちらも本文の読取りが終わって応答を解放するまで待ちます。404ではその照会から候補を得られなかったものとし、429・503等は応答コードと実応答URIを持つ通信失敗として扱います。APIの明示照会ごとに送信可否を確認し、後続照会を停止しても読取り済みの候補は保持します。照会中に他の取得物で対象の差分が見つかった場合、未所持で本体が必要なら、開始済みのpattern照会から作品の照会へ進めます。

索引の同梱情報やURLの名前は実MD5を保証しません。取得物から読んだMD5で確認し、一時情報が実体と一致しない場合は未実行の照会を含めて元の優先順を続けます。既に所持している譜面は次の通信と導入を省きます。候補なし、通常の通信失敗、上限超過、未対応形式のときは次の候補へ進みます。[ホストごとの送信制御](#ホストごとの送信制御)を、最初の要求と各転送先に適用します。HTTP(S)の300・301・302・303・307・308を相対Locationも含め最大50回たどり、HTTPSからHTTPへの降格と非HTTP(S)への転送は送信しません。どの取込み入口でも、一連の転送で同じヘッダー期限を使います。404は候補なしとして扱います。内部故障・回収失敗は操作失敗として上位へ伝えます。

解読できない書庫、Windowsで作れないエントリ名、暗号化エントリ、更新日時を持たないファイル、サイズ不一致で内容を拒否した書庫は、配布物全体を検査できる入力なしとして次の候補へ進みます。サイズは実際に展開したエントリについて照合します。同じ宛先の後続エントリは、通常導入と同じく日時の復元に使います。CRCは照合しません。展開先の容量は[通常導入と共通の条件](../library/drop-install.md#導入後の入力の寿命)で確認します。空き容量を照会できなければ展開を続けます。宣言サイズが実際より大きい書庫も、必要量が確認できた空きを超えれば、入出力の故障として次の候補や最終受付へ進まずに収集を終えます。譜面の内容が原因と判定できる解析失敗は、その譜面だけを除外し、同じディレクトリの正常な譜面も使います。単体譜面にも同じ判定を適用し、読める譜面がなければ空結果を使います。

空結果は操作内の同じ実体の検査で共有し、最終受付でも登録対象に含めません。最初の検査で一度だけ、[診断と検証境界](#診断と検証境界)に従って実応答URL、実効配布名、原因を記録します。

取得はHTTP(S)を使い、共有ページ・該当譜面の難度表・作品のマニフェストから候補をたどります。共有ページ、難度表のヘッダー・表データ、マニフェストには、1文書ごとに[配布ページの解析上限](#ファイル判定と上限)を適用します。1経路は4段までとし、循環を止めます。行または外部照会が示す開始URLを深さ0とし、その直下を深さ1とします。同じ開始点の複数の枝は、中継ページや追加素材を含めて目的ごとに64件の枠を共有します。追加素材は保留中に枠を消費せず、実際にたどるときに元の開始点の残り枠と段数を使い、要求URIと転送先を含む元の経路で循環を判定します。選択行の個別URLと別の取得元は、それぞれ独立した深さと候補数で評価します。同じ開始点の別の枝から浅い段数で既読ページに着いたときも、残り段数でリンクをたどれます。汎用ブラウザーは開きません。正規化した要求URIはフラグメントを除いて共有し、ページ本文の解析結果から対象MD5に対応するリンクを評価します。

譜面探索中に差分の役割で解析した各ページから、差分以外のリンクを通常候補、追加素材の順に1ページ64件まで保持します。深さ4で解析したページのリンクも保持します。取得した譜面に本体が必要なときは、保持した各リンクと行・外部照会の差分以外の各候補をそれぞれ深さ0の開始点とし、4段と64件を開始点ごとに数えます。本体探索でたどるのは差分以外の役割のリンクに限ります。本体探索でも、候補URIに直接要求して得た応答を優先します。直接要求がない転送後URIでは、配布ページ・表ヘッダー・表データ・配布マニフェストのうち、参照された用途で解析できた既読の応答を再利用します。その用途の応答がなければ候補URIへ要求します。表ヘッダーは `data_url` をHTTP(S)の参照先に解決できたとき、マニフェストは対応するバージョン1で `resources` が配列のときに既読とします。該当MD5の行がない表データや、配布候補が空の有効なマニフェストも既読に含みます。

通常候補と明示文書が同じ応答を指す場合は、先に参照された用途にかかわらず、完読した本文からそれぞれの用途を判定します。明示された表・マニフェストはページ解析の上限まで解決し、ファイルは通常候補が有効な保存名を持つ場合に1ファイル上限まで実照合します。文書探索だけでは大きな書庫の全体を取得しません。名前・型・宣言長で本文を読まなかった場合や、実受信上限で本文を打ち切った場合は、別の用途が成立し得るときに限り、その用途のために再取得できます。

異なる開始URIから同じ最終URIまたは既知の共有ファイルIDに着いた場合も、実応答で区別できる表現を共有単位とします。メディア型・文字集合、宣言長、Content-Encoding、ETag、Last-Modified、サーバーがContent-DispositionやLocationで指定した保存名の違いを保ちます。これらが同じままサーバーが本文だけを変える場合は、その操作では同一実体として一度だけ完読します。HTMLの確認ページでは固有の転送後URIとqueryを使います。取込みのGETはgzip・deflateに対応し、転送時のヘッダーを保持して最外層の符号化を伸張します。上限を転送時の宣言長と伸張後の実長の双方に適用し、伸張する受信の進捗には伸張後のバイト数を使い、総量は未確定とします。

要求URIだけに由来する保存名は各入口で決め、同じ本文の共有を妨げません。譜面名から書庫としての採択へ進むのは、別の入口で対応した書庫名が得られた場合です。同じ実体を同じデコーダで一度検査した場合は、書庫の入力拒否や正常に展開できた譜面のない結果も共有します。応答により名前が確定し、その名前で保存した場合は検査へ元入力を渡します。要求URIに依存する名前や物理名を短縮した場合は、原本を終端まで保持し実効名で検査します。長い書庫名も一時保存の物理名だけを短くして検査し、表示には元の実効配布名を使います。単体譜面は名前・拡張子・内容を保てるものを採用し、実効名がWindowsで使用できる長さを超えている候補は除きます。共有待ちとホストへの送信待ちは並列枠を保持せず、空いた枠で後続対象の実作業を始めます。枠の上限は設定の1〜16です。

取得元が対応する差分と本体を案内した場合、まず差分を実照合します。すべての差分が不成立なら、取得元が別途示した本体を実MD5で照合します。行の指定列から辿る作者表では、対象MD5の行からその列と同じ役割の候補を試します。差分を得て本体が必要になった場合には、作者表で確認した本体を後段の照合に使います。追加素材もパッケージと同じ条件で、対象MD5を含む実譜面を探します。対象MD5を含む差分・単独本体・パッケージを準備できた範囲でまとめ、新規導入条件と既存導入先で一括適用を試します。並列1では採択した実体を次の対象の照会前に適用します。複数並列では空き枠で実作業を進め、準備済みの一括適用は他の対象の通信終了を待ちません。書庫から実MD5を確認した同梱選択譜面も同じ適用へ含め、所持が確定したらその譜面の後続探索を終えます。初段の確定結果に含まれる所持と登録済みの保留はそこで完了します。未確定だった今回の対象だけに対して、同じ展開済み実体と既知の関連本体を調べます。一致しなければ、同じMD5の別選択行と未照会の有効取得元から対応する本体を探し、実際の差分に一致する最初の本体を採用します。同梱選択にも実際の取得候補の役割を引き継ぎます。最初の書庫を再利用するときも含め、パッケージや追加素材を本体に使う場合は、通常の新規導入条件を満たす作品が対象のMD5を実際に含むことを照合・受付時ともに確認します。対象MD5に一致した作者表の本体や作品の明示本体は、差分が必要とする音源の配置も照合します。該当本体を取得できた対象は準備できた範囲で適用します。採用した本体の同じ作品に別の選択譜面が含まれ、新たに所持が確定した場合は今回導入に数え、その譜面の後続探索を終えます。本体が見つからなかった対象は最終受付まで保持し、他の探索と導入が完了した後、その時点の所持と導入先で一括再判定します。自動収集では通常のドロップに対する自動導入設定の値にかかわらず、この段階を実行します。各段階は開始時と同じ受付の継続として実行し、局所反映・必要な公開から管理入力の回収まで、その受付を保持します。

配布物の通常候補として参照した完読済みの応答は、対応する選択譜面の探索が先に終わった場合も、取得済みの入力として共通の検査結果を使います。同じ原本に譜面名と書庫名があり、書庫のエントリ一覧を読めた場合は書庫内の作品を対象とします。内容に由来する理由でその書庫を拒否した場合も、単体譜面名から同じ原本を最終受付に渡しません。指定形式でエントリ一覧を開けなかった場合は別名の検査を続けます。文書だけに使った応答と手動URL取込みは、この追加導入の対象外です。通信の範囲は対象譜面の探索で決まり、取得物に含まれる対象外のMD5は照会の入力にしません。

利用者が取り消すと、新規の探索と通信を止め、開始済みの受信・検査・先行適用の実終端を待ちます。 取消で止まったヘッダー待ちや本文の受信は、通信I/Oの原因を伴う場合も中断として扱います。応答の解放や入力回収で実際に生じた故障は上位へ伝えます。保存を正常に完了して引渡し可能になった配布物を保持し、受信や保存の途中だった入力は回収します。通常終了でも利用者取消でも、共有した検査結果と、検査を終えていない保存済み配布物を使います。譜面取得済みで結果が未確定の対象と、選択外を含む取得済み配布物の作品を一つの最終受付へ渡し、導入先が確定するものは導入し、残りを保留にします。終了要求や操作失敗で探索を終えた場合は、最終受付を開始しません。

進捗には操作の親行と現在の照会、転送、導入に向けた検査、導入の実作業を子行で表示します。導入の各段階はドロップ進捗に加えません。共有する転送の表示は一件で、受信量表示を間引きます。通常終了でも利用者取消の後でも、最終受付の検査開始から導入中と表示し、利用者の取消操作を無効にします。アプリの終了要求では最終受付も中断し、開始済みの作業と入力の回収を待ちます。

結果には、対象数と、所持済み・今回導入・保留・未取得・取消未処理の件数を表示します。選択外の作品を導入または保留にした場合は、各件数を別の行に表示します。導入と保留は実MD5ごとに確定した結果を数えます。所持済み、今回導入、保留、選択外の導入、選択外の保留のいずれかが1件以上なら成功として、すべて0件なら警告として表示します。利用者取消では、それまでに確定した未取得と、最終受付で確定した導入・保留を保ち、探索を打ち切った未処理の対象だけを取消に数えます。

未取得がある場合は、各対象が試した取得元と配布候補を合わせ、次の優先順で一つの理由に数えます。

1. 配布ファイルが1ファイル上限を超えた。
2. 取得元の停止または通信失敗で取得できなかった。複数の対象が同じ応答の受信を待っていた場合も、それぞれに反映する。索引・表ヘッダー・表データ・マニフェストの取得中に転送先の方式を拒否した場合も、この区分とする。
3. 取得した配布物が対象に一致しなかった、または展開・読取りができなかった。
4. 対象の配布欄には未対応方式のURLしかなかった。配布候補を開いて未対応方式の転送先を示された場合も、この区分とする。
5. どの取得元にも候補がなかった。索引・配布物の404や、解析上限を超えたページから候補を得られなかった場合もここに含む。

取得した譜面に本体が必要な場合は、差分の役割で実際に読んだ配布ページに対象作品の非HTTP(S)本体候補があれば、未対応方式の理由に含めます。難度表では対象MD5の行を使います。HTTP(S)本体候補の有無や掲載された枝・順序は問いません。未対応リンクの役割は配布ページの表示に従い、役割の指定がないときは参照元から継ぎます。配布ページに掲載された非HTTP(S)の差分リンクは、同梱や追加素材から開いたページでも、譜面を取得できなかった場合の理由に数えます。譜面を取得できて本体だけが見つからなかった場合は、これらのリンクを未取得の理由に含めません。

操作中に停止した取得元があれば、実際に停止したホスト名を別の行に表示します。アプリの終了時は収集結果の表示を省きます。収集セッションが終端で保持・回収する範囲は[自動収集からの導入](../library/drop-install.md#プレイリスト自動収集からの導入)、未採用の私有展開先の早期回収と展開時に観測できる故障の範囲は[導入後の入力の寿命](../library/drop-install.md#導入後の入力の寿命)に従います。

### ファイル判定と上限

対応譜面は `.bme`、`.bms`、`.bml`、`.pms`、`.bmson`、アーカイブは `.zip`、`.7z`、`.rar`、`.lzh` です。保存名は `Content-Disposition` を最優先とし、その指定がなければ、対応する名前を持つ最終応答のURI、最終応答のURIを基準に解決した `Location`、要求URIの順に求めます。元URLのクエリの有無で優先を変えません。最終応答のURIの名前が無効なら `Location`、`Location` の名前も無効なら要求URIの名前を使います。取得済み応答の候補だけを使い、名前を得るための追加通信や拡張子の推測は行いません。取得前に見る末尾と拡張子はURLのパスだけで判定します。既知の共有URLも、バイナリのメディア型と対応するattachment名が揃った応答は保存へ渡します。それ以外の既知の共有ページではページの解決を優先します。HTML型の応答をアーカイブとして保存しません。

`Content-Length=0` は要ブラウザーです。配布物として保存する応答の宣言長または実コピー量が1ファイル上限（既定512 MiB、設定で1〜16384 MiB）を超えた場合はサイズ上限です。宣言長と実コピー量はそれぞれ独立に判定し、どちらも上限ちょうどは許可します。宣言長で拒否する場合は書込みを始めず、拒否した取得物は残しません。配布ページの解析上限（既定10 MiB、設定で1〜512 MiB）は、1ファイル上限と独立です。宣言長と伸張後の実受信量がともに解析上限以内なら文書を解析します。どちらかが超過した文書からは候補を採らず、単体取得は元URLをブラウザーで開き、一括取得は要ブラウザーに数え、自動収集は次候補へ進みます。`filename*` をRFC 5987として優先し、`filename` がUTF-8をLatin-1として読んだ文字化けなら復元します。URIの名前はパーセント復号します。

配布物として保存した応答を文書としても調べる場合は、媒体型にかかわらず、BOMと先頭の空白を除いた最初の文字が `<`、`{`、`[`、`/` のいずれかであることを確認します。`text/plain` で届いたBMSやZIPも、配布物としての検査・引渡しに使えます。ページとして直接受信する本文には、この先頭条件を適用しません。

### URL正規化と共有ページ

| 対象 | 処理 |
| --- | --- |
| Driveの `file/d/{id}`、`open?id=`、Docsの `uc?id=` | `drive.usercontent.google.com/download?id={id}&export=download` へ変換する。元URLの `resourcekey` は不透明なクエリ値として保持し、最初の取得要求から渡す。既存downloadにも `export=download` を付け、キーと確認用クエリを保持する。 |
| Dropbox | `www.dropbox.com` または `dropbox.com` のHTTP(S) URLで、空でないIDを持つ `/s/{id}`、`/sh/{id}`、`/scl/fi/{id}`、`/scl/fo/{id}` は `dl` と `raw` を除いて `dl=1` を一つ付ける。IDに続くパス、末尾のスラッシュ、`rlkey`・`preview` など他のクエリを保持する。`dl.dropbox.com`、`dl.dropboxusercontent.com` の直接URLは要求を保持する。 |
| OneDrive | `1drv.ms` のHTTP(S) URLで、空でない識別子を持つ `/u/s!{id}` と `/u/c/{cid}/{share}` は `download` を除いて `download=1` を一つ付け、他のクエリを保持する。`/f/`、未知形式、`onedrive.live.com/redir` は元URLで従来の取得・ブラウザー代替の経路へ渡す。 |
| Pixeldrain | `pixeldrain.com` と `www.pixeldrain.com` の共有パス `/u/{id}` を `https://pixeldrain.com/api/file/{id}` へ変換する。ファイルIDの大小文字を保持し、別ホストや複数のパス要素をIDとみなさない。 |

DropboxとOneDriveの配信モードの変換は、入力URL自体のホストとパスが対応形式の場合に適用します。制御キー名を大小文字まで一致させ、残すクエリは重複・順序・エスケープ表記を保ちます。`db.tt`、対象外ホスト、別ホストのクエリに含まれるURLはそのまま渡します。単体取得のブラウザー代替には元URLを使います。

旧配布アンカーでは従来の拡張子による候補に加え、上記のDropbox共有および同じパス形式の直接URLと、OneDriveの対応ファイル共有を拡張子なしでも採用します。明示の配布欄は従来どおり取得応答で配布物かどうかを判定します。

Driveのキーは一度復号した値をクエリ値として符号化し、繰り返し正規化しても欠落・二重符号化させません。[Googleのresource key仕様](https://developers.google.com/workspace/drive/api/guides/resource-keys)にある、キーが必要なリンク共有ファイルの取得条件を保ちます。キーのないURLへの推測や再試行は追加しません。

取得実体の比較ではscheme/hostの大小文字を正規化し、fragmentを除きます。HTTPのpath/query（キーと値）とDrive/MediaFireの不透明なファイルIDは大小文字を保持し、有意な差がある別内容を省略しません。同じ共有ファイルは対応済みの共有URL・直接URLや揮発tokenの別表記でも重複保存しません。Dropboxの対応パスは比較時に共有・直接の4ホストを同じ実体の別名として扱い、`dl`・`raw` を比較から除きます。既定ポートのHTTPとHTTPSは同一の実体として扱い、非既定ポートではschemeとportの差を保持します。パスや `preview` 等のクエリで取得実体が異なる候補は別々に扱います。MD5の重複除去やWindowsパスの比較とは別の契約です。

通常一括・外部API一括の成功済み集合、外部APIの失敗済み集合、共有ページの循環、旧venueで `PACKAGE` など配布対象外のアンカーを除外する際に、同じ大小文字の意味を使います。先行失敗はcaseが異なる別実体を塞がず、同じ失敗実体は操作内で再取得しません。循環にはfragmentを除いたURI全体を使い、確認フォーム等に必要なquery遷移を保ちます。成功・失敗の判定と配布対象外のアンカーの除外には共有ファイルID等の実体キーを使います。比較のための通信・再試行・操作をまたぐキャッシュは追加しません。

難度表と配布ページのHTMLは、取得済みの全文からAngleSharpでDOMを構築し、実際の要素と属性から参照を読みます。BOM、有効なHTTPの `charset`、先頭4096バイト内で完結した実際の `meta` の `charset` または `http-equiv`、UTF-8の順で文字コードを選びます。先頭4096バイトは文字コードの判定に使い、参照の探索には復号済みの全文を使います。HTML末尾に不完全なタグがある場合も、DOMに含まれる先行の参照は使えます。取得が失敗した本文や、未完のリンク属性は候補として使いません。候補が見つからなければ、単体取得は元URLのブラウザー代替、一括取得は要ブラウザー、収集は次候補への継続として扱います。解析中にスクリプトの実行や外部リソースの要求は行いません。

配布・収集の純JSONはBOM、有効なHTTPの `charset`、UTF-8の順で文字コードを選び、JSONの文字列値をそのまま読みます。HTMLの文字コード宣言や文字参照はJSONに適用しません。

HTMLのリンク・フォーム・meta・baseは実要素だけを読み、textareaなどのテキスト要素内は参照元にしません。相対参照は、最終応答URIに対する最初のhref付き `base` の解決結果を基準にします。その `base` が不正なら文書URIを使います。純JSONとHTMLに埋め込まれたJSONの相対参照には、本文を取得した最終応答URIを使います。

当該作品の配布候補とスキーム検査は同じ集合を使います。作者連絡や画面操作リンクは候補から外します。許可された同じ役割の候補を先頭から試し、他の候補が残っていれば続けます。

| HTMLの取得元 | 解決方法と制限 |
| --- | --- |
| Google Drive / usercontent | `download-form` のGETフォームと有効な名前付きhidden入力。actionはDrive系ホストのHTTP(S)だけ。 |
| MediaFire | MediaFire自身またはそのサブドメインへ向かう `id=downloadButton` を先に試し、クラス名に `popsok` を持つリンクを掲載順に試す。 |
| `manbow.nothing.sh/event.cgi` | 大小文字・空白を正規化したDownloadAddress見出しの隣接配布セル。本体と差分ごとに最初のリンクと明示ミラーを掲載順に試す。追加素材はその後に試す。省略タグでも次項目へ探索を広げない。 |
| `venue.bmssearch.net` の末尾が数値の作品ページ | 作品の明示配布欄にある `CORE`、`DIFF`、`ADDITIONAL` の `downloadURL`、同じ作品のマニフェスト、または旧形式のリンク。イベント全体の `packages` は除く。 |
| `bmssearch.net/bmses/` | 当該作品の `downloads[].url` または旧形式のリンク。配布欄の役割を使う。 |

当該作品の明示配布欄では、候補の拡張子やホストを限定せず、応答でファイルかページかを判定します。識別子なしの旧埋込みや旧anchorには従来の解決先条件を適用します。Driveフォルダは `id` や `resourcekey` が付いていてもファイルURLへ変換しません。

Manbowの配布欄とBMS SEARCHの旧形式の配布リンクでは、リンク本文と直前の同じ行の説明、行末の説明を役割の判定に使います。同じ行のリンク間の説明は後ろのリンクに属します。役割を示す語は差分、本体、追加素材の順に判定します。「本体（BGA込み）」「本体+BGA」は本体、「BGAのみ」「高画質BGA」は追加素材です。BGA同梱・反映済み・全部入りは本体の説明として扱います。役割を省略した「ミラー」は直近の配布元リンクの役割を継ぎます。追加素材に続く「ミラー」も追加素材として最後に試します。「本体ミラー」「差分ミラー」などの役割指定はそのミラーだけに適用します。BMS SEARCHの旧形式で役割を判定できない配布リンクは、親候補の役割を継ぎます。

Driveフォルダ、JavaScript操作、CAPTCHA、ログイン、同意フォーム、ブラウザーの取得イベントが必要な配布元は自動解決しません。埋込み解析は現在の形式に依存し、形式変更を成功と推定しません。

venueはURLのaliasとnumberに一致するbms.downloadLinksのCORE・DIFF・ADDITIONAL、BMS SEARCHはURLの作品IDに一致しdownloads[].urlを持つ完全データを使います。同ID省略形・relatedLinks・別作品・イベントpackagesは除きます。各取込み入口でvenueのイベントパッケージとBMS SEARCHの別IDの完全データを、同じ配布先がanchorにあっても除外します。BMS SEARCHの作品IDとタイトルを持つ省略形だけがある場合も、関連リンクや任意のanchorを配布候補に加えません。既知Next文字列を文書順に連結し、通常JSONレコードだけを読み、I/HL等や汎用Flight参照解決は扱いません。純JSONとHTMLの埋込みJSONはそれぞれ一度だけ読み、配布候補の掲載順を保ちます。識別子なしの旧埋込みとanchorだけの既存入力は維持します。BMS SEARCHの旧埋込みに追加素材しかないときは、別の取得キーを持つ通常の配布アンカーを先に試します。埋込みの追加素材と同じ取得キーのアンカーは同じ追加素材として扱います。

venueの識別子なしの旧埋込みでは `CORE` を本体、明示された `ADDITIONAL` を追加素材として保持します。埋込みと同じ正規化要求のアンカーは、その要求に明示された役割を継ぎます。一つの取得キーに明示役割が一種類だけなら、別の要求URIを持つ同じ取得キーのアンカーもその役割を継ぎます。その配布元に続く役割指定なしのミラーも同じ役割を継ぎます。埋込みに `CORE` がある場合は、このように配布先を結び付けられるアンカーだけを採用し、明示された `bms.previewUrl` と同じ取得キーのアンカーを除外します。`CORE` がない場合も、明示された `bms.previewUrl` と同じ取得キーを持つ埋込みの追加素材や、埋込みの追加素材に続く追加素材ミラーは新たに採用しません。同じURLでも、従来から独立して受理される通常配布アンカーは維持します。旧埋込みの `DIFF` は候補に含めません。イベントの `packages`、`PACKAGE`、未知または省略された種別を候補に広げません。

通常の配布を追加素材より先に試します。埋込みの明示配布は同じ要求を一候補にまとめます。独立したアンカーは、同じ要求と同じ掲載役割の重複を除き、本体と追加素材のように異なる掲載役割は両方の照合条件を残します。実際のHTTP要求は操作内で共有します。

同じDriveファイルでも `resourcekey` が異なる要求URIは別候補として掲載順に試します。

既知の作品・共有ページでは、そのページ専用の配布構造から候補を取得します。それ以外の一般HTMLでは、作者が明示した `meta[name=bmstable]` の `content` を難度表ヘッダーとして読みます。`data_url` の指す表を一度解析してMD5で索引化し、対象MD5に一致する行の `url` を本体、`url_diff` を差分とします。HTMLの相対参照はその最終応答URIと有効な `base`、ヘッダーと表データの相対参照はそれぞれの最終応答URIから解決します。作者HTMLの任意リンクは候補にしません。

venueの作品ページにある `bndlr://manifest/bms?url=...` では、同じ作品に対応するvenueのマニフェストだけを読みます。v1の `resources` のうち `type=core` は本体、`type=diff` は差分として、応答の最終URIから `url` を解決します。作品識別情報があるvenueとBMS SEARCHのページでは、別作品や紐付けのないanchorを採用しません。作品の配布構造が示す本体・差分の役割を使います。パッケージや追加素材から作品ページとマニフェストを解決する場合は、掲載された作品の一致だけでは対象譜面を特定できないため、各配布候補をパッケージと同じ条件で照合します。対象MD5に一致した難度表の行では行が示す本体・差分の役割を使います。

### 配布ページHTMLの解析時間

手動のURL取込みと自動収集では、配布ページのHTMLをアプリと同一プロセスのワーカーで解析します。並行する解析数は操作の取得並列数を上限とし、同じ応答を待つ複数の入口で解析結果を共有します。

期限は文書ごとに10秒です。ワーカーでDOMの構築を始めてから、候補の抽出とDOMの破棄を終えるまでを計ります。通信、文字コードの判定・復号、並列枠やワーカーの待ち時間は計測の対象外です。純JSONの読取りと外部難度表の同期には、それぞれの既存の上限を適用します。

10秒で解析器に取消を要求し、DOMの破棄を含む実終了まで待ちます。期限に達した文書は、タイマーの通知が遅延しても候補なしとし、最終応答のホスト名と解析時間を記録します。収集は次の候補へ進みます。手動取込みで候補を使い切れば、単体は元URLをブラウザーで開き、一括は要ブラウザーに数えます。

利用者の取消・アプリ終了でも解析の実終了を待ちます。解析期限も成立している場合は、操作の取消として扱います。自動収集で既に完読した配布物は、利用者の取消後に最終受付に渡し、アプリ終了時は新たな最終受付を開始せず回収します。解析中に発生した故障は、通常の取得と同じ分類で候補失敗または操作失敗として扱います。

AngleSharp 1.11.0の協調取消を使うことで、解析専用のプロセス起動、本文の転送、異常終了時の子プロセス回収への依存を解消します。取消はDOM構築中に解析器が確認し、同期的な候補抽出やDOM破棄の途中では実終了を待ちます。停止までの時間は入力と処理の進み方に依存します。

採用判断では、Windows 10.0.26320、Ryzen 5 2600、SDK 10.0.404 / .NET 10.0.15、AngleSharp 1.11.0のRelease環境で、通常の作品や索引を模した整形式HTMLを測定しました。各入力・操作を1回予熱して3回ずつ測定した結果、DOM構築は5,069バイト・6リンクで0.408〜0.527ms、112,898バイト・200リンクで4.807〜6.225ms、10,220,198バイト・5,000リンクで154.727〜255.777msでした。測定区間は非同期DOM構築の呼出し直前からDOMが返るまでです。取消は解析器が本文の10%以上を読み、末尾に達する前に別スレッドから通知しました。対応するトークンで実終了するまでの時間は3入力でそれぞれ0.068〜0.100ms、0.057〜0.070ms、0.076〜0.099msでした。予熱を含む12回の最大は0.902msです。いずれも候補抽出・DOM破棄を含まない、記載の環境と入力での結果です。

以前の採用判断用の確認（2026年12月4日、比較版 `49ae5e5b1`）でも、解析に時間のかかる既知の2例を2秒後に取り消し、開始から2,008msと2,018msで実終了しました。取消から実終了まではそれぞれ約20ms以内で、うち1例では終了後5秒間のプロセスCPU時間は0msでした。

### URL本文の無受信期限と終了

単発・一括・自動収集のURL取得は、ヘッダー受信まで設定の応答待ち時間（既定30秒、5〜600秒）を使い、共有ページを解決した後の2本目以降の要求にも同じ値を使います。時間切れは通常失敗で、利用者取消にしません。本文は各読取りに同じ秒数の無受信期限を設け、受信するたびに更新し、ヘッダー待ちの期限を持ち越しません。1ファイル上限・配布ページの解析上限・応答待ち時間は操作の開始時の設定値を最後まで使い、設定を変えた後の次の操作から新しい値を使います。総転送時間、ローカル書込み、解析はこの無受信期限に含めません。単発取得も進捗行から取消できます。利用者・終了の取消を通常失敗やブラウザー代替へ変換せず、遅延Dispatcher配送でも取消を再確認します。

手動URLの取得表示は導入引渡し待ちの前に終了します。表示終了後は単体でブラウザーを開けます。次の実取得は先行操作の実終端から受け付けます。終了では、その表示状態とは別に、取得開始から導入引渡し・未受理入力の回収までの全処理を取り消して回収します。応答・一時入力・受付は、実際のI/Oと必要な後片付けが終わるまで保持します。

### 外部表の転送と相対参照

外部難度表は、取得したHTMLの最終URIと有効な `base` から相対headerを、headerの実最終URIから相対dataを、dataの実最終URIから相対entry本体・差分を解決します。各文書の論理取得回数を維持し、参照先の確認のための追加通信、HTMLの再帰探索、拡張子推測は行いません。

利用者の同期元と保存後の参照の扱いは[外部取得と公開の境界](storage-and-export.md#外部取得と公開の境界)に従います。必要BMTにも実data基準を渡し、変更回の生成と次回の同入力省略は[BMTの管理台帳](bmt-export.md#管理台帳と未変更判定)に従います。取得済み本文だけを解析し、HTTP転送があっても以下の本文上限、要求期限、取消と応答解放、失敗時の旧表保持を維持します。

### 外部表の本文上限

外部難度表はHTMLを設定のHTML上限（既定10 MiB、1〜512 MiB）、header・data JSONを設定のJSON上限（既定100 MiB、1〜512 MiB）まで、文字列化・解析前に実展開済み本文バイト数で制限します。上限ちょうどは許可し、1バイト超過を拒否します。`Content-Length`、MIME、拡張子を根拠に上限を変えません。HTTP圧縮の展開後とローカル入力に同じ上限を適用します。

初回は先頭のUTF-8 BOMとJSONの空白（スペース・タブ・CR・LF）を除き、最初のバイトが `{` または `[` ならJSON候補、それ以外をHTMLとします。BOM・空白は累積量に含め、種別不明中はHTML上限とJSON上限の大きい方まで読みます。確定した時点で、それまでの累積量を該当する種別の上限と比較します（既定では、10 MiB超の空白後にJSONが始まれば100 MiB以内で許可し、HTMLと確定した場合は10 MiBと比較します）。HTML上限とJSON上限の大小関係は制約しません。JSON候補の不正入力をHTMLのmeta探索へ戻しません。取得失敗した対象の値・hash・更新日時・ローカル編集を保持し、独立した成功対象は反映します。URL取込みに使う配布ページの解析上限・1ファイル上限とは独立です。

### 外部表の通信期限

外部難度表のHTML・header・dataの各HTTP要求は、送信開始から本文読取り完了まで、設定の取得期限（既定300秒、10〜3600秒）を総期限として使い、ローカルファイルには適用しません。同時に取得する表の数は設定（既定32、1〜64）を超えず、登録と再読込みの両方に適用します。取得期限・同時取得数・本文上限は操作の開始時の設定値を最後まで使います。表一覧APIは従来の300秒のままです。

要求期限は共有クライアントの設定を書き換えず、要求ごとに時計で計時します。期限を指定しない要求はクライアント生成時の既定期限を使い、ヘッダー待ちの時間切れは `TimeoutException` を内部例外に持つ `TaskCanceledException` です。通常の外部難度表のHTTP GETと汎用のフォームPOSTは、送信開始から本文読取り完了まで一つの要求期限と呼出し元の取消を使います。ヘッダー受信で期限を更新せず、本文 I/O を取り消してから応答・ストリームを破棄します。途中本文を成功で返しません。同じ全文読込み方式の同期GET・フォームPOST・テキストPOSTにも適用します。大容量取得、multipart送信、ストリームを返すAPIの期限とは区別します。

内蔵の推定表・リコメンド表は通信せず、[ローカル計算の契約](local-recommendations.md)に従います。一般の外部表取込み、URL補完、利用者のダウンロードの通信と取消は維持します。

### 失敗と事後通知の境界

自動収集中に導入が失敗した場合、導入側の報告で詳細を案内し、収集は新しい探索・適用を止めます。要約には、確定済みの件数と、導入に失敗した作品があることを表示します。

一時領域の故障や入力回収の失敗など、独立した操作故障は元の原因を操作の失敗通知へ渡します。所持済み・導入・保留・未取得・取消・選択外の導入と保留がすべて0件で、導入の失敗もなければ、要約を省きます。確定済みの結果が一件でもあるか、導入の失敗がある場合は要約も表示します。故障で中断した未確定の対象は未取得・取消の件数から除きます。準備中の利用者取消だけで終わった場合は、全対象を取消に数えた要約を表示します。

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

メタ照会や配布取得で通常の候補失敗として扱う物理要求ごとに、`playlist_collection candidate_failed` を一行記録します。取得元ID、要求を開始した対象譜面の有効なMD5、失敗したホスト、失敗を示す数値のHTTPステータスまたは例外型名を記録します。404は記録しません。本文の読取り失敗には例外型名を使います。例外型名を記録する場合、`HttpRequestException` では `http_error` に `HttpRequestError` の値を記録し、内部例外に `SocketException` があれば本文の読取り失敗も含め `socket_error` に `SocketErrorCode` の値を記録します。ホストは有効なHTTP(S)の応答元を優先し、不明なら最後に送信を許可した宛先、送信先を追跡できなければ開始ホストを使います。手動で有効なMD5がない場合はMD5を省略します。行の項目はこれらの識別情報に限り、URL、クエリ、パス、例外メッセージは含めません。

404は候補の欠落として扱います。利用者取消と送信見送りも候補失敗の行を記録しません。同じ通信を待つ各対象には通信結果を反映し、候補失敗の行を重ねません。ホストへの後続送信を停止した時点で、その操作ではホストごとに一度だけ `playlist_collection paused_host` を記録します。

本文受信の失敗に一時入力の回収または応答の解放の故障が重なり操作を停止する場合は、両方の原因を保持し、既存の操作故障として報告します。この場合、個別の候補失敗行の記録は保証しません。

配布応答の用途・上限による拒否や検査できる入力が含まれない場合は `playlist_collection` の対応する診断を記録します。多数の選択に対する案内、取消要求、一時入力の回収失敗は `playlist_url_download` で記録します。引渡し後の展開は `auto_install extract_start` / `extract_done` / `extract_failed` に対象、展開先、項目数、経過時間を記録します。

手動URL取込みと自動収集で入力不良の譜面を除外した場合は、正常譜面の有無や導入への採用にかかわらず、共有する受信実体ごとに `playlist_collection invalid_chart_excluded` を一回記録します。別名で同じ実体を検査した場合は最初に除外したときの実効配布名を使います。同じURLとバイト列を別々に受信した場合はそれぞれ診断します。除外がなければこの診断は記録しません。

除外総数に加え、書庫では発見順で先頭3件までの書庫内相対パスを記録します。単体譜面は実効配布名と件数1で識別します。読める譜面がない場合は `no_inspectable_input` も記録します。

自動収集で展開先の容量不足を検知したときは、収集一回につき一件の `playlist_collection insufficient_disk_space` を記録します。複数の配布物で並行して容量が不足した場合は、そのうち一つを記録します。判定に使った必要量と空き容量をバイト数で記録します。

譜面の除外、検査できる入力なし、容量不足の各診断には、実応答URLと実効配布名を記録します。URLにはスキーム・ホスト・既定外のポート・パスを残し、認証情報・クエリ・フラグメントを省きます。実効配布名と書庫内相対パスには、既存のファイル名ログと同じ無害化を適用します。

通信期限のテストは、要求ごとのHTTPクライアントと時計の差替えで、送信・ヘッダー・本文の到達を観測しながら時計を進めます。実時間の競争ではなく、実際の読取りの取消とストリームの解放を確認します。切断の確認は後片付けより先に行い、試験側の接続終了を成功に数えません。共有設定やグローバルな時計は変更しません。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 単体右クリックの元URL配送と取得なし | `PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | `PlaylistUrlAcquisitionOwnershipTests.ContextMenuSingleUrl_*` は本体・差分、自動導入ON/OFF、元の共有URL、UI配送一回、取得・保存・導入等の無作用、空・不正入力、配送待機を確認する。起動・配送の例外伝播は `BrowserFallbackSinkExceptionIsNotSuppressed` / `BrowserFallbackPresentationFailureIsPropagatedThroughAwaitableScheduler` でセルクリックと分担する。 |
| 複数行の重複除去と取得中抑止、セルクリックの維持 | 同上 | `ContextMenuDuplicateRows_ConfirmsAndImportsOnceWithoutBrowser` は同じURLの別二行で確認前未取得・一回取得と引渡しを確認する。既存の取消・入力所有権・二取得物の集約は維持する。`PlaylistUrlContextMenuAvailability_DisablesActionsWhileDownloading` は通信待機中の単体右クリックも抑止し、`WorkspaceSizeLimitDoesNotBrowserFallback` は宣言サイズ超過を小さい応答で確認する。 |
| 受付中のURLセルの警告と終了時の抑止 | [取得の入口](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistUrlAcquisition.cs) | [Coreの表取得テスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.Unowned.cs) の `UnownedAcquisition_RejectsOtherRequestsDuringReadAndConfirmation` と `UnownedAcquisition_RejectsOtherRequestsUntilExecutionJoins` は、読取り・確認中の取得拒否と進捗中のブラウザー配送の拒否、進捗がないときの許可を確認する。[Coreの手動取得テスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) の `ManualAcquisition_CellBusyWarningDoesNotHoldAcquisitionAfterInstallAndSummary` は、導入への引渡しと完了待ち、結果通知までの拒否、警告の重複抑止と先行・次回取得の独立を確認する。実導入の終端は「開始後の入力保持と導入の実終端」が分担する。[Windowsの終了テスト](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionDeadlineTests.cs) の `WindowClose_JoinsEarlierCleanupAndDisallowsLaterAcquisition` は、回収待ちの警告と、終了要求後の抑止および先行回収の合流を確認する。 |
| 実メニューの表示とセル・右クリックの別配送 | `MainWindowPlaylistWorkspaceTerminals`、`MainWindow` | `MainWindowPlaylistWorkspaceWpfTests.PlaylistUrlBulkImport_IsOwnedByWorkspaceAndShellForwarded` は通常・未所持の実メニューの表示・Click、単体・複数行の固定行と列区分、選択外行、セルの別入口への配送を確認する。辞書整合は `LocalizationResourceParityTests`、取得用URL正規化は `MainWindowContextMenuResourceTests` に分担する。 |
| 表の未所持譜面の選定、確認・取得の共通化 | `PlaylistWorkspaceViewModel.UnownedAcquisition`、`PlaylistContextMenuTargetResolver`、`MainWindow` | `PlaylistUrlAcquisitionOwnershipTests` の `Unowned*` で選択表限定の遅延ロード、所持・明細・有効URLの固定と一件からの差分導入、重複MD5の収集、空の扱い、対象表解決・読取り失敗時の部分実行の防止と終了時の読取りの合流を確認する。`PlaylistAcquisitionConfirmation_WarnsAtFiftyTargets` は確認文と注意の境界、`MainWindowPlaylistWorkspaceWpfTests.PlaylistUnownedActions_UseSpecialNodeAndContextTableScopes` は表示、3入口の接続、両ボタンと四メニュー項目の確認中の無効化と辞退後の再開を確認する。 |
| 対象読取り前の共通受付、終了時の合流と取得前の案内 | `PlaylistWorkspaceViewModel.PlaylistUrlAcquisition`、`PlaylistWorkspaceViewModel.UnownedAcquisition`、`PlaylistContextMenuTargetResolver` | `UnownedAcquisition_RejectsOtherRequestsDuringReadAndConfirmation` と `UnownedAcquisition_RejectsOtherRequestsUntilExecutionJoins` は後着の表読取り・確認・通信の抑止、ブラウザー配送、辞退・完了・取消後の再開を確認する。確認・結果通知失敗からの再開は `PlaylistUrlCommandGateReleasesAfter*` が確認する。表と選択行の無効MD5は `UnownedCollection_HydratesOnlySelectedTablesAndCombinesMd5s`、`UnownedCollection_RejectsTrailingLfInMd5FromPlaylistJson`、`CollectionSelection_SnapshotsRowPairsAndConfirmsBeforeSideEffects` と `UnownedCollection_InvalidSelectedRowsDisableOnlyAutomaticCollection`、取得元すべて無効の確認前警告は `UnownedCollection_NoSourcesWarnsBeforeConfirmation` で確認する。 |
| 3入口の取得順と配布物、URL1/2の実譜面照合 | [PlaylistCollectionWorkflow](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistCollectionWorkflow.cs)、PlaylistWorkspaceViewModel.PlaylistUrlAcquisition | [WindowsのURL取得テスト](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) は SameWorkDistribution_UsesTheSameGetOrderAndRealPayload で追加BGAを後順位に置き、本体の404から正常ミラーへ進む3入口のGET順、実ZIPの譜面と音源を確認する。作者表では先頭の64差分に本体の候補枠を使わないことも確認する。ManualColumn_UsesOnlyItsRoleAndChecksRealChartBytes は期限切れ・破損書庫・異なる実MD5、譜面のない追加素材、MD5なし、依存本体、取消、選択外の列を試さないことを確認する。ManualBatch_SameUrlAndDifferentMd5ReuseFirstArchiveThenTryNextMirror は同じ元URLで異なるMD5を残し、一回の通常導入へ渡すことを確認する。[Coreの自動収集テスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.Collection.cs) の `CollectionUrls_TriesNormalBodyBeforeAdditionalLinksFromTheDifferencePage` は、同じ行の差分ページに載った追加素材へ要求する前に通常本体を照合し、不一致なら追加素材を掲載順に試して一致した配布物だけを導入へ渡すことを確認する。`CollectionGingerHints_KeepsTheOrderOfAccumulatedRoots` は、二回のGinger Rush照会から蓄積したヒントを根ごとに扱い、先の追加素材で第三の譜面が成立したとき、後続の通常配布や第三の譜面に対する照会へ要求しないことを確認する。 |
| 進捗・結果・診断の失敗、通常通信と内部故障、未引渡し入力の回収 | PlaylistWorkspaceViewModel.PlaylistUrlAcquisition、PlaylistUrlAcquisitionWorkflow | PlaylistUrlAcquisitionOwnershipTests の単体・一括引渡し、結果表示失敗後の次要求、DownloadFailureReclaimsUnpublishedInputAndPreservesUnresolvedCleanup。収集の実終端と結果分類は下記のケースへ分担する。 |
| URI境界・共有ページ・サイズ・保存 | [`PlaylistUrlAcquisitionWorkflow`](../../../BeMusicSeeker/Models/Playlist/PlaylistUrlAcquisitionWorkflow.cs) | [`PlaylistUrlAcquisitionOwnershipTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) / [`PlaylistUrlAcquisitionOwnershipTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) |
| Dropbox・OneDriveの要求URIと取得実体 | `PlaylistUrlAcquisitionWorkflow.NormalizeDownloadUri`、`PlaylistUrlAcquisitionWorkflow.CreatePlaylistUrlDownloadKey` | [Coreの配布ページテスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistCollectionPageTests.cs) の `NormalizeDownloadUri_UsesSupportedDropboxAndOneDriveFileShares` は配信モードの単一化、パス・クエリと対象外の要求の保持を確認する。`LegacyVenue_CollectsExtensionlessFileSharesInDistributionOrder` は、旧アンカーの拡張子なし配布の採用、未知形式とOneDriveフォルダの除外、既存配布物との順序・役割を確認する。[CoreのURL取得テスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) の `DownloadCandidate_PreservesSignificantUrlCaseAndSuppressesSameFile` はDropboxの既定ポートのHTTP直接URLとHTTPS共有URLで一回だけ保存し、非既定ポートのschemeや同じフォルダの `preview` が違う場合は別本文を保存することを確認する。 |
| Content-Dispositionと有効な最終URI・Location・元URIの保存名優先、query非依存 | `PlaylistUrlAcquisitionWorkflow.ResolveDownloadedArchiveFileName` | `DownloadCandidate_ChoosesResponseFileNameAndPreservesExactBytes` は9条件でheader優先、queryなし/あり、有効な元名より最終名の優先、最終名無効時のfallback、HTTP 200のLocation競合と無効名を実保存のbasename・拡張子・完全bytes、一回の取得・書込みで確認する。全対応種別は `DownloadCandidate_SupportedChartAndArchiveNamesWriteExactBasenameExtensionAndBytes`、filename*・文字化け復元は `MainWindowContextMenuResourceTests.PlaylistUrlDownload_ResolvesContentDispositionFileName` が分担する。 |
| queryなしURLの実HTTP転送から保存・一回の導入引渡し | `PlaylistUrlAcquisitionWorkflow`、`PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | `SingleRedirectedPackage_UsesFinalNameAndInstallSinkBeforeTreeExpansionPresentation` は `/download/123`→`/song.zip` の実HTTP→実保存→sinkを通し、各request target一件、最終名・完全bytes、変更不能snapshot、sink→展開、進捗終端、ブラウザーなし、受理後保持を確認する。進捗・診断故障の有無でも同じ結果を保つ。応答解放中の取消と導入の実所有・利用終端は下記の既存ケースへ分担する。 |
| path caseの二本文の実取得と一回引渡し、通知故障時の保持 | `PlaylistUrlAcquisitionWorkflow`、`PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | `BulkDownloadedPackages_UsesCopiedInstallSnapshotBeforeTreeExpansionAndSummary` は同じoriginのpath caseだけ違う二URLを実HTTP→実保存→sinkへ通し、request target、別path・別本文、変更不能snapshot、sink→展開→summary、進捗終端、受理後保持を確認する。 |
| Driveのresourcekeyを保持する正規化・初回要求・保存と導入引渡し | `PlaylistUrlAcquisitionWorkflow.NormalizeDownloadUri`、`PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | `MainWindowContextMenuResourceTests.PlaylistUrlDownload_NormalizesCloudStorageShareUrls` は四形式・キー有無・予約文字・繰返し正規化を確認し、`PlaylistUrlDownload_ResolvesKnownSharedDownloadPages` は確認フォームのhidden値を分担する。`PlaylistUrlAcquisitionOwnershipTests.GoogleDriveResourceKey_FirstRequestSavesAndHandsOffFromSingleAndBulk` はセルと設定非依存の複数行本体取得から初回gateway要求・完全な保存bytes・一回の導入引渡しを確認する。HTTP転送自体と実WPF配送は既存の各代表へ分担する。 |
| queryキー/値・共有IDの有意なcaseと同実体抑止 | `PlaylistUrlAcquisitionWorkflow.CreatePlaylistUrlDownloadKey`、`PlaylistCollectionWorkflow.Responses` | `DownloadCandidate_PreservesSignificantUrlCaseAndSuppressesSameFile` はqueryキー/値、Drive/MediaFire IDを別本文・実書込みで区別し、scheme/host/fragment・共有別表記・resourcekeyや揮発tokenの差があっても、最終応答の表現が同じなら一保存へ抑止する。 |
| 循環と配布対象外の除外でのcase保持 | `PlaylistUrlAcquisitionWorkflow` | `DownloadCandidate_SharedPageDistinguishesCaseAndStopsFragmentCycle` はcase別ページの実保存とfragment循環の早期停止を要求順で区別する。`DownloadCandidate_LegacyVenuePackageExclusionPreservesCaseDistinctAnchor` は旧形式の `PACKAGE` の表記違いを除外し、case別anchorだけを取得・保存する。 |
| 作品の配布構造に一致する候補の採用 | `PlaylistUrlAcquisitionWorkflow` | `PlaylistUrlAcquisitionOwnershipTests.DownloadCandidate_SelectsOnlyCurrentWorkDistribution` 、CollectionBmsSearch_TriesAdditionalAfterNormalCandidates、DownloadCandidate_LegacyBmsSearchTriesAdditionalAfterOtherArchives は、BMS SEARCHのAPI・旧埋込みでも通常候補の成立後に追加素材へ要求せず、通常候補が不成立なら追加素材を実照合することを確認する。DownloadCandidate_LegacyBmsSearchTriesDistinctDriveResourceKeys は、失効した追加素材の次に有効なキーで取得することを確認する。CollectionPage_CountsAdditionalLinksAfterNormalCandidates と WorkspaceUnsupportedSchemePage_UsesRemainingCandidateBudget は、64件目の追加素材、実体のサイズ上限、探索枠の末端にあるページを手動取込みで元URLへの代替・要ブラウザーにすることを確認する。 |
| 収集候補の取得元・役割・対象照合とHTTPの失敗 | `PlaylistExternalPackageLookupService.LookupCandidatesAsync`、`AppPlaylistExternalPackageLookupHttpClient.GetStringAsync` | [`PlaylistCollectionLookupTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistCollectionLookupTests.cs) は取得元ごとの照会先、対象・役割、送信抑止、応答コードとメタ本文上限を確認する。手動時計と保留中の本文を使い、総期限と利用者取消の区別、読取り終端と応答解放を確認する。 |
| ホスト別の同時数、開始間隔、待ち、連続失敗による停止 | [操作ごとの送信受付](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistCollectionWorkflow.Admission.cs)、[HTTP転送](../../../BeMusicSeeker/Ribbit/Net/AppHttpClient.cs) | [Coreの送信制御テスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.HostAdmission.cs)は実際の送信順と本文の終了を観測し、BMS SEARCHの間隔、別ホストの進行、手動取込みとの共通制御を確認する。[失敗と取消のテスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.HostFailures.cs)は連続失敗の境界、診断、次操作、待機中の取消を確認する。 |
| メタ照会と配布取得の候補失敗診断 | `PlaylistCollectionWorkflow.LookupAsync`、`PlaylistCollectionWorkflow.FetchHopAsync` | `CollectionPartialLookup_UsesTheDifferenceAndStopsTheRedirectedHost` と `CollectionHttp_FileOverloadAlsoStopsMetadataRedirect` は、失敗した通信の対象・取得元・転送後ホストとHTTPステータスを一行で照合し、後続送信の停止と別候補による導入を確認する。`CollectionResponseReadFailure_LogsFinalHostAndExceptionType` は、成功応答の本文読取り失敗を実応答ホストと例外型で識別し、URLと例外本文の省略、応答解放および途中ファイルの回収を確認する。`CollectionHttp_LogsTransportErrorCodesAndTriesTheNextCandidate` はHTTPハンドラーで名前解決、接続拒否、TLS、本文I/Oの候補失敗を再現し、通信エラーの列挙値、例外本文・URLの省略と次候補での導入を確認する。 |
| 入力不良で除外した譜面の診断 | [`BMSLibrary.InspectCollectionFile`](../../../BeMusicSeeker/Models/Library/BMSLibrary.PlaylistCollectionInstall.cs)、[`PlaylistCollectionArtifact`](../../../BeMusicSeeker/Models/Install/PlaylistCollectionArtifact.cs)、[`PlaylistCollectionWorkflow.InspectPayloadAsync`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistCollectionWorkflow.Responses.cs) | [WindowsのPlaylistUrlAcquisitionOwnershipTests](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) の `CollectionDistribution_InstallsReadableChartsAndPreservesTheEffectiveArchiveName` は手動取込みと収集の混載ZIPで実導入・除外総数・発見順と上限を確認し、正常ZIPでは除外診断がないことを確認する。`CollectionUnreadableArchive_SharesFailureAndInstallsTheNextActualArchive` は全除外時の両診断に同じ非既定ポート付きの実応答URLが残り、認証情報・クエリ・フラグメントが省かれることと、次候補の導入を確認する。`CollectionInvalidChartAliases_LogOncePerPhysicalResponse` は別名での実検査を共有受信と独立受信で比較し、同じ実応答URLでも受信実体ごとに一回、単体名と件数を記録することを確認する。 |
| 収集向けの共有ページ、作者表、venueマニフェスト | `PlaylistCollectionPage`、`PlaylistUrlAcquisitionWorkflow.ShouldReadCollectionPage` / `ParseCollectionPages` | [`PlaylistCollectionPageTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistCollectionPageTests.cs) は対象作品、複数ミラー、最終URIからの相対参照、MD5索引、候補役割、本文判定とPixeldrain正規化を確認する。venueの旧形式では本体・追加素材と対応するミラー、同じDrive実体でも別キーに明示された役割の継承、同一要求の重複除去、配布リンクの形を持つ明示プレビューと無関係な参照の除外を確認する。埋込み本体がなくても、明示プレビューを埋込みの追加素材やそのミラーとして採用せず、従来の独立した通常配布アンカーは維持する。独立アンカーが同じURIに本体と追加素材を掲載した場合は両方の役割を保つことを、両方の掲載順で確認する。識別子なしの旧埋込みの `DIFF` を候補に含めないことは、[配布候補の解析](../../../BeMusicSeeker/Models/Playlist/PlaylistUrlAcquisitionWorkflow.Pages.cs)の `StructuredDownloadCandidates` の種別判定で静的に確認する。 |
| HTML復号と不完全なタグ、純JSON、添付応答 | `PlaylistHtmlDocument`、`PlaylistUrlAcquisitionWorkflow` | [手動取得のCoreテスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.Distribution.cs)は、4 KiB境界の復号と応答末尾が未完でも使える先行リンクを要求先・保存バイトで確認し、単体と一括のブラウザー代替、最終URI基準の純JSON、添付HTMLの除外を確認する。[収集のCoreテスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.Collection.cs)は、未完のリンクを要求せず次候補と別譜面を続けること、共有ファイルと明示文書からの純JSON、添付の保存バイトと実体検査への受渡しを確認する。 |
| 外部応答からの配布候補 | [PlaylistExternalPackageLookupService](../../../BeMusicSeeker/Models/Playlist/PlaylistExternalPackageLookupService.cs) | [PlaylistExternalPackageLookupServiceTests](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistExternalPackageLookupServiceTests.cs) |
| 手動取り込みの並列枠、共有待ち、選択順の一括導入と取消 | [PlaylistCollectionWorkflow](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistCollectionWorkflow.cs)、PlaylistWorkspaceViewModel.PlaylistUrlAcquisition | [手動一括取得のCoreテスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.ManualBatch.cs)が本体と差分から二件の受信・検査の並行、共有と要求ごとのMD5照合、開始時設定の固定、完了順の逆転、導入の選択順と一回の引渡し、取消の伝播と合流・回収を確認する。 |
| 選択と確認、実MD5、URL・実体共有、並列枠、ホスト停止、段階適用 | [PlaylistCollectionWorkflow](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistCollectionWorkflow.cs)、[取得応答の共有](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistCollectionWorkflow.Responses.cs)、PlaylistWorkspaceViewModel.PlaylistUrlAcquisition | [PlaylistUrlAcquisitionOwnershipTests.Collection](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.Collection.cs) は選択行から実取得と表示処理を通し、HTTPと導入結果を制御して確認する。通常候補と表データを両方の順序で参照したときの名前・各上限による未完読と完読した実体の共有、深さ上限に達した既読ページへの浅い経路、取消と導入失敗の併存を確認する。CollectionRedirects_DistinguishHtmlAndFileRepresentations は、同じ最終URI・宣言長で異なるHTMLとバイナリを双方の順序で確認する。 |
| 収集のHTTP転送、過負荷ホストの停止、応答寿命 | [AppHttpClient](../../../BeMusicSeeker/Ribbit/Net/AppHttpClient.cs)、PlaylistCollectionWorkflow | [PlaylistUrlAcquisitionOwnershipTests.CollectionHttp](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.CollectionHttp.cs) は配布ページ・難度表ヘッダー・表データ・マニフェストの上限と超過時の次候補への継続、索引と配布取得の双方向の停止、同梱取得後に継続する作品照会、転送上限、2xxの相対Location、取消と共通期限を確認する。 I/O原因付きの通信取消でも、保存済み配布物を最終受付へ渡し、応答解放の故障を保持することを確認する。圧縮応答は本番クライアントのループバック通信で3形式を読み、圧縮前後の長さの上限と応答の共有単位も確認する。手動URLの実転送は SingleRedirectedPackage_UsesFinalNameAndInstallSinkBeforeTreeExpansionPresentation が分担する。 |
| 差分取得後の本体探索の開始点・上限・循環 | [PlaylistCollectionWorkflow](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistCollectionWorkflow.cs) | [CoreのCollectionBodySearchテスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.Collection.cs) は、差分の深さ4で得た開始点から本体の深さ4まで取得すること、差分ページごとに通常候補を掲載順に優先して64件まで保持し、空き枠がある場合だけ追加素材へ要求すること、各本体開始点の枝を深さ優先で調べ、中継を含む64件を使い切ったら次の開始点の枠を使うこと、浅い別経路での一回の受信を確認する。複数行から観測した既知開始点は、一つの根の追加素材で成立したとき別の根へ要求しない。後段で新たに行った一回の照会では、元の枠を63件・64件使った場合を分け、後続の通常開始点を先に調べたあと、残り枠のある元の枝でだけ保留中の追加素材を実照合することを確認する。既読差分の要求URIと転送後URIの解析結果を本体の役割で共有して音源を補える配布物を採用すること、表データとして完読した配布物を元の要求URIに由来する保存名で照合すること、未読差分や本体経路の循環へ送信しないことも確認する。同じ最終URIの書庫と転送されたHTMLを取得したときの直接要求の優先、Pixeldrainの閲覧ページとファイルAPIの区別も確認する。転送先のHTMLやデータ参照が不正なJSONが先着した場合のヘッダー直接取得、別入口で解析済みのヘッダーや該当行のない表データの再利用を要求順と採用結果で確かめる。マニフェストは不正な版・型の後に直接取得し、対応版の空配列は再利用する。未取得理由は、HTTP(S)本体候補のないページ、同居・祖先・別枝、未読ページ、対象MD5と別MD5の表行で確認する。譜面取得の成否による、ページに掲載された非HTTP(S)の差分リンクの扱い、同梱候補が参照したページでの掲載役割と無指定時の継承、通信失敗と保留の優先も確かめる。 |
| 後順位パッケージの実MD5と、入力不正・内部故障の区別 | PlaylistCollectionWorkflow、PackageInstallWorkflowOwner | [PlaylistUrlAcquisitionOwnershipTests.Collection](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.Collection.cs) は最初の索引書庫と同梱選択、追加素材から作品ページの明示本体を辿る場合を含む候補の役割ごとの実MD5条件、索引の作品ページで不完全な通常配布の後も次の通常配布を追加素材より先に照合すること、検査・回収の内部故障での停止を確認する。Windowsの CollectionUnreadableArchive_SharesFailureAndInstallsTheNextActualArchive は、読めない書庫、名前・更新日時・暗号化・サイズに問題のある書庫、読める譜面のない配布物、長すぎる単体譜面名から正常ZIPへ進み、異なる選択MD5が検査結果と診断を共有し、正常な入力だけが実DBに登録されることを確認する。CollectionDistribution_InstallsReadableChartsAndPreservesTheEffectiveArchiveName は、手動取込み・収集で不正BMSONと同じフォルダの正常譜面と添付物を導入し、長い書庫名の実効名と実導入を確認する。 |
| 書庫の容量不足での収集終端と配布物の診断 | [`SevenZipArchiveExtractor`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Install/SevenZipArchiveExtractor.cs)、[`PlaylistCollectionWorkflow`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistCollectionWorkflow.Responses.cs) | [WindowsのURL取得テスト](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) の `CollectionInsufficientDiskSpace_StopsBeforeTheNextActualArchive` は、宣言サイズが空きを超えるZIPで、容量不足の配布物の実応答URL・実効名・必要量・空き、後続の取得と最終受付の見送り、管理入力の回収と受付解放を確認する。[Coreの収集テスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.Collection.cs) の `CollectionInsufficientSpace_LogsOneFailedArchiveAndPreservesBothFailures` は、並行する二つの検査が容量不足になったときも診断が一件で、両方の元例外が終端に届くことを確認する。 |
| 収集の実展開・導入、通常URLの取消時の引渡し | PlaylistWorkspaceViewModel.PlaylistUrlAcquisition、PackageInstallWorkflowOwner | [PlaylistUrlAcquisitionOwnershipTests（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) の CollectionSelectedRows_InstallTheActualSelectedChartsFromOneArchive は選択MD5に不一致のZIPの独立作品も導入し、既所持と冗長コピーを除く。誤った表参照の後に配布ページが同じ実ZIPを指す条件で、一回の受信・検査、配置バイト列・実DB・所持索引・追加件数を確認する。CollectionRedirectedArchive_UsesEachEntranceNameAndTransfersOneBody は同じ最終URIの無名の明示文書・単体譜面名と正しい書庫名を両順で確認する。CollectionRedirectedArchive_FinalAdmissionRequiresTheActualInputKind は、同じ応答を指す書庫名と単体譜面名を両順で与え、暗号化ZIPの原本が実DBや所持・保留に入らないこと、正常な次候補を導入することを確認する。ZIP名でエントリ一覧を開けない実BMSを単体名で保留へ登録できることも確認する。CollectionAdoptedBody_CountsTheSelectedChartItActuallyIntroduced は後段で採用した本体に同梱された選択譜面の実導入と集計を、開始時の既所持と区別する。CollectionDeferredDifferences_UseTheLaterInstalledDestinationBeforeCreatingPendingInputs は後続の選択本体と最終受付で配置した追加本体の両方から選択・選択外の差分を導入する。追加の差分候補が重なる条件で、配置後に導入先が確定するコピーを優先し、確定しなかった追加譜面と開始前の保留を実DBで確認する。通常URLは DownloadedPackages_CancellationDuringResponseDisposalHandsOffCompletedDownloadsOnce が応答解放後の一括引渡しを確認する。 |
| 通信中の許可と取得後の導入拒否 | [`PlaylistWorkspaceViewModel`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.cs)、[`PackageInstallWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Install/PackageInstallWorkflowOwner.cs) | [`PlaylistUrlAcquisitionOwnershipTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) / [`PlaylistUrlAcquisitionOwnershipTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) |
| 受理後の保留入力と後の明示導入 | `PlaylistWorkspaceViewModel.PlaylistUrlAcquisition`、`DroppedInstallBatchRequest`、`PackageInstallWorkflowOwner` | `PlaylistUrlAcquisitionOwnershipTests.DownloadedChart_RealEstimationRetainsPendingBytesForLaterManualInstall` は単体・複数URLから実導入・推定、SQLiteとFSを通し、取得Taskと実idle後の保留正本・install行・バイト列、後の手動導入先・song行・所持を確認する。 |
| 未受理と開始前取消・世代退役の回収終端 | 同上 | `DownloadedInput_UnacceptedWaitsForCleanupAndPreservesBothFailures` は実削除gateで取得Taskの待機、一回の回収、元故障と回収原因の保持を確認する。`DownloadedInput_CancellationBeforeStartReclaimsOwnedSourceBeforeIdle` はURLが生成した所有要求を実queueへ入れ、開始前の取消／退役でport未呼出し、入力削除、実idle後の次の明示受付を確認する。 |
| 収集の事前検査と実受付 | [取得の入口](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistUrlAcquisition.cs)、[収集の受付](../../../BeMusicSeeker/ViewModels/Install/PackageInstallWorkflowOwner.PlaylistCollection.cs) | [Coreの選択行・表の収集テスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.Unowned.cs) で、確認前のL・確認中のL/Pとの競合、停止と通信なしの警告、確認後の所持再判定、非LR2時のPとの独立を確認する。[WindowsのURL取得テスト](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) では開始時一回の再生停止、各段階の確定、通信待ちと実導入時の受付保持、親子の進捗、終了と管理入力回収の終端を確認する。 |
| 自動収集の取消後の最終受付と表示 | [収集ワークフロー](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistCollectionWorkflow.cs)、[取得の入口](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistUrlAcquisition.cs) | [Coreの収集テスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.Collection.cs) の CollectionDeferredApply は本体探索中・先行適用待ちの取得済み譜面と対象外の完読分を部分受信から区別し、最終受付一回・結果と入力回収・終了や故障時の停止を確認する。 利用者取消から最終受付に進んだ後の終了要求は、先行確定を保ち、実適用と入力回収の完了まで待つことを確認する。CollectionApplyTerminal は通常の最終受付の取消無効、終了要求での実作業の停止と合流、導入失敗時の確定件数と親子の進捗の終端を確認する。 CollectionCancellation_ReusesAnInspectionForACompletedResponse は保存済み応答の解放中と検査中の取消で、検査の合流と一回の受渡しを確認する。[WindowsのCollectionCanceledTable](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) は表の入口で、取消後に完読済み書庫を実DB・保留ファイルへ確定して一時原本を回収する。 |
| 自動収集の結果と失敗通知 | [収集ワークフロー](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistCollectionWorkflow.cs)、[取得の入口](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistUrlAcquisition.cs) | [Coreの結果表示テスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.CollectionResults.cs) は、取得元をまたぐ未取得理由の優先順、明示された配布欄の未対応URL、同じ応答で通信に失敗した各対象の計数、確定内容による要約の種別、独立した回収故障でも未取得だけの確定結果と導入失敗をそれぞれ要約に残すことを確認する。[HTTP転送のテスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.CollectionHttp.cs)は、索引・表・マニフェストと配布候補の転送拒否を、同じURIの共用時も用途ごとに区別する。[導入・回収の終端](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.Collection.cs)では、導入失敗の後の停止と独立した回収故障の伝達、検査・一時ファイル回収の故障で確定結果がない場合の要約省略を確認する。[Coreの受付テスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.Unowned.cs)では、再生停止の故障で元の原因を返して要約を省き、停止待ちの利用者取消だけなら全件取消の要約を表示することを確認する。[Windowsの実導入テスト](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs)の `CollectionResults_ReportsRealInstallFailureOnce` は、実導入の故障報告が一回で、要約にも導入失敗が残ることを確認する。 |
| 開始後の入力保持と導入の実終端 | `PlaylistWorkspaceViewModel.PlaylistUrlAcquisition`、`PackageInstallWorkflowOwner` | `DownloadedInput_HoldsStagingUntilActualInstallTerminalWhilePlaylistIsBusy` はP中の読取り取得、実ownerの導入中の可読性と取得Taskの待機、通常／故障終端後の入力保持を確認する。適用前の管理入力回収と適用後の保全は[導入側の検証](../library/drop-install.md#実装とテストの対応)に分担する。 |
| 保存済み配布物の文書判定、HTML解析の期限・取消・失敗 | [応答の受信と解析結果の共有](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistCollectionWorkflow.Responses.cs)、[配布ページ解析](../../../BeMusicSeeker/Models/Playlist/PlaylistCollectionPage.cs)の `ParseDownloadHtmlPageAsync` | [Coreの取得テスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.HtmlAnalysis.cs)は、小さい実DOMと仮想時計で解析の開始・期限・実終了、次候補・単体と一括のブラウザー扱い、取消・終了時の完読済み配布物の扱い、通常の故障分類、保存された本文の先頭判定と空・JSONの分岐を確認する。[WindowsのURL取得テスト](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs)は実取得の3入口と導入を通して候補順、役割、実配布物を確認する。 |
| 単一期限・本文取消・接続解放 | [`AppHttpClient`](../../../BeMusicSeeker/Ribbit/Net/AppHttpClient.cs) | [`AppHttpClientTests`](../../../tests/BeMusicSeeker.Core.Tests/Runtime/AppHttpClientTests.cs) |
| 実HTTP fixtureの有限要求不足時の回収 | [`SingleRequestHttpServer`](../../../tests/BeMusicSeeker.TestSupport/Components/SingleRequestHttpServer.cs) | `AppHttpClientTests.FiniteServer_DisposeReclaimsUnrequestedResponse` は一要求だけで後続acceptを残し、Dispose後の実serverTask終端を確認する。有限二要求の正常系は上記の二本文引渡し代表、既定一接続の応答・本文停止・peer切断は既存HTTP/URL期限ケースへ分担する。 |
| 外部表の本文上限、先頭判定、失敗対象保持 | `ExternalPlaylistContentReader`、`PlaylistExternalSyncOwner` | `ExternalPlaylistContentReaderTests`（HTML上限が大きい行を含む）、`BmsPlaylistExternalLimitTests` はローカル入力の設定上限・大小逆転・gzip展開後、`PlaylistExternalFailureBoundaryTests` |
| 譜面取得の1ファイル上限・配布ページの解析上限と全入口の開始時設定 | `PlaylistUrlAcquisitionWorkflow`、`PlaylistUrlAcquisitionOptionsSnapshot`、`PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | [PlaylistUrlAcquisitionOwnershipTests.NetworkSettings](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.NetworkSettings.cs) が配布物の宣言長・実受信量の独立判定（1 MiB・16384 MiB）、配布ページの解析上限ちょうどと超過、単体の元URLへのブラウザー代替と一括の集計、同一操作の後続項目と次操作で使う設定値を確認する。収集では PlaylistUrlAcquisitionOwnershipTests.Collection の CollectionRedirectAliases_ShareTransferredBytesAndFreeTheNextSlot が、設定変更後に始まる後続実体と次の操作で、受理サイズとヘッダー期限を確認する。 |
| 応答待ち・無受信期限の設定秒数 | `PlaylistUrlAcquisitionWorkflow`、`AppHttpClient.OpenCollectionReadAsync` | `PlaylistUrlAcquisitionDeadlineTests` は本番gatewayと手動時計で5秒・600秒、共有ページ2本目、定期受信後の停止 |
| 要求ごとの期限（既定・明示の併走・ストリーム系） | `AppHttpClient` | `AppHttpClientTests.DefaultDeadline_*`、`ExplicitDeadline_*`、`StreamingRequests_*` |
| 外部表の取得期限と同時取得数 | `PlaylistExternalSyncOwner`、`PlaylistExternalNetworkOptionsSnapshot` | `BmsPlaylistExternalLoadTests.ExternalRequest_TotalDeadline*`（10秒・3600秒、HTML・header・data）、`BmsPlaylistExternalReloadTests.ExternalTableFetch_*`（登録・再読込み、1と3、進行中は開始時の値） |
| 無受信期限・単発取消・全取得Taskの終了回収 | `PlaylistUrlAcquisitionWorkflow`、`PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | `PlaylistUrlAcquisitionOwnershipTests.BodyDeadline_ResetsOnDataAndJoinsCancelledRead`、`BodyDeadline_DoesNotLimitLocalWrite`、`SingleBodyCancellation_JoinsIoBeforeRemovingProgressAndNeverFallsBack`、`WindowClose_JoinsEarlierCleanupAndDisallowsLaterAcquisition`、`SingleBodyCancellation_DisconnectsRealPeerBeforeFixtureDisposal`、`BrowserFallback_DeferredPresentationObservesShutdown` |
| HTMLの再取得なし・通常の相対表現保持 | [`PlaylistExternalSyncOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistExternalSyncOwner.cs) | `BmsPlaylistExternalLoadTests.LoadExternalTableAsync_UsesFetchedHtmlWithoutParserNetworkRequests` はShift_JISのHTMLから日本語とqueryを含むraw相対header/data、取得集合と回数、別表・外部DTDの未取得を確認する。BOM・ローカル入力、drive/file/UNC解決は同クラスの既存ケースが分担する。 |
| 実転送後の相対header/data/entryと同期元保持 | `PlaylistExternalSyncOwner.LoadExternalTableAsync` | [`BmsPlaylistExternalLoadTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistExternalLoadTests.cs) の `LoadExternalTableAsync_RedirectedPageResolvesRelativeHeaderAndData`、`LoadExternalTableAsync_RedirectedDirectHeaderPreservesSourceAndResolvesData` はslash付きページ・直接headerの実HTTP転送から要求pathと回数、既知のentry本体・差分を照合する。data転送の登録・DB読戻しは[保存仕様](storage-and-export.md#実装とテストの対応)へ分担する。 |
| 転送先本文の取消と応答解放 | `PlaylistExternalSyncOwner.GetExternalContentAsync` | `BmsPlaylistExternalLoadTests.LoadExternalTableAsync_RedirectedBodyCancellationDisposesResponse` は実本文prefix到達後に取り消し、取得Taskの取消終端とfixture解放前のpeer切断を確認する。上限は `ExternalPlaylistContentReaderTests` と、[`BmsPlaylistExternalLimitTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistExternalLimitTests.cs)、全対象の寿命・確定済み結果保持は `BmsPlaylistExternalReloadTests.ReloadPlaylistTargetsAsync_PartialCancellationRetainsConfirmedReferenceUntilAllTasksEnd` が分担する。 |
| 補完元の通常失敗・内部故障と退役 | `BMSPlaylist.UrlCompletion` | `PlaylistUrlCompletionTests.BMSPlaylist_UrlCompletionDistinguishesUnavailableSourceFromInternalFailure` は旧補完と次の明示要求、`BMSPlaylist_UrlCompletionUsesInjectedOptionsAndRetiredResultDoesNotApply` は停止token、取消終端と旧行への適用拒否を確認する。 |
| 補完元と候補のHTTP有意case・percent・既存同値条件 | [`PlaylistUrlCompletionSupport.UriEquals`](../../../BeMusicSeeker/Models/Playlist/PlaylistUrlCompletionSupport.cs)、`BMSPlaylist.UrlCompletion`、`BMSTableEntry.UrlCompletion` | [`PlaylistUrlCompletionTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlCompletionTests.cs) の `BMSTableEntry_RuntimeUrlCompletionPreservesSignificantUriCase` はURL1/2個別にpath/queryキー・値、実percent-triplet・二重escape・予約/非予約文字、scheme/host・fragment/userinfo・file/非HTTP・nullを確認する。`BMSPlaylist_UrlCompletionFetchesSourcesOnceAndRefetchesTsvWhenUriChanges` は専用設定への保存・別readerの再読込みから実HTTPのcase別targetと新本文の両実効URLまで、同一元cacheとTSV優先を確認する。 |
| 候補case差の確定差分と同じ表示行への通常配送、保存の分担 | `BMSPlaylist.UrlCompletion`、`BMSTableEntry.UrlCompletion`、`PlaylistWorkspaceViewModel.DetailChanges` | `PlaylistUrlCompletionTests.PlaylistDetailVirtualView_CandidateCaseChangesFlowThroughReceiptAndUpdateSameRow` はcase以外も異なる別名sourceのTSV取得からURL1/2のruntime/effective・版と旧新値のreceipt・実VirtualView同一行を確認し、同値候補では差分を作らない。空の保存URLでも両実効値を表示する保証を含む。永続URL優先/上書き・解除は同クラスのentryテスト群、通常補完のDB非材料化・日時保持は `BMSPlaylist_StellaFullSettingDisablesFetchAndClearsStellaRuntimeCompletion`、明示保存と外部非材料化は `DetailEdit_LocalPlaylistMaterializesEffectiveUrlsIntoDatabase` / `DetailEdit_ExternalSyncPlaylistDoesNotMaterializeEffectiveUrls`、編集中の通常配送は `DetailDraft_NormalUrlCompletionThenMemoCommitUsesLatestInput` に分担する。 |
| 外部同期のURL補完とローカルURIの区別 | [`BMSPlaylist`](../../../BeMusicSeeker/Models/Playlist/BMSPlaylist.cs) | [`PlaylistUrlCompletionTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlCompletionTests.cs) |

## 関連資料

[ライブラリ変更](../library/mutations.md)、[ドラッグ入力](../library/drop-install.md)、[一時ファイル](../core/managed-temp-files.md)、[正本の保存](storage-and-export.md)を参照します。
