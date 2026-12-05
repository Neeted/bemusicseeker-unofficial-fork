# 自動収集で外部の配布先をたどる条件

譜面の取得候補を増やすとき、共有リンクから配布物に到達できるか、同じファイルを指しているかを別々に確かめる。サービスが返す HTML や検索結果は候補の出所であり、対象譜面は配布物に含まれる実 MD5、本体は差分の必要とする音源で照合する。操作ごとの対象と件数上限は[取得と導入引渡しの仕様](../spec/playlist/downloads.md)に従う。

特記のない観測は2026年12月4日に認証なしで行った GET による。共有サービスの URL は形式だけを示し、共有 ID・アカウントの識別子・リソースキーは `{…}` で伏せる。閲覧ページ、転送、最終応答の媒体型、添付名、書庫の先頭または実譜面を照合した。206 は先頭だけを求めた Range 要求の応答を表す。全量を比較した例は個別に示す。公開設定・リンクの有効期限・サービス側の表示形式は変わり得る。

## Dropbox

共有リンクのパスをそのまま使い、`dl` と `raw` を `dl=1` に置き換える。アクセスに使う `rlkey` と選択中の子を示す `preview` は保持する。旧直リンク専用のホスト置換は、同一ファイルで内容が一致し、置換すると選択用のクエリが失われるため統合できる。既に直接取得できるホストへの要求は元の表記を使う。[Dropbox のダウンロード指定](https://help.dropbox.com/share/force-download)

| 公開共有の例 | 観測と判断 |
| --- | --- |
| Ena（`www.dropbox.com/s/{id}/{ファイル名}.bms`） | 閲覧指定は HTML。旧 `dl.dropboxusercontent.com/s/…` と共有元の `dl=1` から取得した譜面は全41,716バイトが一致した。SHA-256 は `cf74f0a8e760ce646da3272a21238a77df48a8bdd8d6ee113b6d8ad5d031a897`。 |
| Jack in the Vox（`www.dropbox.com/s/{id}`） | 名前も末尾スラッシュもない `/s/{id}` で、閲覧指定は HTML、`dl=1` は RAR の先頭と配布名を返した。 |
| `/sh/` と `/scl/fo/` | フォルダ全体では ZIP を取得できた。子ファイルのパスを指定した共有では RAR、`preview` を指定した共有では BME が返った。保存名と種別は応答から決める。 |
| 旧短縮共有（`db.tt/{id}`） | 短縮 URL に付けた `dl=1` は転送で失われた。転送先の `/scl/fi/` で指定すると ZIP が返る。短縮元に同じクエリを付ける規則は採らない。 |

削除済みリンクは `dl=1` でも HTML を返す例がある。旧 Public フォルダの `/u/` は Dropbox が公開終了を案内しており、現在の共有 URL へ変換する根拠がない。[Public フォルダの変更](https://help.dropbox.com/share/public-folder)

## OneDrive

ViraStelia（`1drv.ms/u/s!{共有トークン}`）と キミとボクへの葬送歌（`1drv.ms/u/c/{cid}/{共有トークン}?e={値}`）は、元のファイル共有では転送後に閲覧 HTML を返した。それぞれ `/u/s!…`、`/u/c/{cid}/{share}` の既存クエリを保持して `download=1` を付けると、転送後の 200 応答に添付名、ZIP 媒体型、ZIP 署名がそろった。フォルダ `/f/…` は同じ指定でも HTML だった。この取得指定を適用するのは、確認できたファイル共有の形式に限る。[Microsoft の共有リンクの説明](https://support.microsoft.com/en-us/onedrive/share-files-and-folders-in-microsoft-onedrive)

参照した難易度表明細には `onedrive.live.com/redir` が重複を除いて65 URL あった。そのうち6件で、従来の `/download` へのパス書換えは Microsoft のサインイン HTML に着地した。「The Heroine Appears.」と「p-motion」では元の HTTPS 共有に `download=1` を付けても閲覧 HTML だった。このため旧パスの強制書換えを外し、元の共有 URL を使う。これらの応答から、個々のファイルの削除や全旧リンクの失効は判定できない。[旧共有の掲載元](https://bms.hexlataia.xyz/tables/json/db.json)

## Google Drive

公開フォルダは `embeddedfolderview` の静的 HTML に表示名と子ファイルの共有 URL がそろう。通常表示にも `data-id` はあるが、それだけから URL を合成すると子固有の `resourcekey` が欠ける。親キーは一覧への要求に使い、子には同じアンカーの `href` に掲載されたキーを使う。Google の仕様でもキーは個々のファイルに対応する。[リソースキーの仕様](https://developers.google.com/workspace/drive/api/guides/resource-keys)

- yesod の埋込一覧（`drive.google.com/embeddedfolderview?id={フォルダID}&resourcekey={親キー}`）は約3.8 KBで、3つの ZIP の `href` にそれぞれ別の子キーがあった。[over.com の作者案内](https://manbow.nothing.sh/event/event.cgi?action=More_def&event=140&num=155)に載るフォルダの HTML は3,026バイトで、同じアンカーの `.flip-entry-title` に ZIP と MP4 の名前があった。子フォルダだけの例では `href` は `/drive/folders/…` で、ファイルと判別できた。
- Tekhfill の埋込一覧（`drive.google.com/embeddedfolderview?id={フォルダID}`）の子の `file/d/…` を `drive.usercontent.google.com/download` に正規化すると確認 HTML が返った。表示された GET フォームの入力を保って取得すると206、添付名 `Tekhfill.zip`、全長50,741,332バイト、ZIP 署名を確認できた。別の公開一覧（親キーつき）の `aliceblue.zip` は確認フォームを経由せず添付応答になった。
- `/open?id=…` は実際にファイルとフォルダの双方へ転送される。IDの長さや文字列から種類を決める根拠はない。明示フォルダ形式を一覧取得の対象にし、既存の `/open?id=…` のファイル取得互換を保つ。埋込表示はサービスの画面形式に依存する。認証要求、一覧の形式変更、掲載件数の制限により、フォルダ全体の取得を保証できない。

## BMS SEARCH

### 現行の取得経路

自動収集の BMS SEARCH 照会は対象 MD5 で譜面 API を引き、`bms.id` が得られれば作品 API も照会する。API からは明示配布の `downloads` を読む。関連リンクの取得元は、URL と作品 ID が一致する公開作品ページの HTML に埋め込まれた作品データである。[取得元の照会](../spec/playlist/downloads.md#選択したbmsの自動収集)・[公開作品ページの解析](../spec/playlist/downloads.md#url正規化と共有ページ)

### 公開データでの実測

2026年12月5日18:41〜18:44ごろ（日本時間）に認証なしで GET した。

- `/v1/patterns/528e3abbc51dcf7130087067f9bb6fe3` は HTTP 200 の JSON を返した。`file.hashMd5` は要求した MD5 と一致し、`bms.id` は `30h3ku2yiCxl6Y` だった。対応する作品 API も 200 で、*Losing Count*（Hyparpax）の `downloads` に Google Drive、`relatedLinks` に manbow のイベントページ、`previews` に YouTube が各1件あった。[関連リンクの実例](https://manbow.nothing.sh/event/event.cgi?action=More_def&num=500&event=142)
- 同じ作品の公開ページも 200（`X-Vercel-Cache: HIT`）だった。HTML に埋め込まれた作品データの `id`・`title`・`artist` と、`downloads`・`relatedLinks` の各配列全体が作品 API と一致した。`previews` は両方で1件だった。[作品ページ](https://bmssearch.net/bmses/30h3ku2yiCxl6Y)
- 作品検索 API `/v1/bmses/search` に `q=Losing%20Count&limit=5` を指定すると同じ作品 ID の1件が返り、パースした作品オブジェクト全体が作品 API の応答と一致した。`q=B.B.K.K.B.K.K.&limit=5` では原曲と *-ReR2mix-* の2作品が返り、原曲の `relatedLinks` は空で `previews` は1件あった。公開作品ページには `previews` の動画を画面上の「関連リンク」に表示する例があるため、リンクの用途は作品データの欄で判定する。[公式 API 仕様](https://doc.api.bmssearch.net/)・[公開作品ページの表示例](https://bmssearch.net/bmses/3HeAXIjw2H6vNb)
- 同じく `limit=5` で、`q` に `Losing Count [FINITY]` を渡すと0件、`Hyparpax` だけを渡すと先頭5件に該当作品はなかった。専用の `title` と `artist` にそれぞれ `Losing Count` と `Hyparpax` を渡すと1件、`B.B.K.K.B.K.K.` と `nora2r` では原曲と *-ReR2mix-* の2件が返った。[公式 API 仕様](https://doc.api.bmssearch.net/)
- *Losing Count* の実差分 `[FINITY]` は配布 ZIP に譜面1件があり、実 MD5 は `61f0ba99d4cb5bc8528491e391497e11` だった。差分名は `#SUBTITLE` にある。この MD5 の譜面 API は 200 で、MD5・曲名・作者が実譜面と一致した。応答に `bms` と `downloads` のキーはなく、公開作品ページに掲載された4譜面にもこの差分はなかった。[差分の配布 ZIP](https://bms.hexlataia.xyz/mirror/stellabms-uploader/003585.zip)・[作品ページ](https://bmssearch.net/bmses/30h3ku2yiCxl6Y)
- 既知の SHA-256 を使った公開譜面ページ `/patterns/{SHA-256}` は 200 で作品へのリンクがあった。同じ譜面の MD5 を指定した公開ページ `/patterns/{MD5}` は 500 だった。公開検索ページの HTML に検索結果のリンクはなかった。[公開検索ページの例](https://bmssearch.net/search?q=B.B.K.K.B.K.K.)

12月4日の同じ作品の詳細と `q=Losing%20Count&limit=5` の検索はどちらも HTTP 500 で、DB の接続プール上限9と10秒の待ち時間超過が応答に示された。そのとき公開作品ページはキャッシュから 200 を返した。

### 作品情報を使う取得経路の推奨案（未実装）

1. 自動照会で得た作品 ID と、行 URL または手動で指定された公式作品ページの URL に明記された ID は、同じ作品 API に渡す。検索 API で取得済みの作品データはそのまま使う。作品 ID を照合し、通常の明示配布、推測候補としての `relatedLinks`（掲載順に最大8件）、追加素材の順で取得目的に合う候補を試す。試聴用の `previews` は候補から外す。
2. 作品 API が一時的に失敗した場合だけ、その ID の公開作品ページ `/bmses/{id}` を一度取得する。手動取込みでは元の作品ページを使い、指定作品とその配布先を探索範囲とする。正常応答での配布欄の空欄、404、別作品 ID、利用者取消、ホスト停止（429・503 を含む）は切替条件から外す。公開ページの URL を組み立てるのは判明済みの作品 ID からに限る。
3. 譜面 MD5 や曲名による作品の探索は、BMS SEARCH が有効な自動収集に限る。有効な取得元で取得目的を満たせない場合は、MD5 が一致した譜面 API の曲名・作者、取得済み差分の `#TITLE`・`#ARTIST`、または難度表の値を手がかりに作品を検索する。副題を混ぜず、曲名を `title` に指定する。作者が分かれば `artist` も指定し、必要な場合だけ曲名のみで再照会する。上限は各5件とする。

返された作品の曲名と作者の比較には導入先推定と同じ正規化を使う。対象譜面は取得物の実 MD5 で照合し、取得済み差分の依存本体には既存の使用音源と配置の照合を使う。[導入先推定のメタデータ照合](install-estimation-metadata-matching.md#判断)

## その他の配布元と一般の HTML

| 配布元 | 実測と採用理由 |
| --- | --- |
| Pixeldrain | 公開 ZIP の共有ページ（`pixeldrain.com/u/{id}`）は200 HTML。`/api/file/{id}` は206でZIP署名を返した。`/u/{id}` の既存変換を維持する。BMS「Final of PuyoPuyo」の `/api/filesystem/…` は元のまま206と7z署名を返した。[公式 API](https://pixeldrain.com/api) |
| MediaFire | [bababooey の作者の配布欄](https://manbow.nothing.sh/event/event.cgi?action=More_def&event=150&num=26)から、共有ファイルの `a#downloadButton.popsok` をたどると ZIP 全331,927バイトを取得できた。全221項目の CRC が一致し、譜面は176件。フォルダ共有（`www.mediafire.com/folder/{id}/{名前}`）の200 HTMLは同じ配布ボタンを持たない。ファイルの専用解析を維持する。 |
| manbow・venue | [manbow の作品](https://manbow.nothing.sh/event/event.cgi?action=More_def&num=192&event=110)で本体リンク1件から206のZIPに到達した。[venue の作品](https://venue.bmssearch.net/bmstukuru2025/80)では `CORE` と同じ作品のマニフェストを抽出できた。[別の作品のマニフェスト](https://venue.bmssearch.net/3/49/manifest)では作品 HTML の型が欠けていても `core` が得られたが、配布先は403だった。専用解析と作品単位のマニフェストを維持する。 |
| 作者ページ | [WTF 差分ページ](https://trfce.github.io/wtf.html)の相対リンク先は59,712バイトのZIPで5譜面を含む。全譜面の実 MD5 を比較すると「Eternal break [WTF]」`a9117edc5514902a025fbb5d1fc40b5e` と「Alice I [WTF]」`07e5040e7a381f045d8798560ee95b43` が一致した。[イベントの配布ページ](https://9domu46i.com/yuruyuru/phase12.html)でも21アンカー中の相対 ZIP リンクで、206とZIP署名を確認した。一般 HTML のリンクを評価する根拠とする。 |
| 旧配布ページ | [Axfc](https://www1.axfc.net/u/3062668) と [GetUploader](https://ux.getuploader.com/1986/download/10/%E3%83%9E%E3%83%BC%E3%83%A1%E3%82%A4%E3%83%89.rar) の配布例は POST フォームを使用する。後者の `.rar` を含むアンカーは通報用だった。[Wayback の保存例](https://web.archive.org/web/20110210145725/http://bms-hokan.x0.com/bms/Armais.rar)では収録ファイルは `iframe#playback` にあり、書庫名を持つアンカーは日付一覧・スクリーンショットだった。一般アンカーの拡張子だけを根拠にこれらを取得しない。 |
