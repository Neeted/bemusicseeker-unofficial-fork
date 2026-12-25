# 設定ファイルの保存と回復

## 目的と適用範囲

ポータブル設定ファイルの読込み、保存、破損時の起動、既存設定の移行を定めます。既存値を失った状態を正常な空設定として扱わないことを基本とします。

## 用語

[共通用語集](../glossary.md)を参照します。コードの識別子は原表記を使います。

## 仕様

### 所有者と保存先

正本は `config/user.config` です。単一起動用のミューテックスを取得する前に、設定の読込み・移行・回復・書込みを開始しません。アプリケーションのコンストラクターではパスとログを用意し、設定値へ先行アクセスしません。

保存は同じディレクトリの一時ファイルへ書き、成功した内容を置換または移動で公開します。成功を返した場合だけ保存完了です。読取り専用、共有違反、アクセス拒否、シリアライズ、構造不正、書込みの失敗は、対象パスと原因を持つ `PortableSettingsException` として返します。保存処理自身は画面を表示しません。後片付けの失敗で主原因を置き換えず、既存ファイルの内容を可能な限り保持します。

ファイルがない場合は既定値から開始できます。既存ファイルが読めない場合、不正なXMLや必要な構造の欠落は空設定ではありません。個々の設定キーがない場合の既定値適用とは区別します。

`double`・`float` は地域依存の文字列を介さず型付きで保存し、異なる地域設定で開き直しても同じ精度で復元します。未知の設定キーも保持します。

`SerializableVersion` は地域に依存しない整数をドットで区切ります。LR2の表・環境設定の `customfolder`・`titleflash`・`autoreload` は前後の空白と符号を許す同じ地域非依存の整数文法で読み、不正・欠落時は各項目の既定値を使います。DB自動再読込みの手動専用値は整数 `0` で保存します。

