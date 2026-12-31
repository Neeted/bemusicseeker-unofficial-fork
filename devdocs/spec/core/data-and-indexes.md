# データと索引

## 目的と適用範囲

保存データ、所持譜面集合、用途別の索引について、所有・識別条件・更新・公開の境界を定めます。少数の変更に対する仕事量と、全件処理の受入条件は[データ規模と性能](performance-and-scale.md)を正本とします。DB行のパスの識別は[パスによる識別](path-identity.md)に従います。

## 用語

[共通用語集](../glossary.md)のカタログ、所持譜面、共通現在値、所持項目の識別、索引、逆引き、スナップショット、差分、キャッシュの失効、確定事実、公開を使います。

| 用語 | 意味 |
| --- | --- |
| 完全一致パス | 各保存・索引の境界が持つ正規化済みのパスのキー。大文字小文字の比較規則を、別の曖昧な同一性へ広げない。 |
| カタログ版 | 所持譜面の現在値の実際の変更で進む版（`CatalogRevision`）。 |
| 確定結果 | 一回の確定で作る変更不能な結果記録（`CatalogCommitReceipt`）。 |
| 所属数 | 同じハッシュやディレクトリに対応する所持項目の数。候補の有無だけとは区別する。 |
| 構造共有 | 変更のない部分を旧いスナップショットと共有し、変更箇所への経路だけを置き換えること。 |
| 構築済みの索引 | すでに作られて現在の入力と一致している派生索引。未構築・失効中の索引と区別する。 |

## 仕様

### 保存データの責務

| データ | 用途と制約 |
| --- | --- |
| `song` / `folder` | LR2互換のBMSのカタログ。保存行の型はDBの境界に限り、アプリの現在値は `ChartFile` とする。 |
| `bmson_song` | アプリ独自のBMSONのカタログ。LR2の `song` に互換の行を作らない。 |
| `chart_digest_map` | BMSのMD5とSHA-256・譜面情報を結ぶ部分的なキャッシュ。初回の走査の前に完全である必要はなく、実ファイルを読む処理で必要な範囲を補う。 |
| `chart_info` / 解析失敗の記録 | 解析器の版とファイルの状態に応じた譜面情報。読込み後はセッションの索引に反映する。LR2同期の状態を鮮度の判定に流用しない。 |
| `maintenance` | 保存済みのリソース健全性と、BMS固有の文字コードの情報。未計算の状態とは区別する。 |
| プレイリストのヘッダー・項目 | 操作と保存・出力の正本。所持の判定には項目の選択キーを使う。 |
| `ir_data` | プレイヤーIDと譜面MD5ごとのLR2IR順位キャッシュ。 |

参照・表示・操作に使う `ChartFile` はDB行とは別の共通の読取りモデルです。所持項目と保存行の関係は[BMS・BMSONの共通モデル](../library/chart-model.md)を参照します。

### 共通現在値の格納・識別・順序

#### 所有と採用

`CatalogOwnedCollectionOwner` が、唯一の共通現在値の集合、その排他、カタログ版、派生索引を所有します。共通現在値の集合（`OwnedChartCollectionState`）は、次の規則で値を採用します。

- パスとMD5を持つ値を採用します。
- 形式をまたいで同じDBの完全一致パスがある場合は、BMSを優先します。
- 同じMD5の別の配置は残します。重複として除外した項目を、先の項目の削除後に自動で昇格させません。
- DBの `Ordinal` と、物理対象の `OrdinalIgnoreCase` の比較を混同しません。

#### 格納と捕捉

共通現在値は、変更不能な列（`CatalogStorageIndexedSequence`）のルートを共有して格納します。

