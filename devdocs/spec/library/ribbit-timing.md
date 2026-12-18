# Ribbit の BMS 時刻計算

## 目的と適用範囲

`Ribbit.BMS.BMSFile` が内蔵再生・音声書出しのために解析する BMS/BME/BML/PMS の、数値の入力と時刻を定めます。[譜面情報用の解析器](parser-compatibility.md)とは別の経路です。標準方式では有限値を厳密に演算し、小節の境界で整数のtickを確定します。内蔵のオート再生では、曲の開始時に[LR2互換の時刻](#lr2-100201の再生時刻)も選べます。

[bmson](bmson-playback.md)と再生経路は共通ですが、全曲のpulse・固定刻み時刻はBMSの入力・小節境界・同位置の制御に適用しません。採用理由と実譜面の比較は[設計判断](../../decisions/ribbit-exact-timing-adoption.md)を参照します。

## 用語

共通の語義は[用語集](../glossary.md)に従います。機能固有の用語は次のとおりです。

| 用語 | 意味 |
| --- | --- |
| tick | 100ns。 |
| 小節内位置 | 通常の小節の先頭を0、終端を1とする分数。 |
| 小節長 `L` | その小節の長さの倍率。 |
| `Fraction` | 分子・分母を `BigInteger` で持つ、不変の有限の有理数。 |
| `BmsNumber` | 有限の `Fraction` と、明示的な正の無限大を区別する入力の境界。未定義は外側の nullable で表す。 |

## 仕様

### 有限数と入力

`Fraction` は常に既約で分母が正であり、ゼロは論理的な `0/1`、`default` もゼロです。比較・等値・ハッシュは近似へ落とさず、decimal は係数と位取りから厳密に変換します。

BMSの有限の数値文字列は、係数と指数から厳密に作ります。二進64ビットへ丸めると正の無限大になる `1e400` も、有限の数として扱います。表示・再生への接続に使う `ToDouble()` の近似値を、時刻の計算や比較へ戻しません。

#### 字句の受理

標準方式は、多少崩れた記述でも作者の意図を現実的な範囲で復元し、できるだけ譜面を再生する方針です。小数を取る定義は、すべて同じ規則で値の先頭部分を読みます。字句の受理と値の検査はOSの地域設定で変えません。

| 定義 | 受理の規則 |
| --- | --- |
| `#BPM`、`#BPMxx`（拡張BPM）、`#STOPxx`、`#xxx02`、`#SCROLLxx`、`#TOTAL`、`#PLAYLEVEL` | 下記の数値の先頭部分を読み、続く文字を無視する。先頭部分がなければ、その定義を無視する。 |
| `#RANK`・`#DIFFICULTY`・`#LNMODE`・`#BASE`・RANDOM/IF・小節番号の整数、03の16進値 | 固定の書式で文字列全体を読み、既存の値域と、不正なときの既定値を維持する。 |

数値の先頭部分は、前後の空白を除いた値の先頭から、次のいずれかとして最も長く読める部分です。

| 形 | 内容 |
| --- | --- |
| 十進数 | 任意の符号 `+` / `-`、1桁以上の数字、任意の小数点と数字、任意の指数（`e` / `E`、任意の符号、1桁以上の数字）。整数部の2文字目以降の `,` は桁区切りとして読み飛ばす。整数部の数字がない場合は、小数点の後に1桁以上の数字を要する。 |
| 16進数 | 任意の符号、`0x` / `0X`、16進数字の整数部と任意の小数点・小数部（どちらかに1桁以上）、任意の二進指数（`p` / `P`、任意の符号、1桁以上の十進数字）。`0x.8` は0.5、16進数字のない `0x` は十進の `0` として読む。 |
| 無限大 | 任意の符号と、大文字・小文字を区別しない `Infinity`、または en-US の無限大の記号 `∞`。 |

指数の記号の後に数字が続かない場合は、その記号の手前までを数値とします。`NaN` は数値として読みません。小数部の桁を差し引いた二進指数が32ビット符号付き整数に収まらない16進数は、厳密値を作らずにその定義を無視します。

| 入力の例 | 読む値 |
| --- | --- |
| `1.3E+07`、`1e2` | 13000000、100 |
| `120+`、`120-`、`120 BPM`、`0.75abc` | 120、120、120、0.75 |
| `1,000`、`1.5f`、`0x1.8p1`、`0x10` | 1000、1.5、3、16 |
| `-Infinity` | 負の無限大 |

数値の読取り後、定義別に値を検査します。

| 定義 | 受理範囲 | 値の表現 |
| --- | --- | --- |
| BPM・STOP・小節長 | 正の値 | 文字列から厳密に求める。小節長（02）はASCII空白を除いてから読む。 |
| `#TOTAL` | 正の値 | 最も近い二進64ビットの値 |
| `#PLAYLEVEL` | 0以上 | 同上 |
| `#SCROLLxx` | 有限値（0・負値を含む） | 同上 |

`1e400` と `Infinity` は `#TOTAL`・`#PLAYLEVEL` では正の無限大として受理し、`#SCROLLxx` では無視します。`1e-400` など二進64ビットで0に丸められる値は正の値の検査で無視します。後続の無効な定義で前の定義を消しません。

ライブラリの[譜面情報](parser-compatibility.md#整数と浮動小数点数)はjbms-parser互換の規則で読むため、`120+` などの記述では表示用の値と標準方式の再生がずれることがあります。

#### 正の無限大

明示的な正の無限大のBPMの時間係数はゼロです。正の無限大のBPMの下で正の無限大のSTOPを参照した場合も、STOPの増分はゼロです。

有限のBPM文字列が二進64ビットへ丸めると正の無限大になる場合（例: `1e400`）も、明示的な正の無限大のSTOPの個別の時間と累積への増分をゼロとし、旧い受理を維持します。この入力時の分類は `BmsNumber` に保持し、この特殊なSTOPの作用にだけ使います。分類は数学的な等値・ハッシュ・大小の比較に含めません。BPM03または拡張BPMで区間のBPMが変わると、分類もその値のものへ切り替わります。

有限のSTOPと通常の小節の係数には厳密値を使います。BPMと小節長がともに `1e400` のときの例です。

| 先頭のSTOP | 増分（tick） | 位置1/2（tick） | 終端（tick） |
| --- | --- | --- | --- |
| 明示的な正の無限大 | 0 | 1,200,000,000 | 2,400,000,000 |
| 有限の `1e400` | 12,500,000 | 1,212,500,000 | 2,412,500,000 |

未参照の正の無限大のSTOPなどは入力時に一括拒否しません。二進64ビットでも有限のBPMで正の無限大のSTOPを参照すると失敗します。正の無限大の小節長の時刻計算は、BPMが正の無限大や `1e400` でも失敗します。

有限のtickにできない参照時の組合せは、算術・範囲のエラーとして表に出します。NaN・無限大の汎用の算術を、有限の `Fraction` へ持ち込みません。除算後のlongの範囲外やゼロ除算を、別の値へ置き換えません。旧い版で成功し、新しい版で算術・範囲のエラーになる実際の入力が見つかった場合は、受理の互換性の問題として個別に調査します。

#### 入力不良の分類

`InvalidBmsFileException.IsInputFailure` は、解析器が包んだ不正なデータ、入力の入出力、アクセスの拒否、譜面の時刻の算術の失敗を、通常の入力不良として分類します。先読み側が、解析器の内部の例外の一覧を別に持つことはしません。

OOM、DLL、音声資源の致命的な失敗、原因不明・未設定の包まれた例外は入力不良へ変換せず、音声資源の致命的な失敗の中に算術の例外があっても分類を変えません。`#RANDOM 2147483647` での既存の上限計算の失敗は、乱数の呼出しの境界で元の例外を保持したまま入力不良に分類します。通常の範囲で乱数の実装が投げる任意の `ArgumentOutOfRangeException` は、この分類へ広げません。

入力の拒否の条件と内部の原因は維持し、[次曲の先行準備](../runtime/audio.md#次曲一件の先行準備)では、通常の入力失敗を実際に採用するときまで保留します。

### 小節内時間と制御順

直前の制御の位置を `p0`、その制御の後の分数のtickを `q0`、BPMを `b` とします。

```text
区間係数 r = 2,400,000,000 × L / b
位置pの小節内時間 q = q0 + (p - p0) × r
STOP増分 = 12,500,000 × STOP値 / b
絶対tick = 小節開始tick + trunc(q)
```

`trunc` はゼロ方向の整数化です。STOPの増分には `L` を掛けず、個別の表示用の整数のSTOP時間を、小節内の累積へ戻しません。距離0の位置の時刻は変わらず、STOPは進行の距離とは独立に、その位置で評価します。ノーツには元の位置と確定した絶対時刻だけを保持します。

同じ位置のすべてのノーツに制御前の時刻を付け、その後、小節線→BPM→拡張BPM→STOPの順に制御します。同じ種類の中の順序は安定です。同位置の各制御は制御前の分数のtickへ戻してから作用するため、STOPは最後の一つだけが後続へ作用します。最後のSTOPが未定義なら、先行するSTOPの増分も後続に残りません。

次の小節の開始は、前の小節線で確定した整数のtickです。小節間の端数の補償や、全曲での分数の累積は行いません。BPM 7・通常の長さの7小節の境界は `7 × floor(2,400,000,000 / 7) = 2,399,999,994` tickです。BPMと小節長がともに有限の `1e400` の小節では、中間の位置1/2は1,200,000,000tick、終端は2,400,000,000tickです。

#### データ末尾と0のBPM

ノーツ・08・09・地雷のデータは、奇数個の末尾の1文字を無視します。03は末尾の1文字も16進値として解釈し、位置1のイベントになり得ます。位置1の末尾のBPM 0も、制御の値と最小・最大へ反映します。

その後に計算がなければ、通常の小節の終端時刻を維持し、次の小節の位置0で03・08から正のBPMへ戻せます。戻らないまま0でない位置の進行が必要になれば、ゼロ除算を表に出します。奇数長を新しい構文の検査で拒否しません。LNや重複したノーツの解決規則は、既存の `ResolveNoteConflict` を使います。

### 譜面ビューアに渡す配置と制御

BMS/BME/BML/PMSの表示は、音声と同じ採用枝の確定済みノーツ・絶対時刻を使います。譜面を再読込み・再抽選せず、ロード時は表示に必要な宣言だけを保持し、表示を求めたときに配置を組み立てます。拍は各小節長の4倍を前小節までの拍に加算して求めます。小節線は元の番号で #000 から最終小節の先頭までを渡します。

通常・不可視・地雷・LNには同じ物理レーンの割当てを使います。BMS系では使用チャンネルの末尾8・9から7鍵、2Pチャンネルから両側と判定します。片側の鍵盤1～5は1～5、8・9は6・7、皿6は8とし、2Pは8を加えます。PMSは9鍵で、11～15と22～25の順に1～9を割り当てます。表示先のモードにないレーンは、配置から省きます。LNOBJと5x・6xは採用済みの始点と終点をレーンごとに結び、終点のないLNは始点だけを渡します。採用枝の `#LNMODE` 1・2・3で通常LN・CN・HCNを分け、省略時は通常LNです。

制御は拍順で、同位置のBPM・拡張BPMの順とSCの記載順を保ちます。STOPは同位置の最後の参照が実際に作用した秒数だけを渡し、最後が未定義なら渡しません。

- 採用枝の `#SCROLLxx` の有限倍率（0・負値を含む）を `SC` の位置に割り当てます。IDは通常は36進で大小を区別せず、明示 `#BASE 62` で区別します。音声・画像・BPM・STOPのID判定とは独立です。
- SCは既存小節のBPM・STOP前の時刻を使い、区間分割・STOPの作用・端数の切捨て・音声の曲長を変えません。SCだけの後方小節は追加しません。
- `#SPEEDxx` とSPは、SCと同じIDの規則で表示倍率を参照します。値はJavaの倍精度浮動小数点数の書式で、0・負を含む有限値を受理し、無効な宣言は既存の定義を消しません。同じ譜面位置では最後の有効なSPを、異なる位置では同値のSPも保持します。曲末より後のSPは補間に渡しますが、小節・曲長・発火を増やしません。
- SC・SPの値は音声やBGA、時刻方式を変えず、選んだ[描画方式](../ui/playback-panel.md#描画方式)でのみ使います。

表示の主BPMは[打鍵数と同点の規則](parser-compatibility.md#分布密度速度主bpm)を採用枝に適用します。通常ノーツと全LNの始点、CN・HCNの終点を、その位置で有効になるBPMに数えます。無打鍵なら初期BPMを使います。

#### BGAの発火

採用枝の `#BMPxx` は、音声等と同じIDの解釈で、宣言された名前と拡張子を保持します。資源参照一覧に登録する表記と汎用拡張子は従来の共通化を使います。04をベース、07を中段、0Aを上段とします。黒抜きは上2層の静止画だけに適用し、動画の黒は残します。ミス用の06・BMP00は通常再生のBGAに使いません。同じ小節内位置・同じ層は最後に記載された00以外の参照を採用します。00は何も変更せず、未定義IDへの発火はその層を空にします。

各層は音声と同じ制御前の発火時刻を持ち、照会時点までに最後に発火した素材と時刻を返します。同じ素材を再び参照した場合も発火時刻は更新します。0Aだけの後続小節は、譜面の終端時刻と最後のBPMから通常の小節長で計算します。標準方式では各小節境界の端数を切り捨てます。時刻を表せない0Aの位置は省きます。0Aの有無で小節数・譜面の曲長・音声を変えず、BGAの解析では素材ファイルを開きません。

### LR2 (100201)の再生時刻

内蔵再生は、選んだRANDOM枝の譜面位置を一度だけ時刻に変換します。設定の「LR2風」は、LR2 (100201) のBPM・STOP・SCROLLによる進行と、そこから決まる発音・BGA・譜面の表示を対象にします。音声書出しは標準方式、bmsonは専用の時計、ライブラリは譜面情報用の解析規則を使います。

| 譜面の入力 | LR2互換再生での扱い |
| --- | --- |
| `#BPMxx` と08 | 大文字と小文字を区別しない36進IDで、最後の宣言を参照する。経過時間は値の絶対値で計算する。未定義の初期値は−1。 |
| `#STOPxx` と09 | 宣言の先頭の十進整数が正の場合だけ、そのIDの値を更新する。正の定義が一度もなければ−1となる。正の定義の後のゼロ・負値は直前の正値を保つ。 |
| `#xxx02` | `:` の後の空白を除かない値を、`#BPMxx` と同じatof相当の規則で先頭部分を読む（`0.75abc` は0.75、`1,5` は1、`0. 5` は0）。正の場合だけその小節の長さを更新し、ゼロ・負値・NaN・数値のない定義は直前の値を保つ。`inf` や `1e400` は正の無限大の長さとして更新し、その小節の時刻を求めるときに読込みを失敗させる。標準方式の小節長の規則は使わない。 |
| BPMとSTOPの同位置 | その位置の音・画像・ノーツには到着時刻を付ける。03、08の順にBPMを適用し、同位置の最後の09により、後続位置の時刻を `STOP値 / 192 × 240 / BPM` 秒だけ動かす。この時間は小節長によらない。 |
| 特殊STOP | −1は1/192小節分だけ後続の時刻を早める。譜面位置の前後と発火時刻の前後が入れ替わることがある。再生とシークは同じ実時間順を使う。 |
| 負の拡張BPM | 値をゼロ方向に整数化して負になる最初のBPMが発火すると、その位置を逆走の基点にする。以後の正のBPMも区間の経過時間には作用するが、新しい発音・BGA・制御の受付は再開しない。既に始まった音と動画は進み続ける。 |
| `#SCROLLxx` とSC、`#SPEEDxx` とSP | 進行・表示倍率に作用せず、SCROLLの注記も出さない。 |

通常の停止では現在拍が停止位置に留まります。特殊STOPで複数の譜面位置が同じ時刻を通る場合、現在拍は譜面順で先に到達する区間を採ります。たとえばBPM 25で950 msの位置に−1のSTOPを置くと、元は950・975・1000・1025 msの発音が、それぞれ950・925・950・975 msになります。950 msちょうどでは先に到達した位置を表示し、その直後に50 ms相当の拍を飛び越えます。

特殊STOPでLNの終端時刻が始端より早くなっても、譜面順で結んだ両端を一組として表示します。時間軸の胴は両端の実時刻を結びます。演奏軸の胴は両端の譜面上の拍を結び、それぞれの印は対応する実時刻を過ぎると消えます。

逆走中の現在拍は、絶対値のBPMで求めた現在拍を基点の拍の周りで折り返した値です。後続ノーツとLNの両端は元の譜面位置を保ちます。本アプリは基点と同時刻の発音を受け付け、基点より後の発音を止めます。小節移動・密度・発音済み件数は、実際に受け付ける位置で決めます。

04・07・0Aは各層で受け付けた発火を実時刻で並べ、通常再生と前後のシークで同じ素材を選びます。動画内の位置は曲内時刻からその素材の発火時刻を引いた値です。逆走が始まった後も、既に発火した動画は同じ起点から進みます。

曲長は、配送対象となるBGM・可視ノーツ・LNの時刻と素材の長さから決めます。先に鳴った長いBGMは逆走後も曲長に含みます。負の初期 `#BPM` は互換再生の対象外です。初期BPMや参照した08の値では有限の時刻を確定できない場合も、その曲の準備を通常の譜面読込みエラーで終了します。

原版の最終ソートは発火時刻の差（ミリ秒）を整数化するため、同時刻を含む1 ms未満の差では配送順の一致を保証しません。本アプリは曲内時刻順に配送し、負BPMの基点を過ぎた新しい発火を抑止します。

比較根拠は次のとおりです。秒数・現在拍・逆走後の受付はLR2 beta3 ver100201の復元ソースとの静的比較で、原版の実行ファイルでの新規計測ではありません。先頭に鍵盤がある場合の開始前の余白、採点や結果表示までの待ち時間は対象外です。

| 比較項目 | 参照先 |
| --- | --- |
| 負BPMの逆走、負STOPの−1扱い、同位置BPMの先行、ゼロ・未定義、端数切捨て | [版別の観察記録](https://hitkey.nekokan.dyndns.info/bmsplayer_data2010.shtml)・[STOPの比較表と譜面](https://hitkey.nekokan.dyndns.info/exstop.htm) |
| 版・宣言・時計・逆走 | [復元元の版](https://github.com/GOMazk/OpenLR2/blob/583a38503555e59c4bafa49d60b9d0714c9007c2/README.md)・[宣言の読取り](https://github.com/GOMazk/OpenLR2/blob/583a38503555e59c4bafa49d60b9d0714c9007c2/LR2f.cpp#L26315-L26330)・[STOPと経過時間](https://github.com/GOMazk/OpenLR2/blob/583a38503555e59c4bafa49d60b9d0714c9007c2/LR2f.cpp#L26493-L26537)・[現在拍](https://github.com/GOMazk/OpenLR2/blob/583a38503555e59c4bafa49d60b9d0714c9007c2/LR2f.cpp#L24607-L24619)・[逆走の基点と配送](https://github.com/GOMazk/OpenLR2/blob/583a38503555e59c4bafa49d60b9d0714c9007c2/LR2f.cpp#L12608-L12725) |
| 配送順 | [原版の比較関数](https://github.com/GOMazk/OpenLR2/blob/583a38503555e59c4bafa49d60b9d0714c9007c2/LR2f.cpp#L24005-L24010)・[最終ソート](https://github.com/GOMazk/OpenLR2/blob/583a38503555e59c4bafa49d60b9d0714c9007c2/LR2f.cpp#L27065) |

### 任意の解析診断

`ParseForAudit` は解析1回分の `BmsParseOptions` を受け、実際に読んだ入力のMD5・バイト数・採用した文字コードを、解析の前にコールバックで通知します。追加の読取りは行いません。乱数源を明示的に指定でき、既存のQueueの入口の選択規則を維持します。各RANDOMを履歴へ追加した直後に、Range・Value・Used の一件の値を `RandomChoice` で一度だけ通知します。全履歴の反復のコピーや、終了時の重複した通知は行わず、途中で失敗しても完了済みの選択を回収できます。通知を指定しない本番では、通知用のコピーを作りません。

比較ツールは、同じ復号器と代替の規則を使う `DecodeForAudit` で一度だけ入力を準備し、`ParsePreparedForAudit` に本文・文字コード・MD5と、呼出し専用の options・Queue を渡します。この同期の入口の全体が parseMilliseconds の計測対象です。通常のコンストラクター・Create・LoadFile・パス版の ParseForAudit の読込みと、空ファイルでの InputRead の通知の順は変えません。複製（clone）は options を引き継ぎません。

数値の診断は任意です。入力の係数の桁数と十進指数を巨大な整数にする前に通知し、選択した小節の開始・途中・完了、演算前の作業のビット数の上限、既約な結果の分子の絶対値と分母のビット数を区別します。失敗の前の最後の観測を、完了と解釈しません。診断を指定しない本番では、ビット数の計算や高頻度のログを行いません。桁数を得るために巨大な整数を文字列化しません。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| LR2互換の同位置BPM・STOP、特殊STOP、逆走、採用枝と制御ID、atof相当の小節長 | [BMSFileLr2Timing](../../../BeMusicSeeker/Ribbit/BMS/BMSFileLr2Timing.cs)、[Lr2PlaybackClock](../../../BeMusicSeeker/Ribbit/BMS/Lr2PlaybackClock.cs)、[BMSFile](../../../BeMusicSeeker/Ribbit/BMS/BMSFile.cs) の02 | [Lr2PlaybackTimingTests](../../../tests/BeMusicSeeker.Core.Tests/Chart/Lr2PlaybackTimingTests.cs) が発音時刻・現在拍・逆走後の受付・読込み失敗の条件を確認する。同じテストの `Lr2MeasureLengthReadsTheLeadingNumberLikeAtof` は後続の文字・`,`・空白を含む小節長を、`ExponentExtendedBpmGivesTheSameStartInBothModes` は指数表記の拡張BPMと同位置のSTOPを両方式で同じ時刻に評価することを確認する。[PlaybackChartViewerTests](../../../tests/BeMusicSeeker.Core.Tests/Playback/PlaybackChartViewerTests.cs) は特殊STOPを挟むCNの頭・終端・胴を、前後の位置から両軸で照合する。 |
| 再生方式の選択と長音の途中シーク、書出しの標準時刻 | [NextSongPreloadOwner](../../../BeMusicSeeker/Models/Playback/NextSongPreloadOwner.cs)、[BmsAudioFrameSchedule](../../../BeMusicSeeker/Ribbit/BMS/BmsAudioFrameSchedule.cs) | [先読みの採用](../../../tests/BeMusicSeeker.Core.Tests/Playback/NextSongPreloadOwnerTests.cs)、[再生パネル](../../../tests/BeMusicSeeker.Windows.Tests/Playback/PlaybackViewerPanelTests.cs)、[実時間の音声予約](../../../tests/BeMusicSeeker.Windows.Tests/Playback/BmsRealtimeAudioSchedulerTests.cs)、[書出し](../../../tests/BeMusicSeeker.Windows.Tests/Playback/BMSAutoPlayWriterTests.cs)が同じ曲の開始・時刻変更・フレーム位置・終端を確認する。 |
| 有限の正規形、既定値、符号、任意精度の演算、整数の範囲、巨大な比のdouble化、decimalの位取り | [Fraction](../../../BeMusicSeeker/Ribbit/Math/Fraction.cs) | [FractionTests](../../../tests/BeMusicSeeker.Core.Tests/Chart/FractionTests.cs) が、独立した整数比と `2^160` の代数式で確認する。 |
| 小節の境界、tickの直前の小数のBPM、分数のSTOP、小節長とSTOP、有限であふれる文字列、旧い正の値の検査 | [BMSFileTiming](../../../BeMusicSeeker/Ribbit/BMS/BMSFileTiming.cs) | [RibbitBmsFileTimingTests](../../../tests/BeMusicSeeker.Core.Tests/Chart/RibbitBmsFileTimingTests.cs) の `MeasureBoundariesDiscardFractionalTicksInsteadOfCompensatingLater`、`DecimalBpmAboveOneTickBoundaryProducesZeroTicks`、`StopsAccumulateFractionalTicksAndIgnoreMeasureLengthMultiplier`、`FiniteOverflowTextRemainsExactAndUnderflowKeepsTheOldPositiveGuard`。 |
| 数値の先頭部分の規則（十進・桁区切り・指数・16進・無限大・続く文字）、定義ごとの範囲の検査と無効な上書き、整数の定義の維持、ASCIIの空白、奇数の末尾、同位置の制御とSTOP、明示的な正の無限大のBPMと特殊値の参照の成功・失敗の境界 | [BmsNumericPrefix](../../../BeMusicSeeker/Ribbit/BMS/BmsNumericPrefix.cs)、[BMSFile](../../../BeMusicSeeker/Ribbit/BMS/BMSFile.cs)、`BMSFileTiming.TryParseNumber` / `TryParseDouble`、[BmsNumber](../../../BeMusicSeeker/Ribbit/BMS/BmsNumber.cs) | 同じテストの `SevenNumericDefinitionsReadTheLeadingNumberWithTheSameRule` は7定義が同じ入力から同じ厳密値・最も近いdoubleを読むことを、`UnreadableAndOutOfRangeInputsKeepPreviousValues` は数値のない入力と定義ごとの範囲外の値で前の値が残ることを、`IntegerDefinitionsKeepReadingTheWholeValue` は整数の定義が文字列全体を読むことを、`HexadecimalNumbersRoundOnceToTheNearestBinary64` は `BmsNumericPrefix.NearestHexadecimal` が16進数を正規数・非正規化数の範囲で二重丸めせず最も近い二進64ビットの値へ一度だけ丸めることを確認する。`NumericInputAndEventTicksAreIndependentOfCurrentCulture`、`OnlyMeasureLengthRemovesAsciiSpacesWhileOtherDefinitionsReadTheLeadingNumber`、`OddDataTailsKeepTheirChannelSpecificMeaning`、`SamePositionControlsStampNotesBeforeChangesAndOnlyLastStopAffectsLaterTime`、`ExplicitInfiniteBpmHasZeroCoefficientAndUnusedInfiniteStopIsAccepted`、`ReferencedInfiniteLengthAndFiniteBpmInfiniteStopPreserveParsingFailure`。 |
| 数値の入力の地域非依存、小数点・桁区切り・符号・特殊値と整数の分岐 | [BmsNumericPrefix](../../../BeMusicSeeker/Ribbit/BMS/BmsNumericPrefix.cs)、[BMSFile](../../../BeMusicSeeker/Ribbit/BMS/BMSFile.cs)、[BMSFileTiming](../../../BeMusicSeeker/Ribbit/BMS/BMSFileTiming.cs)、[StringExt](../../../BeMusicSeeker/Ribbit/Util/Extensions/StringExt.cs) | 同じテストの `NumericInputAndEventTicksAreIndependentOfCurrentCulture` は、同じ入力を ja-JP/en-US/de-DE/fr-FR/th-TH/ar-SA と符号を変えたカルチャへ渡し、数値・発音・STOP・終端のtickを検査する。`SevenNumericDefinitionsReadTheLeadingNumberWithTheSameRule` は de-DE で同じ先頭部分の規則を、`ExplicitInfiniteBpmHasZeroCoefficientAndUnusedInfiniteStopIsAccepted` は同じ特殊値の異なるカルチャでの扱いを検査する。 |
| 03の奇数の末尾のBPM 0の保持、係数を使わない終端・次の小節の先頭での正のBPMへの復帰、0でない進行でのゼロ除算 | [BMSFileTiming](../../../BeMusicSeeker/Ribbit/BMS/BMSFileTiming.cs) | 同じ時刻のテストの `TerminalOddZeroBpmKeepsItsControlAndTheAlreadyStampedMeasureTime` は位置1の小節線・BPMの時刻と値0の保持を、`NextMeasureStartCanRestorePositiveBpmBeforeAnyPositionAdvance` は03・08での復帰を検査する。`ZeroBpmStillFailsWhenTheNextMeasureNeedsNonzeroPositionAdvance` は、復帰しない場合の解析失敗を確認する。 |
| 二進64ビットへ丸めると正の無限大になる有限のBPMの下での特殊なSTOPのゼロの作用、有限のSTOPと小節の係数の厳密性、BPM変更時の分類の切替え | [BmsNumber](../../../BeMusicSeeker/Ribbit/BMS/BmsNumber.cs)、`BMSFileTiming.TryParseNumber` / `CalculateMeasureTiming` | 同じテストの `HugeFiniteBpmKeepsInfiniteStopZeroAndFiniteStopExact` は、個別のSTOP・中間・終端のtickと、入力の分類に依存しない等値・ハッシュを確認し、`TempoChangeReplacesTheInitialInfiniteStopInputClassification` は03・08の後の失敗を確認する。`ReferencedInfiniteLengthAndFiniteBpmInfiniteStopPreserveParsingFailure` は、有限の `1e400` のBPMの下での正の無限大の小節長の失敗も確認する。 |
| 再生・書出しの時間の接続、独立したフレームの期待値 | [BMSPlayer](../../../BeMusicSeeker/Ribbit/BMS/BMSPlayer.cs)、[BMSAutoPlayWriter](../../../BeMusicSeeker/Ribbit/BMS/BMSAutoPlayWriter.cs) | [BMSPlayerControlTests](../../../tests/BeMusicSeeker.Core.Tests/Playback/BMSPlayerControlTests.cs)、[BmsAudioFrameScheduleTests](../../../tests/BeMusicSeeker.Core.Tests/Playback/BmsAudioFrameScheduleTests.cs)、[BMSAutoPlayWriterTests](../../../tests/BeMusicSeeker.Windows.Tests/Playback/BMSAutoPlayWriterTests.cs)、[BmsRealtimeAudioSchedulerTests](../../../tests/BeMusicSeeker.Windows.Tests/Playback/BmsRealtimeAudioSchedulerTests.cs) の `ParsedTempoStopAndMeasureChangesMatchIndependentWriterAndRealtimeFrames` の既存の期待値を維持する。 |
| 採用枝のBGA素材と基数、同位置の重なり、巻き戻し、追加レイヤーと曲終端 | [BMSFileDisplay](../../../BeMusicSeeker/Ribbit/BMS/BMSFileDisplay.cs)、[BMSFileTiming](../../../BeMusicSeeker/Ribbit/BMS/BMSFileTiming.cs)、[PlaybackBgaTimeline](../../../BeMusicSeeker/Ribbit/BMS/PlaybackBgaTimeline.cs) | [PlaybackDisplayDataTests](../../../tests/BeMusicSeeker.Core.Tests/Chart/PlaybackDisplayDataTests.cs) の `BmsBgaUsesSelectedDefinitionsAndRestoresLayersWhenSeeking`、`BmsUpperLayerAfterLastMeasureDoesNotExtendTheChart`、`BmsUpperLayerCannotInvalidateAudioAtTerminalZeroBpm`。 |
| 明示的な正の無限大のSTOP・小節長の失敗理由の表示言語 | [BMSFileTiming](../../../BeMusicSeeker/Ribbit/BMS/BMSFileTiming.cs)、[表示リソース](../../../BeMusicSeeker/Properties/Resources.resx)、[言語辞書](../../../lang) | [LocalizationResourceParityTests](../../../tests/BeMusicSeeker.Core.Tests/Localization/LocalizationResourceParityTests.cs) の全件の検査で、アクセサー・6言語のキーと空でない値・日本語の正本との一致を確認する。上の有限でない参照のテストで、失敗の条件と例外の種類を維持する。 |
| 実際の入力の識別、指定した乱数・途中の履歴、任意の診断 | [BmsParseOptions](../../../BeMusicSeeker/Ribbit/BMS/BmsParseOptions.cs)、`BMSFile.ParseForAudit` | 同じ時刻のテストの `AuditReportsEachUsedAndSkippedRandomChoiceOnceInOrder` と `AuditKeepsOnlyCompletedRandomChoicesWhenTheNextSelectionFails` が、本番の監査APIの順序・回数と途中の失敗での回収を直接検査する。比較ツールの準備済み本文の入口は、対象の実行ツールのビルドと差分の点検で確認する。実譜面の比較に基づく性能・受理の互換性の評価は[採用判断](../../decisions/ribbit-exact-timing-adoption.md)を参照する。 |
| 乱数の上限の既存の拒否と通常の入力失敗の分類、任意の乱数の故障の保持 | [BMSFile](../../../BeMusicSeeker/Ribbit/BMS/BMSFile.cs)、[NextSongPreloadOwner](../../../BeMusicSeeker/Models/Playback/NextSongPreloadOwner.cs) | [NextSongPreloadOwnerTests](../../../tests/BeMusicSeeker.Core.Tests/Playback/NextSongPreloadOwnerTests.cs) の `InputFailure_IsReturnedOnAdoptionWithoutRetry` と `DiscardedFailure_SuppressesOnlyOrdinaryInputErrors` が、上限であふれる入力を実際の解析器で確認する。[RibbitBmsFileTimingTests](../../../tests/BeMusicSeeker.Core.Tests/Chart/RibbitBmsFileTimingTests.cs) の `AuditKeepsOnlyCompletedRandomChoicesWhenTheNextSelectionFails` は、通常の範囲での分類されない故障・任意の引数の例外を入力不良に変換しないことを確認する。 |
| SPの定義と参照、末尾のSPEEDと曲長の独立 | [宣言・採用枝](../../../BeMusicSeeker/Ribbit/BMS/BMSFile.cs)、[表示用の拍と時刻](../../../BeMusicSeeker/Ribbit/BMS/BMSFileDisplay.cs)、[時刻の付与](../../../BeMusicSeeker/Ribbit/BMS/BMSFileTiming.cs) | [表示データ](../../../tests/BeMusicSeeker.Core.Tests/Chart/PlaybackDisplayDataTests.cs)で基数・採用枝・無効値・同位置の上書きとLR2風で無視すること、末尾の曲長と既存の発火の維持を確認します。 |
| 採用枝の表示配置、LN種別、小節線、SCのIDと時刻、実効STOP | [BMSFileDisplay](../../../BeMusicSeeker/Ribbit/BMS/BMSFileDisplay.cs)、[BMSFileTiming](../../../BeMusicSeeker/Ribbit/BMS/BMSFileTiming.cs) | [PlaybackDisplayDataTests](../../../tests/BeMusicSeeker.Core.Tests/Chart/PlaybackDisplayDataTests.cs) のBMS用のケースが、選択枝・物理レーン・拍・時刻・発音と曲長の維持を確認します。上記の `SamePositionControlsStampNotesBeforeChangesAndOnlyLastStopAffectsLaterTime` は実効STOPだけを表示へ渡す条件も確認します。 |

## 関連資料

- [音声再生](../runtime/audio.md)
- [譜面ファイルの読取り](chart-file-reading.md)
- [テスト検証](../development/testing.md)