GitHubのスター依頼の4項目（`GitHubStarPrompt*`）の既定値、不正値と未知の状態の扱いは[GitHubのスター依頼](../ui/github-star-prompt.md#保存する項目)を正本とします。

`AutoInstallAfterAutomaticEstimation` はキー欠損時に `false` とし、更新だけで有効にしません。保存した真偽値は開き直しても保持します。操作と編集は[設定仕様](settings.md#取り込み後の自動推定に続く導入)を参照します。

### 項目保存と公開

#### 共通の保存と公開

設定を確定する時機と保存する時機は、項目の用途で決まります。

| 用途 | 確定と保存 |
| --- | --- |
| 通常項目（外観、音量、音声出力、通信、一覧の列、検索のお気に入りなど） | 有効な入力を即時に公開し、変更を非同期でまとめて保存する。開始済みの操作は、その操作が捕捉した値を使う。 |
| 保存成功が確定条件の項目（実行環境、出力配置、プレイヤー連携、バックアップ、編集したレコードなど） | `Settings.Commit` 等で対象の項目を保存し、必要な媒体の保存がすべて成功した時点で公開する。失敗時は直前の確定値を使い続ける。 |
| 復元状態と起動記録 | ウィンドウ配置・再生パネルの開閉・検索履歴の追加などは終了時に保存する。起動バージョンは起動時に記録する。検索履歴の明示削除は削除に必要な保存の成功後に確定する。 |

同値の通知は変更として扱いません。書込み直前の保存先XMLに対象の変更だけを適用し、無関係な最新の保存値と未知のキーを保ちます。バッチ、同期の項目保存、終了時の状態保存で、同じ媒体の読取りから原子的な置換までを直列化します。実行中の設定全体の再読込みや実処理・通知の待機は、この範囲に含めません。

#### 通常項目の非同期保存

通常項目は最後の変更から1秒後を目安に保存します。入力が続く場合も、最初の未保存の変更から5秒を目安にその時点の差分を保存します。設定画面を通常の操作で閉じたときと明示的な再試行では、直ちに保存を要求します。終了・再起動との合流は[終了時の設定保存](shutdown.md#終了時の設定保存)に従います。

保存用の差分を確定した後、ファイルへの書込みは作業スレッドで行います。可変の列設定も画面のDispatcher上で保存用に捕捉します。書込み中に同じキーが再変更されたときは、先行の成功・失敗にかかわらず新しい値を未保存として保持します。明示的な保存要求は進行中の書込みに合流し、成功すれば、待機中に受理した差分も続けて書き込みます。合流した書込みが失敗した場合は、その要求では待機中に受理した差分を書き込まず、失敗した差分とともに未保存として残し、失敗を返します。終了・再起動の合流も同じです。

保存に失敗した場合は、原因を記録し、既に採用した値と未保存の差分を保持します。メイン画面と設定画面に操作を妨げない保存失敗の案内と「再試行」を表示し、保存に成功すると解消します。設定画面の閉鎖・再表示をまたいで同じ状態を使います。失敗後に通常項目を新しく変更すると、その変更を起点に同じ間隔で、失敗した差分も含めて保存します。書込み中に受け付けた変更も新しい変更として扱います。新しい変更がない間は、時間の経過だけで再試行しません。

#### BMZ Playerの取得元と準備

取得元の選択は `ScoreSource` に保存します。BMZ Playerでは、データフォルダ `BmzDataDirectory` とプロファイルID `BmzProfileId` を一組として保存します。取得元をBMZ Playerに確定する操作では、三項目を同じ保存境界へ渡します。他を選択したまま準備する場合は後二項目だけを保存します。

解決した `score.db` のパスや `config.toml` の `active_profile` は項目として保存しません。成績を取得する操作では、確定済みの取得元・データフォルダ・プロファイルIDを同じ設定スナップショットに捕捉します。設定の成立と失敗時の表示は[BMZ Playerのデータフォルダとプロファイル](settings.md#bmz-playerのデータフォルダとプロファイル)に従います。

#### 動作モードと出力設定

動作モードの変更では、選んだモードと確認後の最新の確定LR2パス三項目だけを保存します。未確定の詳細は含めません。未設定・不正なパスも保持し、XMLが無効でもモードは保存できます。利用開始時の必須検査や、稼働中の再起動とは区別します（[設定仕様](settings.md#lr2の場所と設定xml)）。

出力設定は、その回のセクションの項目だけを保存・公開し、他の区分の未確定の候補と未公開の保存値を混ぜません。

- XMLの登録は一回の差分保存で行い、同値の再保存は明示された場合に限ります。
- 必要な保存をすべて終えてから、受理した配置をLR2の所有者と構成へそのまま公開し、設定全体から取り直しません。
- プロファイル構築前は、正本の該当する既知の完全一致の登録だけを調整します。物理的な移行・削除やDB整理は始めません。

LR2のXMLの検索登録は、共有する所有者の採用済みの正本に、その回の差分だけを適用し、利用者のルートと管理出力のルートを保ちます。日常の表のプロパティの変更・集約編集・削除・ルートの同期も同じ正本を使い、外部の文書を再読込みせず、別の操作で成立済みの登録を戻しません。

#### 確定したBMS登録

確定した利用者のBMS登録の読取りと関連する項目の保存は、[`BmsRootRegistrationStore`](../../../BeMusicSeeker/Models/Settings/BmsRootRegistrationStore.cs) が担当します。

| 操作 | 保存と公開 |
| --- | --- |
| 設定画面の一覧の確定 | その回の最終の一覧と捕捉済みの導入先を関連する媒体へ保存し、全ての必要な保存の後だけ限定公開する。 |
| ライブラリの削除後の登録解除 | 最終の利用者の一覧だけを保存し、`BMSInstallDir` を書かない。単独動作は一覧と旧 `BMSRootPath` を一回で保存・公開し、LR2連携は共有する所有者の利用者の登録だけを保存・公開する。LR2の解除のために、変更しない `user.config` を再保存しない。 |

物理的な範囲から解除の対象・残存の一覧を求める判断は、ライブラリに置きます。

#### 走査で確認した登録の表記

走査で確認した登録の表記は、`SaveRootChanges` がその回の同じ場所の差分だけを保存します。

- 大文字小文字の違いも、通常の追加・削除の差分として扱い、同じ場所の置換は元の位置へ適用します。
- 欠落・親子・未確認の登録と管理の登録を全一覧で置き換えず、別の操作の保存済みで未公開の値を保持します。
- 単独動作は、既存の一覧と `BMSRootPath` を一組で保存し、変更したルートと同じ場所の `BMSInstallDir` だけをそろえます。
- 利用者の登録と管理の登録の双方で、確認したルート全体の接頭辞だけを適用し、通常・ROOT・追加の出力基点も同じ根拠の範囲へそろえます。未確認の後半部分と兄弟の基点には波及させず、物理的な移行は行いません。
- 保存直前のXMLの正本と設定の現在値を対象にするため、別の場所へ進んだ値を、古い操作の入力から再追加しません。公開済みの登録と既存の適用済みの配置は、それぞれの現在値へ同じ接頭辞だけを適用し、保存済みで未公開の配置を再捕捉しません。

#### サウンドセットディレクトリの登録

`SoundSetDirectories` は、[関連性がなくても導入先候補に残すフォルダ](../library/install-estimation.md#サウンドセットディレクトリ)を登録順に改行区切りで保存します。既定は空で、キーのない旧設定も空として読みます。消失したフォルダの登録も保持します。

読取りと更新は `BmsRootRegistrationStore` だけが行います。設定画面の編集、[ライブラリ変更に伴う追従](../library/mutations.md#サウンドセットディレクトリの登録の追従)、走査で確認したルートの表記訂正は、最新の登録を読み取ってから保存するまでを一つの更新として扱い、互いの変更を失いません。値が変わらなければ保存も通知もしません。通知は保存に成功した後、更新の排他を解放してから行います。保存に失敗した場合は公開値と保存値を変えません。

#### LR2連携での媒体の順序と失敗

LR2連携でBMS登録や走査時の表記訂正を行うときは、XMLの差分、必要な設定項目の順に保存します。すべて成功してから、対象項目、LR2の所有者の登録と配置、構成の適用済み配置の順に今回の差分だけを公開します。

| 失敗の位置 | 結果 |
| --- | --- |
| XMLの保存 | DB処理へ進まない。 |
| XMLの成功後の設定の保存 | 保存した文書を保持し、その回の分を未公開とする。 |
| 登録の成立後のDBの失敗・取消 | 登録を巻き戻さない。 |
| 成功の通知 | 成立済みの保存を失敗へ読み替えない。 |

限定公開の後に一回だけ成功を通知します。モデル側は親フォルダのキャッシュを失効させてスケジューラーで通知し、設定側は確定済みの一覧・導入先だけを通知します。編集中の候補は変えません。

### 起動時の回復

最初の設定値を取得する前にファイルを検証します。回復の対象はXMLの構文破損だけです。

| 状態 | 起動時の扱い |
| --- | --- |
| 有効な正本がある | 保全ファイルの有無によらず正本を優先する。 |
| 正本のXMLの構文が壊れている | 既存の保全先と衝突しない `user.config.broken-*` へ移動し、初期化と保全先を警告してから最小構造を作る。表示言語など一部の値の救出や旧設定の移入はしない。 |
| 正本がなく保全ファイルだけが残る | 旧設定を自動移入せず最小構造を作る。 |
| 読込み・構造検証・保全・新規作成・旧設定移入の失敗 | 起動を中止する。設定取得・テーマ初期化・メイン画面作成には進まず、終了時にミューテックスを解放する。 |
| 読込み成功後の正規化値・バージョン記録の保存だけが失敗 | 警告し、メモリー上の正規化値で継続できる。保存時の再読込みの失敗は含まない。 |

保全ファイル名にはグレゴリオ暦のUTC日時 `yyyyMMddTHHmmssfffffffZ` とGUIDの接尾辞を使い、別の回復履歴は持ちません。共通作業ディレクトリのセッション名もUTC日時 `yyyyMMddHHmmssfff` とPIDを地域に依存せず表し、既定の接頭辞・接尾辞、所有判定と回収条件を保ちます。

通常動作中の保存では回復を行いません。不正な設定ファイルは上書きせず、保存失敗として通知します。

### 既存設定の正規化

旧設定の移入は、[起動時の回復](#起動時の回復)の対象でなく正本がないときだけ行います。既存・移入のいずれも、最初の設定値取得前に同じ冪等な正規化を行います。

| 対象 | 現行の扱い |
| --- | --- |
| スコアとプレイログの取得元 | 旧 `UseBeatorajaScoreDb` のみが保存されていれば、ONを `ScoreSource` の `Beatoraja`、OFFを `Lr2` へ移す。両方があれば新しい設定を優先し、旧キーを取り除く。どちらもない環境ではLR2が既定。 |
| 再生パネルの開閉に含まれたプレイヤー面の指定 | `PlayerPanelState` から `BMS_PLAYER` と旧 `MOVIE_PLAYER` のビット（列挙子名と数値のどちらでも）を取り除き、小型表示や未知のビットは保持する。拡大時の表示 `PlayerPanelExpandedView` へは移さず、項目がなければ既定の `BMS_PLAYER` を使う。保存値はどちらも `BeMusicSeeker.Models` の列挙子名または数値の文字列で、型の完全名を含まない。[再生パネルの保存状態](../ui/playback-panel.md#保存状態と有効な表示) |
| 廃止済みのブラウザー設定、一覧列設定、uBMplay・BMIIDXView2015・LR2による一覧再生の設定キー | 既知の不要キーを削除する。内蔵のマスター音量 `uBMplayVolume` は現行の設定として保つ。 |
| 古い既定URL | 移入時に、対応する現行既定値へ置き換える。独自設定は対象外とする。 |
| LR2ルートが未設定の旧設定 | 設定XMLとsong DBの配置およびLR2本体を確認できる場合だけ補う。 |
| 対象となる旧版の言語設定 | 対応するOS文化圏を使い、非対応の場合は英語を使う。 |

正規化の保存に失敗しても元ファイルを保全します。通常起動のバージョン記録で過去の移行をやり直しません。カスタムフォルダの再出力は、過去の版ではなく現在の出力欠落や内容変更で判断します。

[通信設定](settings.md#通信設定)の整数項目は表の下限・上限を含めて保存・復元します。`BmsSearchRequestIntervalMilliseconds` は0も有効で、他は正の整数です。ファイル・キーの欠損、範囲外・整数以外の保存値は項目ごとに既定値で読み込みます。他の項目と未知のキーを保ち、起動失敗やファイル全体の初期化にはしません。

`TempDirectoryPath` は一時フォルダ（管理ルートの親）の絶対パスを文字列で保存し、キー欠損時と未指定は空文字列（既定の場所）です。ほかの文字列設定と同じ保存・復元を使い、保存の層は値を加工しません。前後の空白は設定画面の確定と起動時の確定が除きます。保存値の検査は設定画面が行い、読込みでは検査しません。使えない値は起動時に既定の場所へ退避します（[一時フォルダの設定](../core/managed-temp-files.md#一時フォルダの設定)）。`AutoCleanTempDirectory` は真偽値で、キー欠損時はオンです。

`BmsCollectionSources` は収集元の識別子（`GingerRush`、`Konmai`、`Urls`、`BmsSearch`、`Lr2Ir`）を優先順にカンマで区切り、無効な値に `-` を付けます。キー欠損時の値は `GingerRush,-Konmai,Urls,BmsSearch,Lr2Ir` です。キーがある場合は認識できる最初の指定を収集元ごとに採用し、指定のない収集元を無効のまま初期の相対順で末尾に補います。空値や全無効の指定は、全ての収集元を無効として読み込みます。

`AudioCandidateOrder` は音源ファイルを試す順を、`Written`（譜面に書かれた名前）、`Ogg`、`Wav`、`Flac`、`Mp3` のカンマ区切りで保存します。キー欠損時の値は `Written,Ogg,Wav,Flac,Mp3` です。五つを一度ずつ含まない値は、一部だけを採用せず全体を既定の順序として使い、読込みでは保存値を書き換えません。

### 保存失敗と実行中の設定

[通常項目の非同期保存](#通常項目の非同期保存)では採用した値を保持します。保存成功が確定条件の局所操作では直前の確定値を保持し、編集欄で入力を修正して再操作できます。

LR2の設定XMLと `user.config` の[部分的な保存](settings.md#部分的な保存)では、成功分を巻き戻さず、実行中の公開値は旧値に保ちます。再確定では修正した最新の入力を両媒体へ保存し、未知のキー・XML要素、管理登録、無関係な最新の確定値を保持します。閉鎖・再表示では再読込みや再保存をせず、次回起動時に保存済みの値を読みます。[出力先の公開](settings.md#保存の受付と処理選択)には必要な表ヘッダーのDB保存も先に終えます。

BMTの出力先が物理的に変わる場合は、新しい出力先のファイルと管理情報を準備し、`user.config` の保存成功で採用します。

- 準備・設定保存の失敗時は旧出力先を維持します。新しい出力先の部分生成物の完全な撤去は保証しません。
- 採用後のURL切替・旧出力先の整理の失敗時は新しい出力先を維持し、部分失敗を通知します。次の操作は古い要求や成功段階を引き継がず、[BMTのURL同期](../playlist/bmt-export.md#table-url同期)に従い最新の入力を使います。

再生位置の変更はメモリー上に保持し、停止、次曲、プレイヤー変更のたびに保存しません。局所項目保存には混ぜず、画面外の保存で変更済み項目として渡します。設定を閉じても実行中に得た再生位置を取り消しません。正常終了では最終位置を取得してから一回保存します。保存失敗は診断・通知しつつ終了を進め、強制終了時の最終位置の永続化は保証しません。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 通常項目の保存間隔、書込み中の再変更、差分保存と失敗からの回復 | [`DeferredSettingsWriter`](../../../BeMusicSeeker/Properties/DeferredSettingsWriter.cs)、[`Settings`](../../../BeMusicSeeker/Properties/Settings.cs)、[`PortableSettingsProvider`](../../../BeMusicSeeker/Properties/PortableSettingsProvider.cs) | [`DeferredSettingsWriterTests`](../../../tests/BeMusicSeeker.Core.Tests/Settings/DeferredSettingsWriterTests.cs) は制御時計で1秒・5秒を検証し、書込みを保留して先行の成否と最新の変更の保持を区別する。失敗後は時間の経過だけでは再試行せず、新しい変更や書込み中の変更を起点に、失敗した差分も含めて自動保存することを確認する。実ファイルで無関係な最新の値・未知キー、失敗時の保全と再試行後の復元を確認する。 |
| 一時フォルダと自動整理の保存値の既定と往復 | [`Settings`](../../../BeMusicSeeker/Properties/Settings.cs)（`TempDirectoryPath`、`AutoCleanTempDirectory`） | `PortableSettingsPersistenceTests.MissingFileAndIndividualKeyUseDefaults` が欠損時の空文字列と自動整理のオン、保存の往復の確認が空白と日本語を含むパスと自動整理のオフの復元を確認する。 |
| 通信設定の既定・範囲外の既定化・保存と操作値への写像 | [`Settings`](../../../BeMusicSeeker/Properties/Settings.cs)（`IntegerRange`、通信設定の各項目） | `PortableSettingsPersistenceTests.MissingFileAndIndividualKeyUseDefaults` は欠損時の既定、`NetworkSettingsInvalidFileValuesUseDefaultsAndBoundariesAreKept` は不正値の既定化と下限・上限・未知キーの保持、`NetworkSettingsRoundTripAndMapToOperationValues` は保存・新しい読取り口とファイル上限（long）・配布ページの解析上限のバイト数およびTimeSpanへの写像、同時取得数と照会間隔のスナップショットへの写像と作成後の不変 |
| 手動URL取り込み並列数・ホスト別同時取得数・BMS SEARCH 照会間隔の型付き取得 | `Settings.PlaylistUrlImportConcurrency`、`Settings.UrlDownloadHostConcurrency`、`Settings.BmsSearchRequestIntervalMilliseconds` | `PortableSettingsPersistenceTests.IntegerSettingTypedReadNormalizesOnlyOutOfRangeValues` は設定のインデクサーに直接入れた整数の範囲外を既定値にし、範囲の両端（照会間隔の0を含む）を保持することを確認する。 |
| 自動収集元の優先順・全無効の保存と破損した値の読込み | [`BmsCollectionSource`](../../../BeMusicSeeker/Models/Settings/BmsCollectionSource.cs)、[`PlaylistUrlAcquisitionOptionsSnapshot`](../../../BeMusicSeeker/Models/Playlist/PlaylistUrlAcquisitionOptionsSnapshot.cs) | `PortableSettingsPersistenceTests.CollectionSettingsRoundTripPreservesDisabledOrderAndOperationSnapshot` と `InvalidOrPartialCollectionSettingDoesNotEnableUnspecifiedSources` は無効行の順序・全無効の保持、保存値の一部欠損・破損での読込み、操作開始時の収集順と並列数の固定 |
| 確認済み登録の差分保存・同所導入先・通知 | `BmsRootRegistrationStore.SaveRootChanges`、`Lr2RootChange` | `BmsRootRegistrationTests.RootSpellingChange_PreservesOtherRegistrationsAndPublishesAfterAllMedia` が両modeの登録・三種管理基点・関連/無関係導入先、XML/Settingsの部分失敗、未知属性保持と通知失敗を実媒体で確認する。`RootSpellingChange_DoesNotReAddReplacedSavedRootOrPublishUnrelatedPlacement` が保存済みB/公開Aの分離を確認する。`SettingsDialogBehaviorTests.FileDiffRootSpelling_PublishesConfirmedSettingsAndKeepsNextOutputPlacement` が標準compositionの既定provider・実file diff・次の再出力/差分、確定表示と候補・score取得世代/履歴の保持を確認する。`Lr2ConfigOwnerTests.CaseOnlyRootChange_ReplacesInPlaceAndPublishesOnlyItsDelta` が元順序と限定公開を確認する。 |
| 音源ファイルの照合順の既定・往復と不正値の既定化 | [`AudioCandidateOrder`](../../../BeMusicSeeker/Ribbit/BMS/AudioCandidateOrder.cs)、[`Settings`](../../../BeMusicSeeker/Properties/Settings.cs) | `PortableSettingsPersistenceTests.MissingFileAndIndividualKeyUseDefaults` が欠損時の既定、[`AudioCandidateOrderTests`](../../../tests/BeMusicSeeker.Core.Tests/Playback/AudioCandidateOrderTests.cs) が値の往復と、欠落・重複・未知の名前を含む値の既定化を確認する。 |
| 未設定LR2へのモード選択の限定保存 | [モード選択](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.Confirmation.cs)、[終了受付](../../../BeMusicSeeker/ViewModels/MainWindow/ShellShutdownWorkflowOwner.cs) | `SettingsDialogBehaviorTests.OperationModeWithoutActiveProfile_PreservesRawPathsAndAllowsExplicitSaveAfterFailure` が未設定・不正な生パス保持、実保存失敗と明示再操作、未知キー・別wrapperの無関係確定値を確認する。`MainWindowViewHostTests.MainWindowOperationModeRestart*` が実Close・プレイヤーの回収・後継起動を、既存の `PortableSettingsPersistenceTests` がprovider自体の限定公開を分担する。 |
| 確定BMS登録の共通保存・限定公開 | [`BmsRootRegistrationStore`](../../../BeMusicSeeker/Models/Settings/BmsRootRegistrationStore.cs) | `BmsRootRegistrationTests` が実config/XMLの片側失敗・最新/同値明示保存・未知XML・roots-only保存を、`SettingsDialogBehaviorTests.Lr2BmsConfirmation_PartialSaveCloseKeepsPublishedInputsUntilExplicitSave` が候補・通常Close/reopen・必要差分終端を分担する。 |
| サウンドセットディレクトリの保存・追従・通知 | `BmsRootRegistrationStore` の `AddSoundSetDirectories`、`RemoveSoundSetDirectory`、`RelocateSoundSetDirectories`、`SaveRootChanges` | `PortableSettingsPersistenceTests.SoundSetDirectoriesRoundTripIncludingMissingFolders` が欠損キーと往復、`BmsRootRegistrationTests` の `SoundSetDirectories_RelocateFollowsOrderedChangesOnce`、`SoundSetDirectories_SaveFailureKeepsPublishedAndSavedValues`、`SoundSetDirectories_ConcurrentUpdatesAreNotLostAndNotificationRunsOutsideGate` が連続する追従・保存失敗・並行更新、`RootSpellingChange_PreservesOtherRegistrationsAndPublishesAfterAllMedia` が表記訂正を確認する。 |
| 既存内容の保全と実際のI/O失敗 | [`PortableSettingsProvider`](../../../BeMusicSeeker/Properties/PortableSettingsProvider.cs) | [`PortableSettingsPersistenceTests`](../../../tests/BeMusicSeeker.Core.Tests/Settings/PortableSettingsPersistenceTests.cs) |
| 型付きdouble・floatの地域非依存な保存精度 | `PortableSettingsProvider`、[`Settings`](../../../BeMusicSeeker/Properties/Settings.cs) | `PortableSettingsPersistenceTests.SaveRoundTripsThroughFreshGeneratedSettingsAndPreservesUnknownKeys` は異文化で実保存後、新しいproviderからdouble・floatのbit一致、既存の有効値・未知キーと一時ファイル回収を確認する。 |
| 共通整数と管理名の地域非依存 | `LR2Config`、`PortableSettingsStartupFile`、`TempDirectoryPublisher` | `LR2ConfigTests.EnsureDatabaseAutoReloadManualOnly_ChangesExistingAutoReloadMode` は異文化の実XML整数・手動専用保存・新しい文書の読戻し、`PortableSettingsPersistenceTests.StartupCorruptionWarnsWithPreservedBackupBeforeCreatingDefaultsAndNeverImportsLegacy` はGregorian保全名と原文・警告順、`TempDirectoryPublisherTests.GetCreatesManagedDirectory` はsession名と実ディレクトリの所有・回収を確認する。 |
| 音源充足率2設定（自動新規インストール・導入先の自動設定）の既定99・範囲外を丸めない保存と操作snapshotへの写像 | [`Settings`](../../../BeMusicSeeker/Properties/Settings.cs)（`AutoNewInstallMinAudioHealth`、`InstallDestinationAutoApplyMinAudioHealth`） | `PortableSettingsPersistenceTests.AudioThresholdRoundTripsWithoutNormalizingInvalidValues` は両キーで、欠損時の99と90・97・100・89・101の保存・再読込み・操作snapshotを確認し、他方の閾値が変わらないことを確認する。 |
| 自動推定後導入のキー欠損と有効・無効の保存 | [`Settings`](../../../BeMusicSeeker/Properties/Settings.cs)、`PortableSettingsProvider` | `PortableSettingsPersistenceTests.MissingFileAndIndividualKeyUseDefaults` は新規と旧設定の欠損時OFF、`SaveRoundTripsThroughFreshGeneratedSettingsAndPreservesUnknownKeys` はON/OFFを新providerで読み戻すことを確認する。 |
| 起動時の致命的失敗・警告・回復 | [`ApplicationSettingsLifecycle`](../../../BeMusicSeeker/Models/Settings/ApplicationSettingsLifecycle.cs) | [`ApplicationSettingsLifecycleTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Settings/ApplicationSettingsLifecycleTests.cs) |
| 列設定のXML互換（クラス名・プロパティ名・列挙名・入れ子の構造を保ち、保存済みの幅・表示位置・表示状態を既定値へ戻さない） | [`Settings`](../../../BeMusicSeeker/Properties/Settings.cs)、[`CustomTableColumnSettings`](../../../BeMusicSeeker/Models/Settings/CustomTableColumnSettings.cs)、[`PlaylistSummaryColumnSettings`](../../../BeMusicSeeker/Models/Settings/PlaylistSummaryColumnSettings.cs) | [`CustomTableColumnSettingsTests`](../../../tests/BeMusicSeeker.Core.Tests/CustomTable/CustomTableColumnSettingsTests.cs) が、列設定の型を `BeMusicSeeker.ViewModels` に置いていた版が保存した実XMLの固定入力（[`saved-column-settings.user.config`](../../../tests/BeMusicSeeker.Core.Tests/CustomTable/TestData/saved-column-settings.user.config)）を読んで利用者の値を保ち、保存し直した要素名・列挙名・`serializeAs` が同じことを確認する。固定入力は保存形式を意図して変え移行仕様を定めた場合も旧形式の入力として残す。 |
| 成績・履歴の取得元の移行と既定値 | [ポータブル設定の正規化](../../../BeMusicSeeker/Properties/PortableSettingsProvider.cs) | `PortableSettingsMigrationTests.ScoreSourceMigration_LoadsLegacyAndPrefersCurrentSelection` が旧ON・OFFと新値の優先を、`ScoreSourceMigration_NewSettingsDefaultToLr2` が新規環境のLR2を確認する。 |
| 旧設定の移入と正規化 | [`LegacyUserConfigMigrator`](../../../BeMusicSeeker/Properties/LegacyUserConfigMigrator.cs) | [`PortableSettingsMigrationTests`](../../../tests/BeMusicSeeker.Core.Tests/Settings/PortableSettingsMigrationTests.cs)、[`PlayerPanelStateSettingsCompatibilityTests`](../../../tests/BeMusicSeeker.Windows.Tests/Playback/PlayerPanelStateSettingsCompatibilityTests.cs) |
| LR2 XMLの一回保存・後の確定登録の保全 | [局所出力確定](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.Confirmation.cs)、[`Lr2ConfigOwner.SaveRoots`](../../../BeMusicSeeker/Models/LR2/Lr2ConfigOwner.cs) の `forceSave`、[`PlaylistCustomFolderOutputMaintenanceOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistCustomFolderOutputMaintenanceOwner.cs)、[表プロパティ保存](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistPropertySaveService.cs)、[集約編集](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistSummaryBulkEdit.cs)、[表削除](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistRemovalWorkflowOwner.cs) | [`SettingDialogOutputConfirmationTests.OutputConfirmation_LatestSelectionResavesBothMediaAfterPartialFailure`](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingDialogOutputConfirmationTests.cs) は部分保存後の最新入力と同値明示保存を実媒体で確認する。表操作の保存・出力は [`BmsPlaylistMigrationAndRegistrationTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistMigrationAndRegistrationTests.cs) / [`BmsPlaylistMigrationAndRegistrationTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistMigrationAndRegistrationTests.cs)、[`PlaylistWorkspaceActionWorkflowTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs) / [`PlaylistWorkspaceActionWorkflowTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs)、[`PlaylistSummaryBulkEditTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistSummaryBulkEditTests.cs) / [`PlaylistSummaryBulkEditTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistSummaryBulkEditTests.cs) が分担する。 |
| BMT準備後の設定採用・採用前後の実保存失敗 | [設定の局所確定](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.Confirmation.cs)、[`PlaylistBmtOutputOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistBmtOutputOwner.cs) | `SettingDialogEditCompletionTests.BmtSettingsAdoption_PreservesAdoptedMediaAndAllowsCurrentNextInput`（Windows）が実ファイル/manifest準備失敗、user.config置換失敗、採用後のURL/整理失敗をfresh readerと媒体で区別する。 |
| 保存時の画面と値の保持 | [`SettingsDialogViewModel`](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.cs) | [`SettingsDialogBehaviorTests`](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingsDialogBehaviorTests.cs) |
| 通常配置でのポータブル設定の読込みと終了時の保持 | [`PortableSettingsProvider`](../../../BeMusicSeeker/Properties/PortableSettingsProvider.cs)、[`ApplicationSettingsLifecycle`](../../../BeMusicSeeker/Models/Settings/ApplicationSettingsLifecycle.cs) | [`NormalStartupDesktopTests`](../../../tests/BeMusicSeeker.Desktop.E2E.Tests/Startup/NormalStartupDesktopTests.cs)（SC-16）が、事前に置いた `config/user.config` の言語・テーマ・BMS登録を配布物の通常起動で読み、正常終了後も値と未知キーを保持することを確認する。 |

## 関連資料

[設定の編集と反映](settings.md)、[終了処理](shutdown.md)を参照します。