- 所持項目の識別から列の要素へ到達し、完全一致パスの索引と派生参照の索引から対象を直接探します。位置は順序キーの二分探索で求めます。
- 捕捉済みのビューは、所属・順序・版に加えて要素の値も固定します。後の現在値の適用・移転で変わりません。
- 形式別のビューを捕捉するために全件を複製しません。形式別の範囲の列挙・検索・コピーは、その範囲だけを読みます（[全件処理と局所処理](performance-and-scale.md#全件処理と局所処理)）。

通常一覧の基準入力は、BMS、BMSONの順にカタログの保持列を結び付けた捕捉値です。

- 通常一覧だけのためにBMSONをパス順に整列し直しません。指定列と題名が同値の場合も、この保持順を使います。
- 指定列の並べ替えでは現在の値を評価します。プレイリストの代表の選択は、既存のカタログ順に従います。
- 呼出側の `includeBmsonRows` は捕捉の前に渡し、BMS専用の一覧ではBMSONを列挙しません。

通常一覧の添字を再利用するため、所属・基準順序の変更を示す `MembershipOrderIdentity` を捕捉値へ渡します。この識別は、加入・離脱・順序の正規化・全置換で替え、同じ位置への基本値の更新と内部移転では維持します。現在値の鮮度を示すカタログ版とは用途を分け、件数が同じでも別の所属へ旧い添字を流用しません。

初回の保守表の全件反映では、捕捉した所持識別の並びが現在と一致し、重複行索引が未構築なら、現在値に保存値を照合し、変更した行だけを差し替えます。完全一致パス、順序キー、同順位の順序、所持識別を引き継ぎ、順序列と識別辞書を一括構築して同じ確定区間で採用します。準備中の失敗では変更を記録せず、旧い列と版を保ちます。実変更がなければ列も版も更新しません。再読込みや重複行索引がある場合、捕捉と所属・順序が異なる場合は、捕捉した識別が残る行に個別適用します。いずれも現在値の変更として一回で確定し、所属・順序の変更には含めません。

#### 更新ごとの識別と順序

| 更新 | 識別と順序 |
| --- | --- |
| DBの全再読込み | 境界で一回だけ共通値へ変換し、新しい識別を発行する。入力の相対順と、既存の除外条件を維持する。 |
| BMSの追加・再解析による置換 | 新しい識別を発行し、旧い完全一致パスを除いて、入力順にBMSの末尾（BMSONの前）へ置く。 |
| BMSONの追加・再解析による置換 | 新しい識別を発行し、捕捉したパスを大文字小文字を区別せずに並べる。置換は同順位の末尾へ移す。 |
| 通常の値の適用、詳細に由来する基本値の更新 | 同じ識別と位置へ、新しい変更不能な値を一回適用する。旧い捕捉値は変更しない。 |
| 内部移転 | 同じ識別と格納位置を継承し、明示された旧新のパスで現在値・索引を更新する。旧いキーを新しいパスから推測しない。 |
| 差分なし | 現在値と識別を継承する。外部移転でのハッシュの再接続は利用者の列だけを復元し、識別は継承しない。 |

全置換の後の最初の追加・更新では、BMSONの部分だけを一度整列します。

- 順序キーが変わる生存中の識別は、値の変更とは別に、同じ確定結果へ含めます。
- BMSの列・順序キー・索引は共有し、全BMSを複製・再採番しません。
- 移転は捕捉済みの順序の位置を保ちます。画面の並べ替えには、共通現在値のパスを使います。
- `LibraryChartRefIndexSnapshot` の局所的な更新でも、全譜面の順位表を作りません。

#### カタログ版

カタログ版は、所属・識別・順序を含む共通現在値の変更で一つの確定バッチにつき一回だけ進みます。健全性・文字コード・警告・検査の由来の変更も対象です。

- 対象なし、または同じ識別で同値を再評価した場合は進みません。
- 全再読込みで識別を再発行すれば、値が同じでも版を進めます。明示的な識別の継承とは区別します。
- スコアなど独立した正本の版は別に管理します。

### 共通変更と派生索引

#### 確定の順序

`CatalogOwnedCollectionOwner` は共通現在値とカタログ版を同じ短い排他の中で捕捉・適用し、必要な候補・ハッシュの索引と確定結果も同時に確定します。確定結果は `BaseRevision`、`Revision`、対象の変更前後の値、値と独立に順序が変わった識別（`OrderChangedTokens`）、全置換かどうか、確定時の構造共有のスナップショットを持ちます。

| 段階 | 通常の変更での処理 |
| --- | --- |
| DB確定前 | 旧いパス・ハッシュを変更不能な確定事実として捕捉する。DB失敗や確定前の取消で現在値を変えない。 |
| DB確定後 | 共通現在値に一回適用し、順序の変更も値の変更と区別して同じ確定に含める。構築済みの索引へ同じ旧新の事実を渡す。 |
| 排他の中での公開準備 | 未公開の新しい版Rを明示して索引の適用・依存の更新・確定結果の構築と登録を行い、公開処理への登録後に版Rを公開する。 |
| 排他の解放後 | 登録した同じ確定結果を配送する。 |

差分・全置換とも、正常時はどのスレッドが版Rを観測しても、その確定結果は登録済みです。登録時にまだ旧版が見えていても構いません。確定後は書込み主体・確定結果・スナップショットの版がRで一致します。通常一覧は観測した版の確定結果を配送で得られる前提で候補を採用します。

現在値の変更後に確定区間内の処理が例外で終わった場合は、確定結果を登録せず版Rだけを公開します。元の例外を呼出元へ伝え、呼出元での確定後の必須反映の失敗の扱いは変えません。通常一覧で版Rを観測した候補は、配送でRを得られないため[その候補の失敗として閉じます](../ui/table-view.md#候補の範囲不足の閉じ方)。[ハッシュ索引の結果](#ハッシュと導入済みディレクトリ)とは別の規則です。参照の管理主体は[プレイリストの保存と更新](../playlist/storage-and-export.md)に従います。

成功集合と必須の後処理は `LibraryMutationOwner` がまとめます（[変更セッション](../library/mutations.md#操作単位の変更セッション)）。[譜面情報の書込み](../library/chart-info.md#保存する列と公開順序)はDB確定、同じ識別への必要な基本値の更新、ハッシュ依存の索引、詳細のセッション索引、解放後の通知の順です。

TXTの実際の差分は、同じ確定の中で、共通現在値とカタログ版だけを更新します。識別、格納順、候補の内容の版は保持し、同値は変更に含めません。成功したTXTの配置の親ディレクトリの直下だけを既存の索引から捕捉し、全所持譜面の再解析はしません。

#### 未構築の索引と無効化

- 未構築の索引は、変更のためだけには構築しません。カタログ版が進むことと、高価な派生索引を更新することは別の判断です。
- 全置換、必要な旧新の対応の不足、途中の失敗では、必要な無効化を行います。識別条件の違反を無効化で隠しません。
- 確定結果を登録した後に、索引だけを無効化しません。

#### 索引と表示状態ごとの更新

| 索引・表示状態 | 更新の方針 |
| --- | --- |
| MD5の所持数 | 追加・削除・MD5の変更を集約する。同じMD5の置換やSHA-256だけの変更は相殺し、不要な更新をしない。 |
| 導入済みディレクトリ | MD5・SHA-256ごとの所属数と既知のディレクトリを、対象だけ更新する（[ハッシュと導入済みディレクトリ](#ハッシュと導入済みディレクトリ)）。 |
| 実パスの参照・子孫数 | 実際の所属・移転を反映する。予定の導入先を混ぜない。 |
| 導入先の一時状態 | 導入先の変更と、元の所持主体・パッケージ項目の消失を反映する。実ファイルの存在や子孫数の根拠にはしない。 |
| 親フォルダの候補 | 現行のキャッシュを無効化する。捕捉済みのパスを再利用し、出力先の正規化は一回の構築につき一度だけ行う。 |
| プレイリストの所持ハッシュ・参照解決 | 構築済みの索引へ、識別・パス・ダイジェスト・候補順の実際の変更だけを局所的に反映する（[プレイリストの所持・解決の索引](#プレイリストの所持解決の索引)）。 |
| 未所持行の本体候補 | 題名・作者の比較キーと親フォルダ別の所属数を持つ不変の索引。構築済みなら確定区間内で対象の差分だけを反映し、全置換で破棄する。スナップショット・確定結果には含めない（[未所持行の本体候補](../playlist/base-candidates.md#索引)）。 |
| プレイリスト参照の表示更新 | 選択キーに一致する所持参照だけを、その都度取り出す。全参照の一覧を複製してから絞り込まない。 |
| リソース健全性 | 対象の差分を優先し、入力が不足するときは無効化・延期・必要な全件処理を選ぶ（[リソース健全性](#リソース健全性)）。 |
| 重複の行・グループ | 共通現在値の捕捉済みの列と、ハッシュ別の変更不能な派生索引を共有する。構築済みの索引は変更したハッシュの要素だけを更新し、グループの結果を無効化する。局所的な現在値の更新のために全件を走査・複製しない。 |
| 通常一覧 | 確定した同じカタログのスナップショットと対象の差分を渡す。鮮度と更新範囲を分け、版の変化だけで全体を再構築しない。 |

導入要求の再検査は、要求対象の完全一致パスにあった識別とダイジェストだけを比較します。無関係な題名や健全性の確定で、要求を拒否しません。LR2の通常フォルダの件数と実パスの捕捉は、既存のBMSのパスの所属のルートを共有し、所属の変化と表示値の変化を区別します。

#### 実パスの参照と部分木の件数

全件構築では、正規化したフォルダのパスを大文字小文字を区別せずに照合し、直属の参照を入力順にまとめます。各フォルダからルートまでを一度ずつ辿り、直属の全参照数とBMS参照数を加算します。入力の列挙中と直属の参照の集計中に取消を検査します。BMSのない部分木にはBMS件数のキーを作らず、BMSの検索でその範囲の参照を走査しません。追加・移転・削除では対象の参照と関係する祖先の件数を更新します。

範囲の列挙は指定フォルダの直属を先に返し、続いて子孫フォルダを `OrdinalIgnoreCase` 順に辿ります。索引に同じ形式・完全一致パスで異なる識別の参照が複数あれば、件数にはそれぞれを含め、識別のない要求では一つに解決しません。BMSパスの一覧では、完全一致するパスの最初の一件だけを返します。

#### 通常一覧への通知

`NormalLibraryRefreshNotificationVersion` を入口に更新の契機と範囲を渡します。

- 所属・現在値は確定結果のスナップショットから取り、過去の通知を再生する別の集合は持ちません。差分は実体化済みの行や依存する順序の局所更新に使い、次の明示要求でも現在のカタログから構築できます。
- 重複警告の直接更新も、確定結果を既存の待ち行列へ登録し、全排他の解放後に同じ入口へ通知します。
- 確定後の処理や通知先の失敗で確定結果を削除しません。破棄できるのは確定結果を含まない未公開の補助通知だけです。不達の常時監視や自動再試行はしません。

`NormalLibraryRowCache` は所持項目の識別で行を再利用し、所属の根拠にはしません。初期化は明示的な全置換に限り、局所変更で全ソースの初期化・全カタログの走査・全件の投影やリソース解析は行いません。

| 種類 | 契機 |
| --- | --- |
| 詳細 | 既存の詳細の版と、変更したMD5・SHA-256。 |
| スコア | 既存の版と、変更したキー。 |
| 保守・警告 | 既存の通知と対象。 |
| パッケージ | `ProjectionVersion` と延期。 |

#### スコアの公開

スコアのスナップショットは、取得済みのローカル成績の照合表と、同じ取得元で利用できるLR2IR順位の照合表を持ちます。

- ローカル成績と取得元の再公開では、旧新のキーの和集合を使います。空のキーによる版の進行も結果として保持します。
- [順位だけの反映](../integration/lr2-ranking.md#一覧への反映)では、ローカル成績の照合表を共有し、順位が変わったMD5を通知範囲とします。
- スナップショットの採用、表示用の `ScoreSnapshotVersion` の進行、`ScoreSnapshotChange(BaseVersion, Version, Md5Keys, Sha256Keys)` の通常の待ち行列への登録は、同じ排他の中で確定します。通知は排他の解放後に、通常の配送処理を起動します。
- カタログの初期化に伴う整理と、未公開の旧い通知の破棄は、独立したスコアの範囲を削除しません。

スコアの版は、表示へ反映済みの位置を表します。照合表から新しい値を読めても、その版までの全変更キーを反映していないソースを、最新の版として採用しません。通常一覧とワークスペースの反映済みの位置と待機は[一覧](../ui/table-view.md#スコアの反映位置)に従います。

#### 導入済みの項目の参照

導入済みの項目の参照索引は、`PackageLifecycleOwner` が既存の所属ロックの中で管理します。

- 所持項目の識別に対応する生存中の項目の参照と、所属するパッケージの参照の集合だけを持ちます。共通現在値・保存行・独立した版・永続的な識別は追加しません。
- 確定値の局所的な反映では、対応する項目だけを訪問します。全導入済みの列の走査、項目の複製、遅延構築はしません。
- DB確定、共通現在値への一回の適用、既存の索引への反映の後で、同じ確定結果の変更後の値を、対応する項目へ共有します。移転の不完全なパスの要求や、後続の現在値の再捕捉で補いません。
- 項目とモデルの排他を解放してから、既存の通知を公開します。

#### 変更事実から索引・表示への反映

実線は変更情報の受渡し、破線は公開前の順序条件です。索引と専門の依存には同じ旧新の差分を使い、保存行や所持集合の変更通知から再推測しません。反映・無効化は必要な枝だけを通り、両方が必要なら両方の完了後に通知します。

```mermaid
flowchart TB
    Facts["確定した旧新の変更事実"] -->|操作単位で集約| Owner["CatalogOwnedCollectionOwner：現在値・版・不変結果の確定"]
    Owner -->|正本更新| Catalog["DB確定後の共通現在値集合"]
    Owner -->|同じ確定事実を差分反映| Indexes["構築済みの派生索引"]
    Owner -->|必要な無効化・延期| Lazy["未構築・失効中の索引と専門キャッシュ"]
    Owner -->|通知対象を決定| Notifications["登録済みの不変結果"]
    Catalog -.-> Notifications
    Indexes -.-> Notifications
    Lazy -.-> Notifications
    Notifications -->|排他権解放後に公開| View["読取りモデル・一覧表示"]
```

### ハッシュと導入済みディレクトリ

ハッシュの索引の状態、ロック、初期化状態、世代、読取り・構築・反映は、`CatalogOwnedCollectionOwner` が所有します。`BMSLibrary` の公開窓口や利用側に、同じ世代・索引の正本を重複して置きません。

| 索引 | 保持するもの |
| --- | --- |
| `PrimaryHashLookupState` | MD5の件数だけ。既所持の判定や安全な削除のために、全ディレクトリの索引や詳細な譜面を作らない。 |
| `InstalledChartLookupIndexState` | MD5・SHA-256別のディレクトリへの所属数、ディレクトリ内の異なるMD5の数、既知のディレクトリ、MD5ごとの件数と所持譜面のパス。同じハッシュの最後の所持項目が消えるまで候補を保つ。 |

[通常一覧の起動準備](../runtime/startup.md#起動後のソートキャッシュ準備)で主索引と[所持ハッシュ索引](#プレイリストの所持解決の索引)がともに未構築なら、同じ読取り区間で採用済みの所持譜面を一度走査します。種別とMD5・SHA-256の所有件数を数え、大小文字を区別しない不変のMD5件数表を両索引の初期値として共有します。SHA-256のない譜面もMD5と種別の件数に含めます。両方の準備が済んだ時点で取消を確認し、取り消された場合はどちらも公開せず版を進めません。

片側がすでに構築済みならその結果を保ち、各段階で不足する索引だけを準備します。単独の要求で他方や導入済みディレクトリの索引を構築しません。初期値を共有した場合も、以後の差分反映・版の管理・無効化は各索引で独立して行います。

主索引の構築と差分反映は、所持集合と同じ排他の中で行います。構築済みの主索引には、カタログの確定時に追加・削除・MD5変更の実差分を一度だけ反映します。差分走査で集合を置換した場合も、異なる所持識別にまたがる同じMD5の増減を相殺し、件数が変わらなければ主索引のスナップショットを再利用します。パスやSHA-256だけの変更では主索引の件数を動かしません。確定後に初めて構築した場合は、すでに変更後の件数なので、後続の導入済みディレクトリの更新時に重ねて増減しません。DBの明示的な置換や旧情報が不足する場合の失効は維持します。

導入済みディレクトリの索引では、MD5ごとの件数とパスを一つの値として一つの対応表に保持し、譜面ごとの更新回数を増やしません。パスはスナップショットと共有し、再ハッシュや走査なしに[所持の実ファイルの裏付け](../library/duplicate-files.md#最後のコピーの保護)を調べます。

- 所属が変わったハッシュだけを、大文字小文字を区別しない候補順で更新します。`DirectoryReferenceCount` は更新済みの所属数を返します。
- スナップショットと除外付き検索結果は変更不能なルートを共有し、後続の変更で変わりません。作成時に全体の複製・再整列はしません。
- 初回構築と呼出側が全既知ディレクトリを明示的に列挙する処理は全件を扱います。

通常の削除と統合は、種類・完全一致パス・変更前のMD5・SHA-256を同じ確定事実として、カタログと索引へ渡します。パスの整理（`PathCleanup`）を理由に、既知の旧いハッシュを捨てません。DBだけの整理と所持主体の除去を区別し、もともと所持譜面のない統合は、検索索引を取得する前に終了します。

### プレイリストの所持・解決の索引

プレイリストの参照解決の索引は `CatalogOwnedCollectionOwner` が所有し、候補の識別・種類・完全一致パス・ダイジェスト・順序だけを保持します。`ChartFile` の表示値を索引へ複写しません。

| 索引 | 規則 |
| --- | --- |
| 所持ハッシュ索引 | MD5・SHA-256それぞれの所持項目の数を持ち、最後の項目が消えた場合にだけ所属を除く。両方のハッシュ集合が同じなら内容の `Version` を維持し、所持数の集計を再利用する。共通の集合の版は、ハッシュの所属の内容の版とは別に管理する。 |
| 参照解決索引 | 種類と完全一致パスで全候補を保持する。代表は現在のパスを大文字小文字を区別せずに比べた最小値で、同値なら所持集合で先のもの。代表を削除すると次の候補を選び、最後の候補がなくなると未解決にする。項目にMD5がある場合はMD5だけで解決し、未解決でもSHA-256へ切り替えない。 |

| 読取り | 捕捉する範囲 |
| --- | --- |
| `CapturePlaylistCatalogReadSnapshot` | 候補の解決・必要な識別の現在値・カタログ版を同じ読取り区間で捕捉する。退役した識別を同じパスの別項目に読み替えない。 |
| 確定結果のスナップショット | その時点で構築済みの候補のルートをO(1)で共有する。内容だけの更新なら候補の版を保ち、明示的な全置換で破棄した索引は次の全構築で得る。 |
| `TryCapturePlaylistReadSnapshot` | 同じスナップショットの候補ルートと識別の現在値だけを読み、後続の候補・現在値を混ぜない。 |

プレイリストの事前準備では、候補表を作る間も保守情報を書き込めるようにします。通常の同期取得と、候補と現在値を同時に捕捉する読取りは、一つの読取り区間で行います。

- 事前準備はカタログの読取り権、集合排他、参照解決索引の排他の順に取り、不変の候補と順序を捕捉します。すべてを解放してから、所属表とハッシュ別の候補表を作ります。
- 所有者は構築中の要求だけを識別します。候補の所属・パス・ハッシュ・順序キーの変更や明示的な全置換では、未設置でも識別子を失効させます。保守情報だけの変更では失効させません。
- 公開時は同じ順に排他を取り直し、取消を確認します。通常取得が先に設置した索引は再利用します。未設置なら有効な構築結果に公開時のカタログ版を付けて設置し、失効済みなら最新の候補から同期で一度だけ作り直します。成功・取消・例外のいずれでも、自分の識別子だけを解放します。

構築済みの索引は、導入・移転・削除・ハッシュの変更と、基準順序が変わる対象の候補だけを更新します。

- 初回のBMSONの順序の正規化でも、実際に位置が変わる識別と、移転前の捕捉パスを更新する必要がある候補だけを、同じ書込み主体の中で更新してからスナップショットを捕捉します。
- 既存の `Ordinal` を保持し、キーの比較モードの表現の差だけで、無関係な候補や表示行を更新しません。
- 確定結果には実際の位置の変更だけを含めます。候補キーだけの再捕捉の対象は、確定中の一時的な入力に限ります。
- 候補の同一パスの比較は、両方のキーへ共通のモードを適用します。旧新のキーが混在しても、比較の対称性と、新しく構築した候補順を保ちます。
- 確定結果を登録した後は、旧いスナップショットのパス・ハッシュ・代表を固定します。
- 全置換と旧い事実の不足では、必要な全体の無効化を維持します。順序だけの変更は、所持ハッシュ集合の内容の版や、詳細解析の入力を失効させません。

ハッシュの差分は通知の前に反映します。

- すでに現在の元データから再構築した索引へ、旧い差分を重ねません。
- 正常に反映したハッシュ変更の区間の終了時に、もう一度無効化しません。
- 元の版が違う結果や、失敗した結果は公開しません。
- 同じ世代の先行読込みのTaskの共有は既存の管理主体に残し、利用する機能ごとの別のキャッシュを作りません。

### リソース索引と所有関係

`LibraryResourceIndexOwner` は、現在の `LibraryResourceIndex`、`DirectoryResourceLookupCache`、世代をまとめて所有します。長寿命の利用側は過去のキャッシュの実体を保持せず、現在のスナップショットまたは変更命令を使います。ファイル操作は索引のロックの外で実行し、成功した事実を反映します。

#### キー

索引は音声・画像・動画を分け、譜面相対パスの末尾のファイルから拡張子だけを除いたキーを使います。親ディレクトリの各要素と元の参照 `RawPath` は変更しません。名前の半角・全角の空白は、先頭・末尾・途中のいずれも保ち、空白だけの本体も名前として登録します。`.wav` のように本体が空の名前は、ディレクトリの接頭辞があっても登録せず、照合値が0になるのは空のキーだけです。

| 入力 | キー | 判定 |
| --- | --- | --- |
| `foo.wav`、`sound/foo.wav` | `foo`、`sound/foo` | ファイル名が同じでも配置が違う。 |
| `audio.ogg/tone.wav`、`audio.wav/tone.ogg` | `audio.ogg/tone`、`audio.wav/tone` | 拡張子に見える親の名前も区別する。 |
| `audio.ogg/tone.wav`、`audio.ogg/tone.ogg` | ともに `audio.ogg/tone` | 同じ親の同種のファイルの拡張子だけが異なる。 |

祖先から見える集合と、最も近い譜面ディレクトリが所有する集合（`SelfOwned`）は分けます。自身のディレクトリにも祖先にも譜面がない資源は、索引に入れません。

ドライブ直下の譜面の親は、絶対ルート `C:\` のまま、応答のパスの分割・所有者の探索・公開結果から、管理側のキャッシュ、健全性、逆引きへ渡します。

- `C:` のドライブ相対のキーへ縮約せず、現在位置で解決し直しません。
- ルート固有の資源はルートの自己所有、子の譜面の資源は子の自己所有とルートの祖先の集約へ入れ、ルート自身の親で探索を終えます。
- 通常のディレクトリとUNC共有ルートの既存の正規形（末尾の区切りなし）と、通常のディレクトリの要素の境界は維持します。

#### 祖先から見える集合と自身の所有分

次は `A` と `A/B` にそれぞれ譜面がある例です。実線はディレクトリの包含、破線はリソースの見え方を表します。ファイル名やパスは説明用であり、特定の配置を必須にしません。

```mermaid
flowchart TB
    A["A：譜面ディレクトリ"] --> Sound["A/sound：リソースだけのフォルダ"]
    Sound --> Kick["A/sound/kick.wav"]
    A --> B["A/B：譜面ディレクトリ"]
    B --> Snare["A/B/snare.wav"]
    Kick -.->|相対キー sound/kick| OwnA["Aから見える・AのSelfOwned"]
    Snare -.->|相対キー B/snare| VisibleA["Aから見えるがAのSelfOwnedではない"]
    Snare -.->|相対キー snare| OwnB["Bから見える・BのSelfOwned"]
```

`A/sound` はリソースだけなので、導入候補にはなりません。候補の抑制にこの区別を使う条件は[導入先推定](../library/install-estimation.md#祖先候補の抑制)に従います。

#### 構造と更新の方式

少数の変更で全件を複製・再計算しないため、次の構造を使います。

| 構造 | 共有と更新の規則 |
| --- | --- |
| ディレクトリの項目 | 変更不能な `Entry`、パスから順序番号への対応表と、存在する番号だけの順序付きの対応表を共有する。全ディレクトリの複製・再採番をしない。 |
| 項目の位置 | 一つの未公開の命令の中では、最後に削除した位置を再利用する。空き位置は次の命令へ持ち越さず、既存の候補順を守る。欠番を列挙しない。 |
| 逆引き | 所有権を移した変更不能な初期の対応表と、キーごとの最新値を持つ共有可能な差分の二層で解決する。旧世代を連鎖して探索しない。 |
| 更新・公開 | 変更キーへの木の経路と、必要な候補配列だけを置き換える。複製直後の初回の更新や公開時にも、全件の変換・固定化をしない。 |
| 入力の所有権 | 所有権の移転が明示された構築結果を除き、入力の配列を複製する。公開後に呼出側が変更せず、内部の配列も外へ公開しない。 |

初期の対応表には置換前のデータも索引の寿命中は残り、明示的な走査・全置換で入れ替わります。自動圧縮、世代の台帳、操作後の必須更新の延期は追加しません。

移動・名前変更は、対象の項目のハッシュに対応する計算済みの候補だけを調べ、位置を保ってパスを置換します。

- 最終的な候補列が順序も含めて同じなら、逆引きを書き換えません。空のリソースの項目の追加は、項目の格納だけを変更できます。
- ただし、リソースの集合が同じというだけでは、変更なしと判定しません。`SelfOwned` だけの変更でも、既存の「除去してから追加」の規則で `[A, B]` が `[B, A]` になる場合は更新します。
- 未計算と計算済みの空の候補、ハッシュ0、大文字小文字、遅延計算と全構築の意味を維持します。

#### 変更セッションとの接続

一回の変更セッションで成功した導入・削除・統合をまとめ、必要な逆引きの反映を一度だけ行います。

- 後続のパッケージの判定には、先行の物理的な成功を操作内の一時的な状態として渡します。パッケージごとの正本の公開を、通信手段にしません。
- 元フォルダの除去と統合先の追加も一つの未公開の変更にまとめ、同じ最終構成なら世代を維持します。
- 移動、配下の除去、完全一致の項目の除去、項目ごとの差分の順に適用します。差分では、先に自己所有の照合値を確定し、配下すべての照合値を「(以前の値 − 除去) ∪ 追加 ∪ 新しい自己所有」で求めます。逆引きは、値が変わったキーだけを更新し、変わらないキーでの候補の位置を保ちます。
- 照合値は32bitのため、祖先から外した資源の値が、別の子の資源の値と偶然一致すると、残っている資源の値も外れることがあります。祖先自身が所有する資源の値は外れません。資源1件ごとに起こる確率は、祖先の照合値の数を2の32乗で割った程度です。件数を数える追加の索引は持たず、リロードで直します。

フォルダの削除は、物理削除に成功したフォルダ（`DeletedFolderPaths`）だけを集め、命令全体で項目を一回走査して祖先の集合と照合します。

- 重複・親子の対象を二重に計上せず、失敗・未実行の対象は除きません。
- 入力の列挙や反映の失敗では、旧い索引と世代を維持します。ただし、先行する物理削除を取り消したことは保証しません。

#### 初回の構築

Everythingによる走査は、応答から直接索引を作り、走査結果（`ChartScanResult`）にリソースの辞書を重複して具体化しません。資源の末尾名はUTF-8のままディレクトリ別に保持し、譜面の検索が終わって所有者が決まってから大文字化と照合値の計算を行います。管理側の走査と、テスト用の統合では、カテゴリ別の辞書を持つ経路を使います。逆引きは導入の準備の完了前に完成させ、保留パッケージの推定へ初回の構築を持ち越しません。

### リソース健全性

#### 存在件数

存在件数は、取得済みの `ChartFile.Resources` の使用参照だけから索引化した検索集合で計算します。

- 同じ種別の `sound.wav` と `sound.ogg` は、検索・分母では1件、元の記述は2件として保持します。
- `foo.v2.wav` の `LookupKey` は `foo.v2` のまま使い、集約や照合で再度拡張子を除きません。
- 同じディレクトリと種別・用途別の検索集合で共有するのは、存在件数だけです。定義の有無は用途別にキーと区別します。
- 未知の拡張子や空のキーから、親参照の理由を作りません。
- 対応する拡張子だけを、物理・索引で共通の照合対象とします。拡張子のない裸のファイルへの直接の存在確認はしません。外部プレイヤーの全挙動を再現する保証ではありません。

照合可能な集合だけの存在件数のキャッシュへ、譜面固有の照合できない参照の数と任意画像の状態を、返却時に合成します。LR2の長さ・文字コード・親参照は、同じスナップショットのCP932の全原文から独立して集約し、存在件数のキャッシュに依存しません。原文と解析状態の正本は[譜面の共通モデル](../library/chart-model.md#譜面情報とリソース保守)です。

#### 健康度

WAV・BGA・MOVIEの健康度は、使用ファイルのキーの存在数を要求数で割った値です。平方根によるペナルティは加えず、一件でも不足すれば整数表示を100%にしません。

| 条件 | 要求数・判定・保存 |
| --- | --- |
| 名前付きで照合できない参照 | 同じカテゴリの未充足として個別に要求数へ加え、照合できた参照の存在数と合成する。カテゴリ全体を未判定（null/null）にしない。 |
| 対象外・未定義のID | 要求数に含めない。 |
| 要求0件 | 対象外としてnullを返し、画面は `-`。新規計算は `maintenance` に0/0で保存し、既存の定義0・存在nullも検査済みとする。 |
| 未取得・読取り失敗・必要な配置の欠落 | 未判定。健康度がnullというだけでは検査済みかどうかを決めない。 |

名前付きで照合できない参照は、カテゴリ、譜面相対の配置、原文で識別します。原文には区切りの統一と `OrdinalIgnoreCase` だけを適用し、空白と拡張子は除きません。

#### 補助画像

BMS・BMSONとも、stagefile・backbmp・bannerは通常のBGAの分母に入れず、用途ごとに最初の空でない採用画像一件を分類します。存在が false の場合に補助画像の不足を通知します。

| 補助画像の状態 | 定義（`*Defined`） | 存在（`*Existing`） |
| --- | --- | --- |
| 対象外（未指定・null・空文字、または分類が対象外） | false | null |
| 照合でき、存在を確認した | true | true |
| 照合でき、存在しない。または不正なパス・親参照などで照合できない | true | false |
| 照合できるが、必要な配置が未取得 | true | null |

この組合せは、`BmsLibraryMaintenanceService` の `IsOptionalImageDefined` と `GetOptionalImageExisting` が作る値です。

#### 保存値と再計算

有効なメンテナンス情報はDBから反映した `DbHydrated` か、計算済みの `Calculated` です。未計算の仮値を健全性の索引の正本にしません。

| 状態 | 再計算・表示 |
| --- | --- |
| 通常起動 | 保存値を読み、欠落・古い対象だけを後続の保守へ回す。補助検査が未取得、件数が不完全など既存の補完対象は維持する。 |
| 照合不能な参照による未解決 | 同じ保存形の古い部分データと区別できないため、読込み後に自動補完・起動時の再解析を行わず、手動の再スキャンで更新する。 |
| 旧基準の件数 | 手動の再スキャンまで許容する。基準の変更だけでスキーマ変更・移行・読込み時の失効・起動時の再計算を行わない。 |
| 未取得・明示的な未判定 | 未取得の件数は未確定のまま表示し、計算・ファイル取得を開始しない。未判定の投影を100%で補わない。 |

#### 健全性の索引

構築済みの `ResourceHealthIndexSnapshot` は、種類と完全一致パスから、対象の参照・ハッシュ・警告の検査事実へ直接到達します。

- 対象に完全な `ChartFile` を保持しません。表示と操作の対象の現在値は、共通の捕捉口から取得します。
- 鮮度は実資源の入力の `InputVersion` で守り、カタログ版を二重に保持しません。無関係な題名などの確定で、正常な資源の差分を捨てません。
- 対象の差分だけを更新します。健康状態への変更では警告だけを除いて対象数を維持し、譜面の除去では所属も除きます。
- 更新する警告は入力順に末尾へ追加し、未変更の項目の順序と旧いスナップショットを保ちます。
- 全所属の複製、ハッシュ変更の対象ごとの全キーの探索、getterでの全件の具体化はしません。

再利用できるスナップショットがない保守一覧の読取りは、初期化済みの最小情報の読取りと、共通現在値の読取りの範囲の中で、対象を捕捉します。カタログの書込みの途中の状態を、空の一覧として確定しません。再利用できる場合に、新しい待機は加えません。

#### 更新の方式

変更なし、無効化、延期、差分、必要な全件構築は、入力の条件で選びます。全件の入力の取得条件、版の確認、失敗時の非公開を守り、移転・パスの整理で必要な無効化を、局所的な最適化のために省きません。

| 方式 | 規則 |
| --- | --- |
| `DeltaOnUpdates` | 現在の索引へ差分を適用する。未構築・失効中の場合や、差分を適用できない場合は、全件を構築せず失効させる。 |
| `DeferOnUpdates` | 更新中には構築しない。 |

どちらの方式でも、その後の表示の準備が現在の索引を構築し、同じ入力に対する再表示はそれを再利用します。構築済みの索引への導入を不必要に失効させないための反映順序は[操作ごとの反映範囲](../library/mutations.md#操作ごとの反映範囲)に従います。

### 起動とIRデータ

導入の準備までに必要な読取りは、パス・ハッシュ・時刻・フォルダ・所持関係などの最小のカタログに限ります。全件のメンテナンス情報と譜面情報は、この必須の経路へ戻しません。プレイリストのヘッダーは独立に読み、項目は、最小のカタログと必要な譜面情報・スコアの準備の後に、同じ親の操作で直接反映して、保存済みの出力を完了します。

#### 順位のキャッシュ

`ir_data` はローカルの順位XMLから得た順位・参加人数・更新日時を、プレイヤーIDと譜面MD5ごとに保持します。互換性のため一意制約は加えず、`ir_data_idx(lr2id)` と非一意の `ir_data_idx_lr2id_hash(lr2id, hash)` を使います。差分の更新は `(hash, lr2id)` の削除と挿入で行います。

[順位キャッシュの読取りと保存](../integration/lr2-ranking.md#順位キャッシュの読取りと保存)は導入の準備の待機条件に含めません。

### DBの読取り・スキーマ・削除

読取り用の接続は、スキーマを作成・修復しません。書込みを伴う整理・解析の補完・ファイル差分の反映は、書込み可能なトランザクションに分けます。少数のパス・ハッシュの問い合わせを、全表の具体化へ広げません。

#### スキーマの準備

| 処理 | 契約 |
| --- | --- |
| 通常のスキーマの準備 | `song` の `hashidx(hash)`、`parentidx(parent)`、アプリ側の `song_idx_folder(folder)` の不足を補う。 |
| `EnsureAppOwnedSchema()` | アプリ用の表・索引を現行化し、`app_schema_version(name='app_schema')` に `1` を記録する。 |
| `RepairAppOwnedSchema()` | 既存のハッシュの行を保ってアプリ用のスキーマを修復する。 |
| `EnsureLibraryStartupSchema()` | 起動に必要な既存の表・索引・版を、一つのトランザクションで準備する（下記）。 |

どの準備でも全譜面を読んで `chart_digest_map` を埋める処理は行いません。配布用メタデータの `chart_info_schema_version` とDB内の `app_schema` は別の契約です。

`EnsureLibraryStartupSchema()` はDDLごとに確定せず、失敗時は今回の構造・版の変更を巻き戻し、既存データと元の失敗を保ちます。原因を除けば次の明示実行で準備でき、成功後の再実行でも既存行を保ちます。スキーマ定義・版と他のスキーマ操作の確定境界は変えません。

初回連携でアプリの表を新設しても修復の警告は出しません。既存の `playlist_entry` へのSHA-256列・索引の追加、一意索引の再作成、既存のアプリデータの版の記録・現行化では警告します。

#### アプリのデータの削除

「BeMusicSeeker関連データをLR2データベースから削除」は、次を削除し、LR2の `song`、`folder`、`score` などは残します。

- `BeMusicSeekerOwnedTableNames` の表。
- 対応する `sqlite_sequence` の行。
- ネイティブの表に追加したアプリ用の索引。

初期化・再読込み・背景の更新の最中は受理しません。処理中は設定の操作を無効にし、成功後にアプリを終了します。アプリの表・索引を増やす場合は、この一覧と回帰テストも更新します。

#### SQLiteの互換範囲

LR2は `song.db` と `score.db` を開く際にスキーマ全体を解析します。一つでも読めない定義があればDBを使えないため、アプリが作成・変更するSQLiteファイルのスキーマはLR2が使う SQLite 3.6.7 で解析できる範囲に限ります。

| 対象 | 範囲 |
| --- | --- |
| LR2連携の `song.db` | アプリ所有の表・索引・トリガー・ビューと、`song`・`folder` などLR2の表へ追加した索引。 |
| `score.db` | [プレイ履歴の取得](../playlist/lr2-history-schema.md)で導入する表・索引・トリガー。 |
| standalone の `song.db` | LR2は開きませんが、同じ準備処理と定義を共有するため、同じ範囲に揃えます。 |

スキーマに次を使いません。

- 部分索引（`WHERE` 付きの索引）と、式を含む索引。索引は列と `COLLATE` だけで定義します。
- 生成列、`WITHOUT ROWID`、`STRICT`。
- トリガー・ビューの中の UPSERT（`ON CONFLICT ... DO`）、CTE（`WITH`）、ウィンドウ関数、`RETURNING`、行値、複数行の `VALUES`。
- 3.6.7 より後に追加された関数（`char()`、`unicode()`、`instr()`、`printf()`、`iif()`、JSON関数など）と、`BINARY`・`NOCASE`・`RTRIM` 以外の照合順序。

正規化は問い合わせ側で行います。スキーマの準備時に `playlist_entry_idx_candidate` の既存定義と比較し、式索引など定義が異なる場合だけ同名で作り直します。プレイリスト項目の行は書き換えません。

アプリの問い合わせ（一時表を含む）も同じ範囲を原則とします。超える場合は次表に箇所と理由を記録し、ファイルのスキーマに定義を残しません。

| 箇所 | 超える構文・関数と追加版 | 理由 |
| --- | --- | --- |
| [`BmsLibraryDbGateway`](../../../BeMusicSeeker/Models/BmsLibraryInternal/BmsLibraryDbGateway.cs)、[`Lr2FolderExistingRowLookup`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Lr2/Lr2FolderExistingRowLookup.cs)、[`Lr2SongDbSyncService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Lr2/Lr2SongDbSyncService.cs)、[`Lr2SongDbWriter`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Lr2/Lr2SongDbWriter.cs) の一時表への投入 | 複数行の `VALUES`（3.7.11） | 大量のパス・ハッシュ・生成列を一時表へ集める処理で、文の数と完了時間を抑えるため。一時表は接続の終了で消えます。 |
| [`Lr2SongDbWriter.BulkInsertGeneratedSongs`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Lr2/Lr2SongDbWriter.cs) の `song` への挿入 | 複数行の `VALUES`（3.7.11） | 新しい譜面の生成行を、一時表を経由せずに `song` へ直接 `INSERT OR REPLACE` する処理で、文の数と完了時間を抑えるため。 |
| [`Lr2SongDbSyncService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Lr2/Lr2SongDbSyncService.cs) の互換性の保守列とハッシュの変更判定、[`Lr2SongDbWriter`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Lr2/Lr2SongDbWriter.cs) の譜面情報の投影列・生成列・パス・`chart_digest_map` の変更判定 | 右辺が `NULL` 以外の `IS` / `IS NOT`（3.6.19） | `=`・`<>` では検出できない `NULL` を含む差分を判定し、両方とも `NULL` なら同値として、値の変わった行だけを更新するため。 |
| sqlite-net の `SaveTransactionPoint`・`RollbackTo` を使う書込み（[`BmsLibraryDbGateway`](../../../BeMusicSeeker/Models/BmsLibraryInternal/BmsLibraryDbGateway.cs)、[`PlaylistPersistenceRepository`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistPersistenceRepository.cs) など） | `SAVEPOINT`・`ROLLBACK TO`・`RELEASE`（3.6.8） | 複数の表への変更を一つの確定単位にまとめ、失敗時に途中の変更だけを巻き戻すため。 |
| [`SQLiteConnectionEx.TryApplyReadOptimizedPragmas`](../../../BeMusicSeeker/Models/LR2/SQLiteConnectionEx.cs) | 負の値でKiB単位を指定する `PRAGMA cache_size`（3.7.10）、`PRAGMA mmap_size`（3.7.17） | 読取り接続のページキャッシュとメモリマップを広げ、大量の読込みの完了時間を抑えるため。接続ごとの性能設定で、適用に失敗しても結果を記録して無視し、処理を続けます。ファイルにもスキーマにも残りません。 |
| [`LR2SongDBExtended.Dump`](../../../BeMusicSeeker/Models/LR2/LR2SongDBExtended.cs) | `instr()`（3.7.15）、`char()`（3.7.16） | プレイリストのSQLバックアップで、`quote()` が切り詰める埋込みNULと、区切りに使う垂直TABを含む文字列を判別して復元可能に保つ必要があり、3.6.7 の関数だけでは埋込みNULを判別できないため。読取りだけの問い合わせです。 |

検査は、テスト支援の [`Sqlite367SchemaCompatibility`](../../../tests/BeMusicSeeker.TestSupport/Components/Sqlite367SchemaCompatibility.cs) で行います。本番の準備入口を通したDBの `sqlite_master` の定義文を字句解析し、上記の構文と、3.6.7 にある関数・照合順序の許可一覧に含まれない名前を報告します。式索引・部分索引・生成列・`WITHOUT ROWID`・`STRICT` は、定義文に加えて `PRAGMA index_xinfo`・`index_list`・`table_xinfo`・`table_list` の結果でも確認します。実際の SQLite 3.6.7 でDBを開く検査は行いません。

### パス整理とハッシュの所有関係

大量の削除と局所的なパスの整理（`PathCleanup`）は、対象のパス・ハッシュを一時表に集め、`song`、`bmson_song`、`maintenance`、`chart_digest_map` を同じトランザクションで集合として更新します。 背景行数に連動する処理の調べ方は[対象パス削除のDB処理量](../../acceptance/path-cleanup-db-work.md)に示します。

- 移転して残る保存主体の移動先は、完全一致で保護します。対応する `song` がなくても、対象の保守行は削除します。
- BMSの削除前のハッシュは、対象パスの一時表から主キーを引いて求め、ハッシュの索引全体を走査しません。
- 削除後に同じMD5の `song` が残る場合は、ハッシュの情報を保持します。
- BMSONの整理はBMSONと保守の行に限り、LR2の行・ハッシュの対応表の保存主体を作りません。
- 行ごとの孤児の判定や、全カタログの具体化には戻しません。

譜面情報の補完の保存では、パスとMD5が一致する既存のBMSの行の `level`、`difficulty`、`maxbpm`、`minbpm`、`bga`、`exlevel`、`longnote`、`random`、`karinotes` だけを更新します。基本の列・利用者が管理する列は再生成せず、欠落した行は挿入しません。所持主体のない `chart_info` もメタデータのキャッシュとして保持し、補完を理由に全削除しません。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 確定結果の登録後のカタログ版の公開、全置換・差分での版の一致 | [`CatalogOwnedCollectionOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.Commit.cs) | [`CatalogMaintenanceCurrentValueTests.CommittedRevision_IsRegisteredBeforeAnyThreadCanObserveIt`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/CatalogMaintenanceCurrentValueTests.cs) が、確定区間の内部の索引の更新で別スレッドを止め、観測できる版が登録済みであること、確定後に三つの版が一致して確定結果がちょうど一つであること、全置換で `ResetsPriorNotifications` の印が立つことを確認する。[`MainWindowCatalogProjectionTests.FullReplacementDuringRegularRequest_ConvergesWithoutUnhandledDispatcherException`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowCatalogProjectionTests.cs) が、通常一覧の要求の途中の全置換から、未処理のDispatcher例外なく確定後のカタログへ収束して終了できることを確認する。確定区間の内部の失敗は静的に確認する。 |
| 共通現在値の確定版、同値、確定順、旧いスナップショット、局所の仕事量 | [`CatalogOwnedCollectionOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.Commit.cs) | [`CatalogMaintenanceCurrentValueTests`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/CatalogMaintenanceCurrentValueTests.cs) が、共通の書込み主体と実際の待ち行列で、旧新の値、退役、対象外の件数を変えた条件での仕事量を確認する。実DBの保守・文字コードは [`BmsLibraryMaintenanceServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/BmsLibraryMaintenanceServiceTests.cs) / [`BmsLibraryMaintenanceServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Maintenance/BmsLibraryMaintenanceServiceTests.cs) が担う。 |
| 保守表の初回反映と個別適用 | [保守情報の照合](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogMaintenanceOwner.cs)、[現在値の一括採用](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/OwnedChartCollectionState.cs) | [CatalogMaintenanceCurrentValueTests](../../../tests/BeMusicSeeker.Core.Tests/Catalog/CatalogMaintenanceCurrentValueTests.cs) の `Hydration_` 系列で全件一致、既存値と仮値の混在、同値、同一パス再登録、重複行索引の有無、旧い捕捉値と準備中の失敗を確認します。[Windowsの実DBテスト](../../../tests/BeMusicSeeker.Windows.Tests/Maintenance/BmsLibraryMaintenanceServiceTests.cs) の `DeferredMaintenanceHydration_AttachesRowsRemovesStaleAndPublishesResourceHealth` が、不要行の削除・健全性索引・警告と保守通知を確認します。 |
| 初回のBMSONの順序の確定と、構築済みの候補の整合 | [`CatalogOwnedCollectionOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.Commit.cs)、[`OwnedChartCollectionState`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/OwnedChartCollectionState.cs) | [`CatalogMaintenanceCurrentValueTests.FirstUpsert_CommitsExistingBmsonOrderAndWarmCandidatesTogether`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/CatalogMaintenanceCurrentValueTests.cs) が、対象外の件数を変えた条件で、順序の差分、同じ確定の候補、旧いスナップショットの不変、次の通常の追加・更新の局所性を確認する。同じクラスの整列済み・単一のBMSONのケースが、既存の候補の除去・追加がないことを確認する。位置が変わらないキーと、後続の大文字小文字を区別した移転、位置が変わらない捕捉パスの再捕捉は、保持済みの索引と、新しく構築した全候補順で照合する。表示順と選択への接続は [`RegularChartNormalLibraryRefreshTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/ChartList/RegularChartNormalLibraryRefreshTests.cs) / [`RegularChartNormalLibraryRefreshTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/ChartList/RegularChartNormalLibraryRefreshTests.cs) が担う。 |
| 保存行の順序、移転、一定の差分の仕事量 | [`CatalogOwnedCollectionOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.cs)、[`CatalogStorageIndexedSequence`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogStorageIndexedSequence.cs)、[`CatalogMutationOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogMutationOwner.cs) | [`CatalogMutationOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/CatalogMutationOwnerTests.cs) |
| 範囲だけの取得と、通常一覧の形式の選択・捕捉の順 | [`CatalogStorageIndexedSequence`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogStorageIndexedSequence.cs)、[`OwnedChartCollectionState`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/OwnedChartCollectionState.cs)、[`RegularChartListOwner`](../../../BeMusicSeeker/ViewModels/ChartList/RegularChartListOwner.cs) | [`CatalogMutationOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/CatalogMutationOwnerTests.cs) の `FormatRangeOperations_VisitOnlyRequestedBmsonEntriesRegardlessOfBmsBackground`、`RangeEnumerationAndCapture_PreserveBoundsOrderAndCapturedValues`、`NormalSourceCaptureAndProjection_VisitEachIncludedEntryOnce` が、対象外のBMSの件数を変えた条件で、範囲内の訪問、相対位置、明示的なコピー、捕捉の前から本番の行の生成までの仕事量を確認する。[`OwnedChartCollectionProjectionTests.CaptureSnapshot_PreservesCatalogOrderAndExcludesPathlessRows`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/OwnedChartCollectionProjectionTests.cs) が、形式別の捕捉の順、内部移転後の位置・識別の継承、旧い捕捉値を確認する。 |
| 所持集合の順序、完全一致の参照、未構築の索引、実パスの集計 | [`OwnedChartCollectionState`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/OwnedChartCollectionState.cs)、[`LibraryChartRefIndexSnapshot`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/LibraryChartRefIndexSnapshot.cs) | [`OwnedChartCollectionLookupMembershipTests`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/OwnedChartCollectionLookupMembershipTests.cs)、[`OwnedChartCollectionReferenceIndexTests`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/OwnedChartCollectionReferenceIndexTests.cs)。後者が混在する部分木の件数と列挙順、BMSONだけの範囲の走査省略、入力列挙後の取消、同一パスの曖昧性と差分更新後の結果を確認する。 |
| スコアのスナップショットの公開と版の進行 | [`BMSLibrary.ScoreOwnership`](../../../BeMusicSeeker/Models/Library/BMSLibrary.ScoreOwnership.cs) | [Coreのスコア公開試験](../../../tests/BeMusicSeeker.Core.Tests/Catalog/ScoreSnapshotPublicationTests.cs)と[Windowsのスコア公開試験](../../../tests/BeMusicSeeker.Windows.Tests/Catalog/ScoreSnapshotPublicationTests.cs)で、ローカル成績の公開と順位だけの変更での版・変更キー・参照の扱いを確認する。通知失敗とスコア採用の独立性は[起動](../runtime/startup.md#保存済みスコアの採用と通知)と[順位](../integration/lr2-ranking.md#一覧への反映)の検証で分担する。 |
| 導入済みの索引、最後の所持主体、旧いスナップショット | [`InstalledChartLookupIndexState`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/InstalledChartLookupIndexSnapshot.cs)、[`CatalogOwnedCollectionOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.cs) | [`BmsLibraryInstallEstimationServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Install/BmsLibraryInstallEstimationServiceTests.cs)、[`OwnedChartCollectionInstalledOverlayTests`](../../../tests/BeMusicSeeker.Windows.Tests/Catalog/OwnedChartCollectionInstalledOverlayTests.cs)、[`BmsLibraryPackageInstallServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Install/BmsLibraryPackageInstallServiceTests.cs) / [`BmsLibraryPackageInstallServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Install/BmsLibraryPackageInstallServiceTests.cs) の `OverwritePendingInstalledOnlyPackagesResources_UsesWarmCatalogWithoutChartDelta`、`InstallChartPackagesAuto_UsesPreflightDestinationAndWarmDelta`、`InstallPendingPackagesToEstimatedDestinations_UsesPreflightDestinationAndWarmDelta`、`ForceInstallPendingPackages_UsesPreflightDestinationAndWarmDelta` が、対象外の項目がある条件で全件の列挙が0件であること、譜面の差分を伴う経路ではMD5索引の更新が対象の件数に限られること、リソースだけの経路では既存のスナップショットを維持することを確認する。 |
| 参照解決索引の事前準備 | [`CatalogOwnedCollectionOwner.Playlist`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.Playlist.cs)、[`PlaylistDetailDataSource`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistDetailDataSource.cs) | [`PlaylistWorkspaceDetailRefreshTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceDetailRefreshTests.cs) の `PlaylistLibraryIndexPrewarm_RealDataSourceReusesWarmResolveIndexAfterTwoRemovals` が構築中の保守確定・再構築なしの現在値と版・表示準備を、[`PlaylistResolvePrewarmTests`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/PlaylistResolvePrewarmTests.cs) が候補変更・全置換・同期取得との競合時の代表と構築回数、取消・例外後の再取得を確認する。 |
| 主・所持ハッシュの初期構築と再利用 | [確定時の実差分](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.Commit.cs)、[主索引の準備](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.Installed.cs)、[所持ハッシュの作成と公開](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.cs) | [OwnedChartCollectionLookupMembershipTests](../../../tests/BeMusicSeeker.Core.Tests/Catalog/OwnedChartCollectionLookupMembershipTests.cs) の `WarmHashIndexes` 系列で採用行、種別、走査回数、先行・同時要求と取消を、[PlaylistSummaryMutationAndWarmTests](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistSummaryMutationAndWarmTests.cs) で全置換・段階削除後の件数、版と旧スナップショット、削除確定後から操作終端までの共同構築を確認する。[CatalogMutationOwnerTests](../../../tests/BeMusicSeeker.Core.Tests/Catalog/CatalogMutationOwnerTests.cs) では差分走査の同一MD5置換・SHA-256だけの変更で主索引を再利用することを確認する。[実導入](../../../tests/BeMusicSeeker.Core.Tests/Install/BmsLibraryPackageInstallServiceTests.cs) と[ハッシュの変更](../../../tests/BeMusicSeeker.Windows.Tests/Catalog/OwnedChartCollectionInlineDigestTests.cs) では主索引の加算が一度であることを確認する。 |
| 所持ハッシュとプレイリストの代表の差分・通知の順 | [`CatalogOwnedCollectionOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.cs)、[`PlaylistLibraryResolveIndexSnapshot`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistLibraryResolveIndexSnapshot.cs) | [`PlaylistSummaryOwnedHashTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistSummaryOwnedHashTests.cs)、[`PlaylistSummaryMutationAndWarmTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistSummaryMutationAndWarmTests.cs)、[`PlaylistSummaryResolveIndexTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistSummaryResolveIndexTests.cs)、[`OwnedChartCollectionInlineDigestTests`](../../../tests/BeMusicSeeker.Windows.Tests/Catalog/OwnedChartCollectionInlineDigestTests.cs) の `BuildInlineChartInfo_DispatchesDigestMutationToOwnedAdjacentIndexes`、`BuildInlineChartInfo_WarmDigestDeltaStaysLocalAcrossTwoOperations`、`BuildInlineChartInfo_ShaOnlyChangeUpdatesShaLookupAndResourceHealthWithoutPrimaryLookupRebuild`、[`BmsLibraryDuplicateServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/BmsLibraryDuplicateServiceTests.cs) / [`BmsLibraryDuplicateServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Maintenance/BmsLibraryDuplicateServiceTests.cs) の `MergeChartDirectory_TwoWarmOperationsKeepIndexesCurrentWithoutFullRebuild` が、二回の局所的な差分、旧いスナップショット、通知時点のMD5・SHA-256の解決とSHA-256だけの更新、対象外の項目がある条件で全件の列挙が0件であること、MD5索引の更新が対象の件数に限られることを確認する。 |
| 確定後の候補の変更、構築しない索引、重複警告の配送 | [`CatalogOwnedCollectionOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.cs) | `CatalogMaintenanceCurrentValueTests.ReceiptSnapshot_ResolvesCapturedCandidateAfterLaterCommit` と `CurrentCommit_DoesNotBuildColdIndexesAndTracksOnlyAnalysisInputs` が、確定後の候補の変更と後続の現在値の混在の防止、未構築・全置換時の非構築を確認する。`BmsLibraryDuplicateServiceTests.SearchDuplicateChartGroups_PublishesCommittedWarningsAfterLocksRelease` が重複警告の配送と通知先の失敗を、`CatalogMaintenanceCurrentValueTests.CommitQueue_KeptAfterApplyFailureAndLegacyNotificationClear` が確定後の例外と補助通知の削除を確認する。 |
| 参照索引と親フォルダの候補 | [`BmsLibraryParentFolderCacheService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/BmsLibraryParentFolderCacheService.cs) | [`BmsLibraryParentFolderCacheServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Catalog/BmsLibraryParentFolderCacheServiceTests.cs) / [`BmsLibraryParentFolderCacheServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Catalog/BmsLibraryParentFolderCacheServiceTests.cs)、[`PlaylistViewPipelineTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistViewPipelineTests.cs) / [`PlaylistViewPipelineTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistViewPipelineTests.cs)、[`PlaylistWorkspaceDetailRefreshTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceDetailRefreshTests.cs) |
| リソースキーの親の名前の保持、名前の空白の保持と本体が空の名前の除外、末尾の拡張子の同一視、三種別、自己所有と祖先の所有、逆引き | [`EverythingResourceIndexBuilder`](../../../BeMusicSeeker/Models/Utils/Scanning/EverythingResourceIndexBuilder.cs)、[`EverythingFileScanner`](../../../BeMusicSeeker/Models/Utils/Scanning/EverythingFileScanner.cs)、`ChartDirectoryScanBuilder` | [`EverythingFileScannerTests`](../../../tests/BeMusicSeeker.Core.Tests/Scanning/EverythingFileScannerTests.cs) の `Scan_BuildsOwnershipHashesAndReverseLookupForConsumers` が、応答から各面の項目と更新日時・逆引き・健康度・通常の推定までを独立に求めた値で接続し、所有者のない資源が索引に入らないことも確認する。`Scan_PreservesWhiteSpaceInResourceNames` と `ChartDirectoryScanBuilderTests.BuildFromAbsolutePaths_PreservesWhiteSpaceInResourceNames` が、二つの走査で同じ入力の空白を含む名前と本体が空の名前の扱い・所有先・逆引きを、`DirectoryResourceLookupCacheTests.AddDir_KeepsWhiteSpaceInResourceNamesAndSkipsEmptyStem` が差分更新を、`BmsLibraryInstallEstimationServiceTests.PackageInstallEstimationSnapshotBuilder_BundledResourcesKeepWhiteSpaceNames` が同梱資源を、`BmsLibraryMaintenanceServiceTests.BuildResourceHealthSnapshot_PhysicalIndexAndPlacementUseOneLookupKey` と `BuildResourceHealthSnapshot_OptionalImageDistinguishesBlankStems` が物理照合・索引・配置の一致を、`EverythingFileScannerTests.BuildReverseLookup_MatchesSimpleDictionaryAcrossBoundaries` が照合値の区間とディレクトリ数の境界を確認する。`ChartDirectoryScanBuilderTests.BuildFromAbsolutePaths_PreservesDirectoryNamesAndLeafAliasesWithNearestOwnership` が管理側の代表を、`BmsLibraryMaintenanceServiceTests.BuildResourceHealthSnapshot_DistinguishesAliasLikeDirectoriesWithoutFileFallback` が取得済みの参照の正負、元の記述、代替のファイル確認が0件であることを確認する。 |
| 絶対のドライブルート、通常・UNCの正規形、ルートの自己所有と祖先の所有 | `EverythingResourceIndexBuilder`、`DirectoryResourceLookupCache`、`BmsLibraryMaintenanceService` | `EverythingFileScannerTests` のドライブルートの条件と `AssignOwners_HandlesUncRoot`、`ChartDirectoryScanBuilderTests.BuildFromAbsolutePaths_PreservesDriveRootAndDescendantOwnership`、`DirectoryResourceLookupCacheTests.CreateFromCanonicalArrays_PreservesAbsoluteDriveRootInEverySurface`、`BmsLibraryMaintenanceServiceTests.BuildResourceHealthSnapshot_PreservesRootIdentityWithoutFileFallback` が境界を分担する。 |
| リソースの構造共有、候補順、変更なしの書込みの抑制 | [`DirectoryResourceLookupCache`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Resources/DirectoryResourceLookupCache.cs)、[`ResourceReverseLookupMap`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Resources/ResourceReverseLookupMap.cs)、[`DirectoryResourceEntryStore`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Resources/DirectoryResourceEntryStore.cs) | [`DirectoryResourceLookupCacheTests`](../../../tests/BeMusicSeeker.Core.Tests/Resources/DirectoryResourceLookupCacheTests.cs)、[`ResourceReverseLookupMapTests`](../../../tests/BeMusicSeeker.Core.Tests/Resources/ResourceReverseLookupMapTests.cs) |
| 成功した変更だけの一括公開、失敗時の旧い索引の保持 | [`LibraryResourceIndexOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Resources/LibraryResourceIndexOwner.cs)、[`LibraryMutationOwner`](../../../BeMusicSeeker/Models/Library/BMSLibrary.LibraryMutationOwner.cs) | [`LibraryResourceIndexOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Resources/LibraryResourceIndexOwnerTests.cs)、[`BmsLibraryPackageInstallServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Install/BmsLibraryPackageInstallServiceTests.cs) / [`BmsLibraryPackageInstallServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Install/BmsLibraryPackageInstallServiceTests.cs)、[`OwnedChartCollectionLibraryMutationTests`](../../../tests/BeMusicSeeker.Windows.Tests/Catalog/OwnedChartCollectionLibraryMutationTests.cs) |
| 健全性の差分、警告の順、未計算の情報と書込みの同期 | [`ResourceHealthIndexSnapshot`](../../../BeMusicSeeker/Models/BmsLibraryInternal/ResourceHealth/ResourceHealthWarningProjection.cs)、[`ResourceHealthIndexOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/ResourceHealth/ResourceHealthIndexOwner.cs) | [`BmsLibraryMaintenanceServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/BmsLibraryMaintenanceServiceTests.cs) / [`BmsLibraryMaintenanceServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Maintenance/BmsLibraryMaintenanceServiceTests.cs)、[`ResourceHealthIndexOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/ResourceHealth/ResourceHealthIndexOwnerTests.cs)、[`ResourceHealthFullOwnedTargetFreshnessTests`](../../../tests/BeMusicSeeker.Core.Tests/ResourceHealth/ResourceHealthFullOwnedTargetFreshnessTests.cs) |
| 使用ファイルの件数、単純な充足率、要求0件・未解決・未判定、旧い保存値、補助画像の組合せ | [`ResourceHealthMaintenanceSnapshot`](../../../BeMusicSeeker/Models/BmsLibraryInternal/ResourceHealth/ResourceHealthMaintenanceSnapshot.cs)、[`BmsLibraryMaintenanceService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Maintenance/BmsLibraryMaintenanceService.cs) | [`BmsLibraryMaintenanceServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/BmsLibraryMaintenanceServiceTests.cs) / [`BmsLibraryMaintenanceServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Maintenance/BmsLibraryMaintenanceServiceTests.cs) が、件数、キャッシュの共有、未解決の分離、保存、未判定の投影を確認する。既存の列からの検査完了の導出と、不完全な組合せの区別も、保守のテストで確認する。旧い保存値と未解決の結果をDBから復元した後の、通常の補完の省略と強制的な再評価は [`BmsLibraryInitializationLoadTests`](../../../tests/BeMusicSeeker.Core.Tests/Startup/BmsLibraryInitializationLoadTests.cs) が確認する。追加の移行や印がないことは静的に確認する。 |
| 三分類、個別の照合できない参照の数、照合できる集合の存在のキャッシュ | `ChartResourceSnapshot`、`BmsLibraryMaintenanceService`、`ChartResourceExistence` | `BmsLibraryMaintenanceServiceTests` が、同じキーの1/1・1/2・1/3、拡張子のない裸のファイルの陰性、用途・ハッシュの衝突、既知の0/0、必要な配置が未取得の場合を確認する。`BuildResourceHealthSnapshot_ResourceSetCacheKeepsBlankNameKeysDistinct` が、同じフォルダで空白だけの名前を使う譜面と使わない譜面が存在数を共有しないことを両方の評価順で確認する。`BuildResourceHealthSnapshot_PhysicalIndexAndPlacementUseOneLookupKey` が、物理確認、フォルダの一覧、索引、候補配置で同じ正負になることを確認する。 |
| 起動のスキーマの準備の一括確定、途中の失敗、既存の行の保持、明示的な再実行 | [`BmsLibraryDbGateway.EnsureLibraryStartupSchema`](../../../BeMusicSeeker/Models/BmsLibraryInternal/BmsLibraryDbGateway.cs) | [`AppSchemaPreflightServiceTests`](../../../tests/BeMusicSeeker.Core.Tests/Startup/AppSchemaPreflightServiceTests.cs) が、新しい読取り専用の接続から、成功後の表・索引・版、後段のSQLの障害による構造・列・版の巻戻しと元の行の保持、障害を除いた後の明示的な再実行を確認する。 |
| SQLiteの互換範囲の検査器 | [`Sqlite367SchemaCompatibility`](../../../tests/BeMusicSeeker.TestSupport/Components/Sqlite367SchemaCompatibility.cs) | [`Sqlite367SchemaCompatibilityTests`](../../../tests/BeMusicSeeker.Core.Tests/Verification/Sqlite367SchemaCompatibilityTests.cs) が、禁止事項ごとの定義文（以前の開発版が作った式の候補索引を含む）を報告の分類・関数名で拒否し、文字列・識別子・注釈の中の語、許可した関数・照合順序、sqlite-net が生成する定義を受理することを確認する。実DBでは、定義文だけでなく `PRAGMA` から式索引・部分索引・生成列・`WITHOUT ROWID`・`STRICT` を報告することを確認する。 |
| `song.db` のスキーマ準備後の互換範囲 | [`StandaloneLibraryDatabase`](../../../BeMusicSeeker/Models/BmsLibraryInternal/StandaloneLibraryDatabase.cs)、[`BmsLibraryDbGateway`](../../../BeMusicSeeker/Models/BmsLibraryInternal/BmsLibraryDbGateway.cs) | [`AppSchemaPreflightServiceTests.PrepareSchema_LeavesOnlySqlite367CompatibleDefinitions`](../../../tests/BeMusicSeeker.Core.Tests/Startup/AppSchemaPreflightServiceTests.cs) が、standalone の作成、LR2連携の `EnsureAppOwnedSchema()`・`RepairAppOwnedSchema()` と続く `EnsureLibraryStartupSchema()` の後、読取り専用の接続で全定義が互換範囲に収まることを確認する。式の候補索引からの置換は [`PlaylistEntryCommitTests.EnsureSchema_ReplacesDevelopmentExpressionCandidateIndexWithoutRewritingRows`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistEntryCommitTests.cs) が担う。 |
| `score.db` のプレイ履歴の導入後の互換範囲 | [`Lr2PlayHistorySchemaService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/PlayHistory/Lr2PlayHistorySchemaService.cs) | [`Lr2PlayHistorySchemaServiceTests.InstallOrRepair_LeavesOnlySqlite367CompatibleDefinitions`](../../../tests/BeMusicSeeker.Core.Tests/PlayHistory/Lr2PlayHistorySchemaServiceTests.cs) が、導入後に読取り専用で開いた `score.db` の全定義が互換範囲に収まることを確認する。 |
| 導入の差分の通知前の反映と、統合後の遅延構築 | [`LibraryMutationOwner`](../../../BeMusicSeeker/Models/Library/BMSLibrary.LibraryMutationOwner.Common.cs)、[`RegularChartListOwner`](../../../BeMusicSeeker/ViewModels/ChartList/RegularChartListOwner.cs) | [`BmsLibraryPackageInstallServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Install/BmsLibraryPackageInstallServiceTests.cs) / [`BmsLibraryPackageInstallServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Install/BmsLibraryPackageInstallServiceTests.cs) の `UsesPreflightDestinationAndWarmDelta` を含む自動・推定先・強制の導入のテストが、現在性、局所的な差分、旧いスナップショットを確認する。[`BmsLibraryDuplicateServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/BmsLibraryDuplicateServiceTests.cs) / [`BmsLibraryDuplicateServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Maintenance/BmsLibraryDuplicateServiceTests.cs) の `MergeChartDirectory_RechecksResourcesWithinAcceptedOperation` が、BMS・BMSONの実際の統合後の未構築の状態、初回の表示での構築、同じ世代での再利用を確認する。 |
| 局所的なパスの整理の処理量、旧いハッシュの捕捉、残る所有者の保護 | [`BmsLibraryDbGateway`](../../../BeMusicSeeker/Models/BmsLibraryInternal/BmsLibraryDbGateway.cs) | [`CatalogMutationOwnerTests.ApplyCatalogMutation_PathCleanupUsesBoundedExactSetAndPreservesDigestOwnership`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/CatalogMutationOwnerTests.cs) が、実際の接続の実行統計（`PROFILE`）で全件走査の手順（`FULLSCAN_STEP`）と仮想マシンの手順（`VM_STEP`）を観測し、補助的に問い合わせの計画も確認する。 |

## 関連資料

[BMS・BMSONの共通モデル](../library/chart-model.md)、[ライブラリ変更](../library/mutations.md)、[起動](../runtime/startup.md)、[データ規模と性能](performance-and-scale.md)。
