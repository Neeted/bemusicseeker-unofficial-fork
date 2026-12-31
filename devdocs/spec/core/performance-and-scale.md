# データ規模と性能

## 目的と適用範囲

カタログ・DB・索引・キャッシュと、導入・削除・走査・一覧・起動の性能要件と受入条件を定めます。対象は新規実装と変更箇所です。全経路を代表規模で測定済みとは見なさず、既存の未達は制約として示します。無関係な経路の全面改修は求めません。

索引の所有・識別・更新の規則は[データと索引](data-and-indexes.md)、受付と並行可否は[操作の競合ポリシー](operation-concurrency-policy.md)を正本とします。

## 用語

[共通用語集](../glossary.md)の実時間、処理量、差分、計測点、分割問い合わせを使います。`Δ` は変更対象、`P` は一操作のパッケージ数です。カタログと索引の規模を表す記号は[代表規模](#代表規模)に示します。

## 仕様

### 優先するもの

同じ仕事を正しく完了するまでの実時間の短縮と処理量の向上を最優先にします。最初の表示を早めるために処理を後回しにした場合も、その完了と次の操作への影響まで測ります。

- 索引の保持、計算結果の再利用、一括処理、独立した計算の並列化を認めます。メモリ節約のために同じDB取得、ファイル読取り、ハッシュ計算、解析、索引構築を繰り返しません。
- CPU使用率・常駐メモリの高さだけで不合格とせず、固定の上限、キャッシュの最小化、並列度の最大化を目標にしません。ロック・I/Oの競合、GC、ページング、一時コピーが遅延の原因なら減らします。資源の上限を設ける場合は理由と速度への影響を示します。
- メモリ不足、停止、破損、不要な旧世代の無期限の保持、取消・終了・WPFのスレッド制約の違反は許容しません。

走査・同期・保守などで、キューの受取り・追加や同期待機のために操作中ずっとブロックする段は、[`BlockingPipelineStage`](../../../BeMusicSeeker/Models/Utils/BlockingPipelineStage.cs) で専用スレッドに置きます。並行操作や呼出元とスレッドプールを奪い合い、スレッドの増加待ちで停滞するのを防ぎます。段の内部の短い並列ループにはスレッドプールを使います。

### 代表規模

設計・検証では少なくとも次の規模を想定します。入力上限ではなく、より大きい入力を切り捨てません。実測の内訳、比較に使う版と条件は[代表ライブラリの測定記録](../../acceptance/performance-reference-2026-09-09.md)を参照します。

| 対象 | 代表規模 | 数え方・制約 |
| --- | --- | --- |
| 所持譜面数 `C` | 約21万譜面 | BMS約21万行（`song`）とBMSON約1千行（`bmson_song`）が混在。BMSONをLR2の `song` に入れない。同じMD5の複数配置を含み、ハッシュの種類数とは異なる。 |
| 譜面フォルダ数 `D` | 約3万 | 直下、祖先込み、物理列挙を区別。DBのフォルダ行も3万行台で、通常・祖先・独自出力の範囲を区別する。 |
| 逆引きキー数 `K` | 約800万 | 音声・画像・動画のカテゴリ別キー数の合計。実ファイル数ではない。 |
| フォルダ別リソース登録数 `E` | 約1,200万 | 譜面フォルダごとに数え、複数フォルダに関係する登録も含む。 |
| 列挙件数 `F` | 約1,200万 | 列挙した仕事量。異なるキーの数とは別。 |
| 譜面情報など | 各約21万件 | `chart_digest_map`、`chart_info`、`maintenance`。部分的なキャッシュ、所持主体のない情報、解析失敗を区別する。 |
| プレイリストの項目数 `L` | 約500表・約58万項目 | 同一譜面の複数表への所属と未所持項目を含む。 |
| 独自フォルダ出力 | 約31万件 | 物理出力を数え、DB行数・表数と区別する。 |
| スコア・IR | 約2万行の読込み | 履歴の総数や容量を表さない。 |

件数だけではDB・索引の容量、文字列・BLOBの長さ、逆引きの候補数の分布は決まりません。必要な比較ではファイル容量、実際の行数・索引・キーの分布も記録します。

操作の基準は単一のパッケージと20個のZIPの一括投入です。一つのパッケージに複数の譜面と数百のリソースが入る場合を想定し、リソース数が千件級の入力も検証します。共有リソース、逆引きの変更が0件の場合、物理的な存在確認の回数を区別します。パッケージごとのリソース数の分布・最大値は未測定です。

[導入先推定](../library/install-estimation.md)は通常10,000ファイル未満を想定します。ディレクトリ型パッケージの[推定用探索の上限](path-length-and-io.md#推定用探索の上限)はルートごとに既定で50,000項目です。超過時は不完全な候補を渡さず警告します。ライブラリ全体の上限ではありません。

### 全件処理と局所処理

局所的な変更の仕事量は、主として、変更対象・関連キー・必要な祖先に依存させます。小さい操作の反復と巨大な集合が掛け合わさる `O(P*C)`、`O(P*K)`、`O(ΔD*K)` は、退行のリスクです。処理をコンストラクター・プロパティ・別の管理主体へ移しても、仕事量は減りません。

| 経路 | 要件 |
| --- | --- |
| 起動・明示的な全走査 | 必要な全件の構築は認める。同じ世代の同じ入力を、段階ごとに読み直さない。完全性と代替の経路の条件を維持する。 |
| 初回の索引取得 | 初回のコストを明示し、同じ世代の構築を共有する。パッケージごとに再構築しない。 |
| 少数の導入・移動・削除 | 内側の反復で、全カタログ・全逆引き・全プレイリストを走査・複製・整列しない。 |
| フォルダ判定・LR2同期 | 対象のパス、関連フォルダ、祖先を既存の索引から得る。少数の存在確認だけのために、全BMSの一覧を作らない。 |
| 複数の対象の変更 | 一操作の変更セッションで、前処理、DB・索引の反映、LR2同期、必要な公開を集約する。 |
| 一覧の絞込み・整列 | 全件が必要な問い合わせと、可視行の表示を分ける。無関係な更新で全順序を捨てない。 |
| 統合候補一覧の安全性確認 | グループごとに逐次走査し、各フォルダの列挙は一回。所持譜面は既存の索引で対象フォルダに絞る。グループ間の重なりは全グループのフォルダ索引を確認ごとに一度作って調べ、全所持譜面の反復走査や全フォルダの総当たりをしない。 |

統合候補一覧の安全性確認では、資源・保護対象のうち比較が必要な同名ファイルだけを読み、相手ごとに読み直しません。モデルのロックやDBトランザクションを保持したままファイルを読みません。

| ファイル | 全量を読む範囲 | 上限を超える場合 |
| --- | --- | --- |
| 音源・静止画 | サイズを問わない | 対象外 |
| 動画 | 192 KiB以下 | 先頭・中央・末尾の各64 KiBだけ |
| その他の資源 | 32 MiB以下 | 先頭・中央・末尾の各64 KiBだけ |

共通の所持集合から形式別の範囲を読む場合は、前に並ぶ形式の件数に比例する読み捨てや、範囲の末端より後の訪問をしません。項目ごとの木の添字検索や全範囲の事前の複製を避け、途中で打ち切る列挙での範囲内の先読みは、実際の訪問として計測します。通常一覧のBMS専用の表示は、捕捉の前からBMSONの準備・整列を省きます。背景の件数によらない範囲取得と、捕捉後の不変性は、[データと索引](data-and-indexes.md#共通現在値の格納識別順序)の対応表で確認します。

全件処理が本当に必要な場合は、規模、頻度、既存の索引で代替できない理由、比較区間と結果を示します。「変更不能だから」「安全側だから」だけで全件の複製を選ばず、計算量と、定数項・候補数・実測を併せて評価します。

#### 祖先リソースの更新

[資源索引への反映](../library/mutations.md#資源索引への反映)では、祖先の配下すべてを読み直さず、変更に触れた資源の差分だけを適用します。

- 祖先は既存の項目への点検索で選び、配列の更新は一操作で一度だけ行います。逆引きは値が変わったキーだけを書き、祖先の全キー（最大で約800万）を処理しません。
- 列挙は変更したフォルダに限り、必要なフォルダをまとめて一度に行います。譜面が残るフォルダと祖先は列挙しません。全資源名を常時保持することもしません。
- 少数の対象のために、新しい全カタログの走査や全項目の複製を追加しません。既存の移動処理の全キーの照合とは区別します。
- 検証では、対象・祖先・資源を固定して、無関係な背景の項目と、同じ親の譜面数を別々に増やし、項目の訪問、変更、逆引きの書込み、実際の列挙の範囲・件数がどちらにも比例しないことを確認します。
- [比較条件と受入](#比較条件と受入)に従い、変更前後のReleaseを原則各5回以上測ります。操作の終端までと列挙の区間を分け、初回と再利用時を別に比較します。変更前にもあった祖先の不整合を、版間で結果が同じという理由で合格にしません。小さな合成入力だけで代表規模の合格を主張しません。

### 再利用と保存

スナップショットには、既存の世代、構造共有、差分、影響範囲だけの変更不能な値を使います。公開済みの可変な配列を、保護なしで共有しません。変更なしの判定の前に巨大な辞書を複製して捨てず、対象のキー・カテゴリ・候補集合で判定します。逆引きが変わらなくても、フォルダの対応は変わり得ます。

実際の変更も操作の中で集約し、中間の読取りが必要とする世代、部分成功、失敗時の旧いスナップショットを守ります。結果記録には利用先が必要な事実だけを持たせ、全パスの二重の整列や索引の再作成を固定費にしません。失効の範囲は入力の依存に合わせ、同じ失効に対する再構築は既存の集約の境界を使います。

同じパッケージの列挙・バイト列・ハッシュ・解析結果は、有効期間の範囲で再利用します。同じ内容でも、新しい保存先でのリソースの存在確認は別です。外部の変更、削除の結果、解析器・スキーマの版など、再確認が必要な条件は明示します。必要な警告や確認を落とす短縮は認めません。物理的な処理は、件数に加えて、容量、同一・別のボリューム、展開済みか、削除の方式、失敗・再試行の数も記録します。

#### DBの読取りと書込み

DBは、問い合わせの数だけでなく、読み出す行数・列・索引を確認します。少数のパスの処理を、全テーブルの取得後の絞込みに戻しません。既存のDB窓口で、パラメーター化、集合での取得・更新、分割問い合わせを使います。パスの識別、同じハッシュの複数の所持、動作モード、部分的なキャッシュの意味を変えません。

起動時に楽曲カタログ・`maintenance`・譜面情報の補完読込みの方式を、変更不能な `BmsDatabaseLoadOptions` に固定します。`ApplicationRuntimeOptions` から各DB窓口と初期化サービスへ渡し、読込みごとに環境変数を再参照しません。同一プロセスで別の構成を作っても先の構成には影響しません。

| 環境変数の値 | 読込み方式 |
| --- | --- |
| `sqlite_net`（大文字小文字を区別しない） | プロバイダーで行を読む（`false`）。 |
| その他 | 生の値を読む（`true`）。この方式に固有の列の射影と型の保持を維持する。 |

起動時の `chart_info` と `playlist_entry` の生の射影は、SQLiteのINTEGER・REALを型のまま読み、必要な文字列の列だけを取得します。毎行の文字列配列やボックス化、全行のORM化を中間の段階に増やしません。現在の行は同期的なコールバックの中だけで借用し、コールバック先は未公開のモデルを生成するだけとします。読取りの途中で、DB・UI・他の管理主体のロックへ再入しません。従来の文字列のAPIも同じ読取りの経路を共用し、元の例外とSQL文の解放を維持します。値の解釈は次のとおりです。消費側の既定値と行の採否は、各機能の仕様に従います。

| 型 | 解釈 |
| --- | --- |
| 整数 | INTEGER、またはInvariantな整数のTEXT。Int32の範囲外とREALは不適合。 |
| `double` | REALは直接、INTEGERは明示的に変換する。TEXTだけをInvariantな浮動小数点・桁区切りとして解釈する。 |
| `bool` | INTEGERの非0、またはTEXTの真偽の字句・Invariantな整数の非0。REALはfalse。 |
| NULL・不適合 | nullableはnull、それ以外はfalse。文字列の欄の数値風のTEXTを再解釈しない。 |
| 日時 | 範囲内のINTEGERのticks、または旧いTEXTのticksから作る。地域に依存する日付の推測をしない。 |

### SQLiteの競合待機

楽曲DB・スコアDBの接続では、SQLiteのネイティブなbusy待機を60秒に保ちます。

- `SQLiteConnectionEx` は、DeleteとInsertOrReplaceを含むSQLの外側で、BusyとLockedを再試行しません。
- Commitも一回だけ実行し、失敗を呼出元へ返します。プロバイダーはCommitに失敗するとトランザクションの内部状態を解除してrollbackを試みるため、Commitを再び呼んで正常扱いに変換しません。

この待機の設定は、一回の競合待機の設定です。通常のSQLの実行時間や、終了処理全体の期限ではありません。終了時は[終了](../runtime/shutdown.md)の実際の終端の待機に従います。

### 操作単位の反映

競合する操作の受付と、受理後の計算の並列度は別に決めます。物理処理や判定が逐次でも、先行するパッケージの成功は操作内の成功差分で伝え、対象ごとに確定しません。

一回の確定要求につき一つの変更セッション（`LibraryMutationSession`）に成功した旧新の事実を集めます。DB、保存行、参照、所持集合、逆引き、関連キャッシュ、LR2、必要な公開は各管理主体へ原則一回だけ反映します。SQLの分割や別DBのトランザクションは認めますが、全体処理を対象数だけ繰り返しません。

事前に判断できるスキップ・衝突・古い対象は通常の結果に集約します。予期しない例外では安全でない後続を止め、成功済みと未確認の対象を残します。全対象の巻戻しは求めません（[ライブラリ変更](../library/mutations.md)、[ファイルとDBの整合性](../library/file-db-consistency.md)）。

取り込みの自動推定は、確定後も同じ論理的な受付の中で直接待ちます。準備済みの入力元のリソースと、所持・未所持の分割を、同じ操作の中で再利用し、競合後の再捕捉・再評価を通常のコストに含めません。単一の対象の候補の並列度は `max(1, CPU数-1)`、一括の対象は外側を並列にして候補の内側を1とすることを維持します。受付は、開始したすべてのTaskと後片付けの終端まで保持します。

### 計測する完了範囲

主な指標は操作の実時間です。CPU時間、割当量、GC、常駐量は、原因の調査に使います。処理量は、譜面/秒、リソース/秒、バイト/秒など、単位を示します。

| 操作 | 比較する範囲 |
| --- | --- |
| ZIPの投入・保留の準備 | 受理から、展開・発見・分類・保留の登録・必要な推定結果まで。登録と推定の完了は分けてよい。 |
| 導入 | 確認後の受付から、必要な物理変更・DB確定、正本と譜面情報の反映、公開・後片付け・終端まで。 |
| 削除・移動・統合 | 受付から、対象の処理、カタログ・逆引き・LR2、後片付け、終端まで。失敗の件数・状態も比較する。 |
| 起動 | 導入の準備、操作の解禁、必須の初期化、後続処理を分ける。スケジューラーの外の処理も区別する。 |
| 再読込み・保守・補完解析 | 発見から、必要な読取り・計算・保存・反映まで。変更・不変・スキップ・総数を示す。 |
| 一覧・プレイリスト | 受付から、正しい検索・整列結果の反映と有用な描画まで。後続の集計・先行読込みは別に記す。 |

利用者の回答待ちと候補の計算、待ち行列・ロックの待機、必須の表示、任意の先行読込みを分けます。遅延の区間を外へ移しただけで改善としません。入れ子や並列の累積時間を独立した区間として合算せず、計測名と実際の範囲を揃えます。範囲を変更した場合は、旧い値と比較できるかを示し、未計測・欠測を0で補いません。

### 変更セッションの集約診断

`LibraryMutationSession.Commit` が返る時点の集約値を、排他権の解放後に、計測点 `library_mutation_session_apply_done` として一回記録します。作業中の一時的な集計と、変更不能な `LibraryMutationSessionApplyCounts` を使い、永続的な状態や対象ごとの同期ログを増やしません。

| フィールド | 意味 |
| --- | --- |
| `reason` / `changeCount` | 診断名と、受理した確定変更の数。理由の文字列で挙動を分岐しない。 |
| `durableCommit` / `requiredFailure` | この時点の永続確定と、必須処理の失敗。物理変更を取り消す値ではない。 |
| `catalogApplyCount` | カタログの移転・削除の反映を試みた回数。 |
| `installedTargetApplyCount` | 導入先・導入行の反映を試みた回数。カタログの反映とは別の系統。 |
| `packageReferenceApplyCount` | カタログの変更に伴うパッケージ参照の反映を試みた回数。導入行の書込みや、個別の物理的な完了の数ではない。 |
| `reverseLookupApplyCount` | 移動・除去・差分の事実を、リソースの管理主体へ渡した回数。反映する事実がなければ0。SQLの分割数・フォルダ数ではない。 |
| `lr2SyncCount` | LR2同期の管理主体の呼出しの数。モードが無効、またはBMSの変更がなく内部の処理が不要でも、呼出しは数える。 |
| `requiredPublicationCount` | 準備した通常の通知のグループの数。後の必須の失敗で非公開になり得る。通知先の実行・成功の数や、失敗の診断の数ではない。 |
| `folderDbTargetRows` | 移転成功の結果記録にある、実際の既存のフォルダ行の数。要求したパスの数ではない。対象なし、またはDB失敗で成功の記録がない場合は0。 |
| `folderDbFullScanCount` | カタログの移転でのフォルダの全件取得の数。完全一致の分割問い合わせだけを使うため0。別の目的のLR2の全体同期は含めない。 |

同じ時機に、確定の段階ごとの経過時間を `library_mutation_session_commit_phases` として一回記録します。時間は環境で変わるため、反映回数や操作の結果記録へ含めません。

| フィールド | 範囲 |
| --- | --- |
| `storageApplyMs` | TXTの判定からDB保存と、それに続く共通の反映まで。 |
| `sourceCleanupMs` | 入力元の後片付けと、導入項目への反映の合計。 |
| `resourceScanMs` / `scannedResourceFiles` | 資源索引への反映で行った列挙の時間の合計と、成功した列挙で得た音声・画像・動画のファイル数。フォルダ削除の直前の読取りは確定より前に行うため含まない。列挙が不要なら `none`。 |
| `resourceIndexApplyMs` | 資源索引の反映。 |
| `existingChartCollectionMs` / `existingCharts` | 導入後に再評価する既存譜面の収集と件数。 |
| `installMaintenanceMs` | 導入保守と、追加譜面の詳細情報の生成。 |

段階は互いに重なりません。到達しなかった段階は `none` とし、失敗しても到達した段階は残します。

推定先導入では、次の二行も操作ごとに高々一回記録します。その段階へ進まずに終わった操作では行を出しません。出力した行の中の未到達は、同じく `none` です。

- `estimated_install_admission`：自動取り込みの継続での、候補計画、同梱物の列挙、変更範囲の準備、受付の判定の時間と、選択・許可・未処理の件数。
- `estimated_install_move_phases`：移動の計画、受付の判定、物理的な準備（コピー・改名）の時間の合計。三つは重ならない。

`library_mutation_session_apply_done` の各回数は呼出しの直前に加算し、途中で失敗しても到達した段階を残します。未到達は0、変更なしは全て0とし、失敗後に成功用の固定値へ置き換えません。正常な複数の対象の操作で、同じ反映が対象の数に比例して増える状態は、構造上の退行です。

この計測点はセッションの反映の範囲であり、操作全体の完了ではありません。同じ受理済みの操作の権限を借用する確定後の保守（統合後のリソースの再検査など）と、最終の表示は、この後に続きます。その失敗は同じ結果の `WithFinalizationFailure` へ保持し、すでに数えた反映の回数は変えません。

### 比較条件と受入

基本のシナリオは、同じ検証用のファイル・DB・設定へ20個のZIPを保留として投入し、既所持の警告を無視して導入し、新規の画面からその追加譜面を削除する操作です。実際に利用中のライブラリではなく複製を使い、各測定の前に状態を復元します。「削除したから元どおり」とは仮定しません。合成した入力では、その入力の正しい件数を期待値にします。

変更対象に応じて、次のようなケースを選びます。全組合せの毎回の実行は要求しません。

- 固定の差分で背景の規模を増やす。固定の背景で1個と20個を比べる。
- 1・3譜面と、100・500・1,000リソースを組み合わせる。
- 逆引きの変更なし、空のカテゴリ、少数のキー、大きい候補集合を使う。
- 複数の所持、形式の混在、入れ子、部分失敗を通す。
- 初回と再利用を分ける。

基準の版は、通常は変更直前のコミットです。既知の古い退行を調べる場合も、その版を別の基準として示します。次の条件を揃えます。

- 実行物とビルド設定、ハードウェア・OS・ランタイム。
- DBと入力、設定・表示列、Everything、容量、キャッシュ、並行処理、ログ。

通常は各版5回以上を目安に交互に測り、全値・中央値・範囲を記録します。初回・再利用・起動直後は分けます。一括投入したパッケージの数を反復回数にせず、少数の標本から安定したp95や有意差を主張しません。

| 受入の観点 | 判定 |
| --- | --- |
| 同等性 | 結果・安全性・警告を維持する。 |
| 完了時間 | 再現する悪化を他の操作の短縮で相殺しない。後処理や次の操作への遅延の付替えも調べる。 |
| 仕事量 | 局所変更で全件処理を増やさず、反映回数と実測の両方で確認する。 |
| 測定の限界 | 未測定・条件不足は明記する。機能テストの成功だけでは代表規模での性能を判定しない。基準データと反復測定なしに秒数目標や許容退行率を決めず、検証の制限時間をアプリの性能予算にしない。 |

管理出力との交差判定は、操作で捕捉した出力基点だけを使い、対象ごとのDB・表の一覧の読取りと、全所持譜面の走査・複製を追加しません。日常の非交差のライブラリの反映とプレイリストの反映は並行し、全体同期の一括生成・短期のDBの保護・大規模な入力の再利用を維持します。

設計・報告には、対象の入口、規模と差分、全件処理の回数、再利用と失効、逐次の境界、計測する完了範囲、結果の同等性、実測と制約を短く示します。専用の台帳や、全変更への大規模な測定は要求しません。

### 設定画面の構築とルート候補

設定の表示要求から最初の `OnContentRendered` までは、ウィンドウの構築、各ページの構築、音声一覧の背景処理の実行を、別の区間として記録します。未訪問のページは生成しません。

一回のLR2ルート候補の取得では、出力先の除外集合とプレイリストの全件スナップショットを、現在の計算と変更前の計算で共有します。候補が0件、または現在・対象の変更前のROOT出力先が共に空なら、全件スナップショットを取得しません。次の取得は新しい入力を捕捉し、永続的なキャッシュは増やしません。計測の入口・終点、失敗・表示の寿命、回帰の検証は[設定](../runtime/settings.md#初回表示とページの寿命)を正本とします。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 資源索引への反映の仕事量と、背景・親の譜面数の分離 | [`LibraryMutationSession`](../../../BeMusicSeeker/Models/Library/BMSLibrary.LibraryMutationOwner.Session.cs)、[`ChartDirectoryScanBuilder`](../../../BeMusicSeeker/Models/Utils/Scanning/ChartDirectoryScanBuilder.cs) | [`BmsLibraryFolderRenameRefreshTests.FolderMutation_RefreshesExistingAncestorsOnceFromFinalFilesystem`](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/BmsLibraryFolderRenameRefreshTests.cs) が、小さい背景と親の譜面の改名・移動で、実際に列挙したルートと返却したファイル数、項目の訪問、祖先の項目の書込み回数を確認する。Performanceの [`FolderMutation_WorkScalesWithAffectedAncestors`](../../../tests/BeMusicSeeker.Performance.Tests/Maintenance/BmsLibraryFolderRenameRefreshTests.cs) が、背景と親の譜面数を別の条件で増やし、必要な祖先の仕事量が譜面数に比例しないことを担当する。変わったキーだけの逆引きの書込みは [`DirectoryResourceLookupCacheTests.ApplyDelta_WritesOnlyChangedHashesAndKeepsSelfOwnedValues`](../../../tests/BeMusicSeeker.Core.Tests/Resources/DirectoryResourceLookupCacheTests.cs) が確認する。旧新の版の実際の終端までの時間と列挙の時間は、同じ条件での比較で確認し、速度の合否の閾値は追加しない。 |
| 差分の走査のコミット幅、並列の合流、故障時の終端 | [`FileScanParseCommitOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Scanning/FileScanParseCommitOwner.cs) | [`BmsLibraryInitializationFileScanTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Startup/BmsLibraryInitializationFileScanTests.cs) / [`BmsLibraryInitializationFileScanTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Startup/BmsLibraryInitializationFileScanTests.cs) が、小さいケースで、分割した保存、既存と新規の混在での複数の作業の実際の入場、トランザクション前のログの故障、後の分割の実際のSQLの故障による先頭の部分の保全とrollbackを確認する。Performanceの [`FileScan_ProductionDefaultsPersistGeneratedLibrary`](../../../tests/BeMusicSeeker.Performance.Tests/Scanning/BmsLibraryInitializationFileScanTests.cs) が、既定のコミット幅を超える件数の実際のBMSを既定の設定で保存し、末尾と全行を確認する。 |
| パイプラインのブロッキング段の専用スレッド | [`BlockingPipelineStage`](../../../BeMusicSeeker/Models/Utils/BlockingPipelineStage.cs)、`FileScanParseCommitOwner`、`ChartInfoBuildService`、`ChartInfoInlineBuildService`、`PackageChartReadAhead`、`BmsLibraryMaintenanceService`、`Lr2SongDbSyncService`、`BmsLibraryIrService` | [`BlockingPipelineStageTests`](../../../tests/BeMusicSeeker.Core.Tests/Runtime/BlockingPipelineStageTests.cs) が、補助が段をスレッドプール外で実行し例外を保持することを確認する。各パイプラインのブロッキング段がこの補助を使うことは、差分で静的に確認する。 |
| 一時コピーの競合と、量に対する所有の追跡 | [`temporarilyCopyFiles`](../../../BeMusicSeeker/ViewModels/ChartOperations/temporarilyCopyFiles.cs) | [`TemporaryCopyFilesTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/ChartOperations/TemporaryCopyFilesTests.cs) の日常のケースが、実際のファイルと操作単位の並列度で両方の作業の入場を観測し、全バイト・全回収・入力の保全を確認する。Performanceの [`CopyTracking_RepeatedParallelOwnership`](../../../tests/BeMusicSeeker.Performance.Tests/ChartOperations/TemporaryCopyFilesTests.cs) が、既定の並列度で多数の追跡と回収を担当する。 |
| 統合候補一覧の安全性確認（列挙一回、種類・サイズ別の読取り範囲、所持譜面の範囲） | [`DuplicateMergeSafetyInspector`](../../../BeMusicSeeker/Models/Library/DuplicateMerge/DuplicateMergeSafetyInspector.cs)、[`DuplicateMergeContentComparer`](../../../BeMusicSeeker/Models/Library/DuplicateMerge/DuplicateMergeContentComparer.cs)、`BMSLibrary.DuplicateMergeCandidates` | [`DuplicateMergeSafetyInspectorTests`](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/DuplicateMergeSafetyInspectorTests.cs) が、相手のいないファイル・サイズの違うファイル・簡易チェックの一致を読まないこと、全量と部分の境界、部分読取りの区間を、排他ロックしたファイルと仕様値を用いた実ファイルから確認する。同じファイルを相手ごとに読み直さないこと、フォルダごとの列挙が一回であること、ロックを保持したままファイルを読まないことは、実装の構造で静的に守り、計測口は設けない |
| 起動時の生の射影の型の保持、固定のTEXTの互換、SQL文の寿命 | [`LR2SongDBExtended.SQLiteCommandExtended`](../../../BeMusicSeeker/Models/LR2/LR2SongDBExtended.cs) | [`SQLiteProviderRuntimeTests`](../../../tests/BeMusicSeeker.Core.Tests/Runtime/SQLiteProviderRuntimeTests.cs) の `SQLiteCommandExtended_PreservesRawTextAndNullValues` が、実際のSQLiteのdoubleのビット、ticks、原文、NULLと、従来の文字列のAPIを確認する。`SQLiteCommandExtended_TypedGettersKeepStorageTypeAndFixedTextGrammar` が、複数の地域設定での型・範囲・TEXTの互換・不適合を確認する。既存の一括・逐次の読取りの失敗と `SQLiteCommandExtended_TypedCallbackPreservesExceptionAndReleasesStatement` が、元の例外と、解放後の明示的なSQLを確認する。読取り専用の借用の寿命、共用する読取りとモデルの生成の非再入は静的に確認する。最終的な集合の精度は各読込みのテストへ分担し、大規模な性能の成功と区別する。 |
| SQLiteのネイティブなbusy待機と、外側の再試行がないこと | `SQLiteConnectionEx`、`LR2SongDBExtended`、`LR2ScoreDBExtended` | `SQLiteProviderRuntimeTests` の `SQLiteConnectionEx_WriteContentionExecutesOnceAndPreservesData` が、実際のDeleteとInsertOrReplaceを別の接続のロックで失敗させ、SQLが一回だけ実行されることと保存値の不変を確認する。`Lr2Connections_KeepNativeBusyTimeoutForReadAndWrite` が実際の接続の60秒の設定を、`SQLiteConnectionEx_CommitBusyRemainsFailureAndRollsBackUncommittedChanges` がCommitの失敗とrollback、次の明示的なトランザクションを確認する。外側のループと未使用の補助処理がないことは、差分でも確認する。 |
| 起動時に構成ごとに固定するDBの読込み方式 | `BmsDatabaseLoadOptions`、`BmsLibraryDbGateway`、`BmsLibraryInitializationService` | [`BmsLibraryInitializationLoadTests.LoadSongTable_RawCatalogLoaderPreservesSongColumns`](../../../tests/BeMusicSeeker.Core.Tests/Startup/BmsLibraryInitializationLoadTests.cs) と [`ChartInfoInlineHydrationTests.LoadChartInfoHydrationData_UsesRawProjectionAndPreservesCurrentness`](../../../tests/BeMusicSeeker.Core.Tests/ChartInfo/ChartInfoInlineHydrationTests.cs) が、同じプロセスで生の値・プロバイダー・生の値の順に実際に読み、方式と結果の独立を確認する。`maintenance` は、既存の生の値・プロバイダーの両方のケースが分担する。生の値に固有の射影とTEXTの互換を、プロバイダーの方式へ拡張しない。 |
| 複数のフォルダ・拡張子の反映の集約とDBの失敗 | `LibraryMutationSession`、`CommitCatalogSessionChanges` | [`BmsLibraryFolderRenameRefreshTests`](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/BmsLibraryFolderRenameRefreshTests.cs) の `AutoRenameChartFolders_BatchesMultipleFolderMutationsIntoOneRefresh`、`MoveLibraryRootFolder_MixedFoldersPublishesOneOperationNotification`、`MoveLibraryRootFolder_DatabaseApplyFailureKeepsConfirmedPhysicalMoves`、`RenameBMSFilesExtensionsWithReceipt_MultipleExtensionFamiliesUseSingleSession` が、反映の回数をファイル・SQLite・通知・索引と対照する。 |
| 複数のパッケージと、失敗時の非公開 | `CommitInstalledSessionChanges` | [`BmsLibraryPackageInstallServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Install/BmsLibraryPackageInstallServiceTests.cs) / [`BmsLibraryPackageInstallServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Install/BmsLibraryPackageInstallServiceTests.cs) の `PendingResourcePackages_InstallThroughLibraryAndPreserveEarlierResourceSnapshot`、`InstallPendingPackagesToEstimatedDestinations_CanonicalApplyFailureKeepsPreparedTargetsWithoutPartialPublication` が、旧い世代と、成功後の対象集合を確認する。 |
| 修正・削除・統合・LR2の失敗 | ライブラリ変更の管理主体と、統合後の保守 | [`BmsLibraryFolderRenameRefreshTests`](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/BmsLibraryFolderRenameRefreshTests.cs) の `FixInstallationDirectoryCharts_MultipleRepairsShareOneCatalogTransaction`、`RemoveLibraryCharts_CommitsCatalogBeforePublishingOwnedCollectionChange`、`AutoRenameChartFolders_Lr2FinalizationFailureReturnsDurableNonSuccess` と、[`BmsLibraryDuplicateServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/BmsLibraryDuplicateServiceTests.cs) / [`BmsLibraryDuplicateServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Maintenance/BmsLibraryDuplicateServiceTests.cs) の `MergeChartDirectory_RechecksResourcesWithinAcceptedOperation`。 |
| 実際のフォルダ行の数 | `BmsLibraryDbGateway.ReplaceFolderRecords` | [`CatalogMutationOwnerTests.ApplyRelocation_CombinedBmsBmsonAndFolderEmitsDurableReceipt`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/CatalogMutationOwnerTests.cs) が、対象の行数と移転後の行を確認する。 |
| 全候補の評価の明示的な性能計測と、解析器の入力規模 | 導入先推定・解析器 | [`InstallEstimationPerformanceTests`](../../../tests/BeMusicSeeker.Performance.Tests/Install/InstallEstimationPerformanceTests.cs) が、要求数・同梱率・候補数を変えた条件で、単体の逐次・上限付きの並列と同一の複数の入力、初回のプロフィールの構築・再利用について、全値・中央値・範囲・割当・逆引きの訪問・実際の比較数を繰り返し測る。索引の準備を別に記し、検証データが所有するプロフィールの供給キャッシュを使うサービスの、捕捉済みの入力の評価までが対象。同じ系列で、実際のカタログのプロフィールの解決と診断カウンターを使い、単体・複数の要求での初回の共有と再利用も別の区間で測る。実際のファイルシステム・DB保存・UIの終端は含まない。[`Net10ScanParserPerformanceTests`](../../../tests/BeMusicSeeker.Performance.Tests/Chart/Net10ScanParserPerformanceTests.cs) の同じ位置のノート系列は、全規模の全位置の探索を計時し、結果の配列も事前に確保して、全位置がnullであることを計時後に確認する。走査の回数や速度の閾値は保証しない。 |
| 明示的な性能検査と代表規模での受入の区別 | [性能検証の入口](../../../tools/BeMusicSeeker.Verify/README.md#明示性能suite)、[Performanceモジュール](../../../tests/BeMusicSeeker.Performance.Tests) | [診断の書出しのケース](../../../tests/BeMusicSeeker.Core.Tests/Performance/Net10PerformanceCorpusContractTests.cs)と、小型の機能保証は、Coreの日常の検証に維持する。実際の負荷は固定の検査群を、Release・単一の作業・セッションの排他で実行し、全規模を環境値で縮小しない。走査・LR2・フォルダ・コピーは、準備と表明を除く操作の呼出しから実際の終端までを記録する。固定の秒数は監視の上限であり、速度の目標でも、移管だけによる性能改善の証拠でもない。実際のDBの全規模や800万の逆引きを自動で構築する保証へは拡張しない。 |

## 関連資料

[データと索引](data-and-indexes.md)、[ワークフローと並行性](workflow-concurrency.md)、[ログ出力](logging.md)、[検証](../development/testing.md)。
