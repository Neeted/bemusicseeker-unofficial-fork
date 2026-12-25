# Everythingの検索をC#の直接IPCへ移し、SDKとブリッジを撤去する

## 目的と判断の範囲

起動・再読込み・導入後の走査、LR2関連のグループ列挙、WAV/OGG重複探索から、Everything専用のネイティブ依存をすべて取り除く。Everything 1.5 x64 は引き続き任意の外部アプリとして使う。製品の検索開始から利用可能な逆引き完成までの時間、データの完全性、保守する処理の少なさを重視する。移行先と変換規則の根拠は[設計判断](../decisions/everything-direct-ipc.md)にある。

- 資源名はUTF-8のまま一時保持する。索引、譜面参照、管理側走査、健康度、配置推定は正規化済みの譜面相対キーに対し .NET の `ToUpperInvariant()` を使う。実パスの同一性、パス表記、原記述、Windows上のファイル名を変えない。
- **移行に伴う既存健康度の再評価は不要。** 該当した実名は利用者確認で文字化け由来。既存評価を無効化・一括再計算せず、移行フラグ、DB更新、評価バージョン変更、旧キーの併用、文字化けの自動修正を加えない。通常の走査で索引を構築し、通常の新規評価・再評価だけが新しい索引を使う。欠落誤判定が実際に発生したとの前提は置かない。
- 既存のFast走査は引き続き必要。製品内に旧SDKやブリッジを選ぶスイッチ、二重走査による常時照合、UTF-16保持案、汎用SDKの再実装、将来用の永続キャッシュは残さない。動画・音声・SQLite・7-Zip等のネイティブ部品は対象外。
- 送信・公開・版更新・タグ付け、過去のリリースノートの書換え、利用者の実データや本番DBの変更は対象外。

## 着手と引継ぎ

1. `git status --short`、現在のHEAD・ブランチ、ルート・[テスト](../../tests/AGENTS.md)・[スクリプト](../../scripts/AGENTS.md)の指針を確認する。参照時点は `542053123`。以降の変更を確認し、ここに書いた名前を理由に既に削除された仕組みを戻さない。
2. [エージェント運用](../spec/development/agent-workflow.md)、[テスト設計](../spec/development/test-authoring.md)、[検証](../spec/development/testing.md)、[性能](../spec/core/performance-and-scale.md)、[例外](../spec/core/exception-handling.md)を読む。大規模索引の処理方式、削除判断の入力、接続寿命、既存の検証の置換に関わる**重大変更**として扱う。各実装単位で独立した判定基準、引継ぎ点検、局所検証、整形後の凍結・予備レビュー・最終レビューを運用に従い実施する。軽微な文書変更として一括処理しない。
3. 置換前に以下を検索して実装・テスト・台帳の対応を控える。すべての利用元と旧テストの保証に、移行先か、旧ABI専用で廃止する理由を割り当てる。テストの期待値は現行コードから機械的に作らない。

```powershell
git grep -n -i -E 'EverythingNative|EverythingBridge|Everything3|EBridge_|everything_bridge|Everything SDK'
git grep -n -i -E 'NativeBridge|BridgeRawBuffer|NativeCanonical|native_canonical|IsBridgeContractFailure|native_bridge|sdkReadMs|packReverseBuildMs'
git grep -n -i -E 'native-query|NativeQueryVerification|everything-native-path-identity|BMS_EVERYTHING|build-path-identity-fixture'
git ls-files native
```

## 実装順と分担

以下は作業の依存順。導入途中に使われない製品機能だけを残すコミットを作らない。新しいIPCと最初の利用先を一緒に接続し、各コミットでビルドと標準検証が成立するようにする。

| 単位 | 主な所有範囲 | 着手条件・終了条件 |
| --- | --- | --- |
| 1. キー生成と索引の入力 | `Models/Resources/ChartResourceKeyHash.cs`、`Models/Utils/LibraryResourceIndex.cs`、`Models/BmsLibraryInternal/Resources/` | 既存の呼出元を保ちながら共通化。管理側の意味と索引の不変性をテストで固定する。 |
| 2. IPCとグループ列挙 | `Models/Utils/Scanning/` の接続・検索式・応答読取り、`EverythingRootFileEnumerator`、LR2の列挙 | 検索式・失敗・寿命を先に確定。ファイル・ディレクトリ・0件照会を新経路に切替え、旧グループ経路を削除する。 |
| 3. 固定走査 | `EverythingFileScanner`、資源集約、索引構築、走査の反映・診断 | 1・2の合格後。固定走査と追加ディレクトリ取得を新経路に揃え、所有・逆引き・空保護を確認する。 |
| 4. 重複探索 | `WavOggCollisionFinder`、`BMSLibrary.AudioDuplicates.cs` | 2の合格後。集約の意味を管理側と共通化し、全パス保持を避ける。 |
| 5. 共通配線・撤去 | 構成、旧型、専用テスト基盤、配布・更新・資料 | 2～4の利用先が揃い、旧試験の必要な保証が移った後。最後の旧呼出元の切替えと撤去は必要なら同一単位にする。 |
| 6. 統合受入 | 全体責任者 | 実製品を通る比較、配布物・更新経路、残存参照、最終検証と文書移管を完了する。 |

1と2の独立部分、2完了後の3と4は並行可能。並列時は[ワークツリーと役割分担](../spec/development/agent-workflow.md#並列作業)に従う。共通の検索API、`EverythingNative.cs` からの削除、`BMSLibrary.cs`、プロジェクトファイル、共通テスト補助は一人の責任者が統合する。担当間の依存や重複編集が大きければ順次進める。旧DLLを必要とする過渡期間に、同じ要求を新旧の両方で実行しない。

## 1. リソースキーと索引の契約

- [キー生成](../../BeMusicSeeker/Models/Resources/ChartResourceKeyHash.cs)、`ChartResourcePathNormalizer`、`ChartDirectoryScanBuilder`、`ChartResourceSnapshot`、`ChartResourcePlacement`、`ResourceSurfaceMaterializer`、`BmsLibraryMaintenanceService` を追う。検索用のキーは譜面ディレクトリからの相対パス。親の `foo.png` はそのまま、末尾の `a.b.ogg` は `a.b`。区切り、空・空白、ドット、対応拡張子、0ハッシュの既存規則を一か所に揃える。正規化前の参照と確定済みキーを混同しない。
- 大量処理では `ReadOnlySpan<char>` 等で一時文字列を避ける。大文字化したUTF-16のバイト列に対する既存のxxHash32（seed 0）と同じ値を保証する。`System.IO.Hashing.XxHash32.HashToUInt32` は製品の既存計算との一致を確認して使う。大文字化に失敗したら元文字列で代用しない。短い場合のスタック領域を制限し、長い場合は作業単位で再利用する。ハッシュアルゴリズム自体は変更しない。
- `LibraryResourceIndex.CreateFromNativeCanonicalArrays` と `DirectoryResourceLookupCache.CreateFromNativeCanonicalArrays` の入力は、ディレクトリ順に対応するソート済み重複なしの6配列、3逆引き辞書。生成元に依存しない名称と所有権契約に直す。`Source`、`native_canonical` 等の比較・ログ・試験を同時に追う。`ResourceReverseLookupMap` の基底と候補配列は受渡し後変更禁止。更新は既存の世代分岐・差替えに任せる。
- 独立例として、親と子の双方に譜面を置き、子配下の資源について親の相対キー、子の相対キー、自己所有は子だけ、逆引き候補、孤立資源の除外を明記する。`ǋ`（U+01CB）と `Ǌ`（U+01CA）、親ディレクトリ中の同文字、補助文字、拡張子別名、複数ピリオドを含める。マッチした参照の健康度・推定まで通し、異なる親は誤って一致させない。保存済み健康度に対する専用移行をテスト要件にしない。

## 2. IPCとグループ列挙

### 検索と接続の境界

- [現行の検索式と取得窓口](../../BeMusicSeeker/Models/Utils/Scanning/EverythingNative.cs)から `BuildFilesQuery`、`BuildAllFilesQuery`、`BuildDirectoriesQuery` と除外条件を取り出す。ファイルは末尾区切りあり、フォルダはなし。ドライブルート、UNC、空白・引用符、複数ルート、除外部分木、拡張子列を固定する。`sibling:` を使わない。[検索範囲の判断](../decisions/everything-query-boundary.md)を参照。
- `Models/Utils/Scanning/` 内で、接続先選択とハンドルの所有、検索要求の符号化と応答読取り、用途別の集約を分ける。呼出元には検索式と必要な属性を渡す入口を持たせる。IPCのバイト列を直接読める境界を設け、試験は同じ読取り処理に決定的なストリームを渡す。汎用のプロパティAPIや結果全件配列は作らない。受信領域のスライスは次の読取り前に消費し、保持する値だけをコピーする。
- **接続順は無名、次に `1.5a`。各インスタンスで現プロセスのセッション付き名を優先し、存在しない場合だけ従来名へ進む。** ローカルの `\\.\PIPE\` 以下で、`Everything IPC Session <id>` → `Everything IPC` → `Everything IPC Session <id> (1.5a)` → `Everything IPC (1.5a)`。他セッションの探索、固定ID、リモート接続は加えない。複数の索引がある場合に従来と結果が変わり得るので、同じ走査の並列検索と追加照会で接続先を混在させない。最初に開いた接続も検索に使い、選択は走査を越えて保存しない。
- 存在しない場合（`ERROR_FILE_NOT_FOUND`）と、使用中・拒否・切断を区別する。単に `Connect(timeout)` の期限切れを不存在と見なさない。必要なら接続部分だけ `CreateFileW`、`WaitNamedPipeW` と `SafePipeHandle` を使い、読書きは所有権を明確にしたパイプストリームに渡す。使用中は同名で期限付き待機し、現行の起動直後の不在再試行（最大20周、周回間100ms）と混同しない。使用中の待機は上限30秒を目安に、期限を再試行ごとに延長しない。独自の全件検索時間制限を足さない。接続後の失敗は当該要求の失敗として扱い、別索引へ問い合わせ直さない。
- 接続・バッファ・ワーカーは走査内で所有する。非同期I/Oなら実際の完了までバッファを再利用しない。既存の終了・取消経路で実行中の読書きを終端できることを確認し、全開始済み処理を回収してから破棄する。UIスレッド、モデルロック、DBトランザクション内から同期的に待たない。失敗や取消時にも結果の遅延反映、未観測例外、二重解放を残さない。

### 送受信の実装と単体検証

| 対象 | 実装の要点 | 独立に与える入力と期待結果 |
| --- | --- | --- |
| 要求 | リトルエンディアンの32ビットのコマンドと本文バイト数。検索は7。検索フラグ、UTF-8バイト長と検索式、offset 0・全件のcount、ソート数、要求属性数とID・フラグを送る。64ビット指定は `0x4000`。 | 非ASCII・長い検索式を既知バイト列と比較。文字数とバイト数を区別。応答側の実装で期待値を作らない。 |
| 属性 | フルパス240、必要時は更新日時5。既存の属性解決と対応版の応答を確認し、要求順・実際のID・型・形式フラグで解釈する。グループ・衝突の旧取得は親と名前が別なのでフルパスとの等価性を試す。 | ファイルだけ、ディレクトリだけ、日時なし・あり、FILETIMEの0・無効値・上限、必須属性不足、順序違い。無効日時は現行の `ConvertFileTimeUtc` 相当、属性の欠落や途中切断を日時なしで救済しない。 |
| 長さ | 0～254は値を直接読み、255からは `FF` と残りの16ビット、65,790からは `FF FF FF` と残りの32ビット。後続が全ビット1なら次の幅に進む規則を64ビットまで送受信で揃える。整数演算を検査し、宣言長だけで巨大配列を確保しない。 | 0、254、255、65,789、65,790、上位幅、切れた長さ、加算・乗算のオーバーフロー。実装可能な容量を超えた場合は部分成功にしない。 |
| フレーム | 応答ヘッダーのコード100は継続、200が最終。ヘッダーのサイズは本文のみ。ストリームの短い読取りとフレーム境界を別々に処理する。 | 1バイト刻み、空の継続・最終、ヘッダー・整数・文字途中の分割、エラー応答、終端なし、余剰本文。最終フレームを消費したらサーバーの切断を待たない。 |
| 件数 | 返されたフラグで32/64ビット幅、任意の合計サイズ、ファイル数・フォルダ数、viewport、ソート、プロパティ、項目種別を読む。全件要求に対応した件数、項目数、最終応答の一致を確認する。 | 正常0件、フォルダだけの応答、offset異常、件数不足・超過、後半の破損を区別。先に取得した行を外部へ確定しない。 |
| 文字列 | UTF-8の文字途中での分割を扱う。長いパス、補助文字、単独サロゲート等は既存の取得・書込み元と実際の応答を照合する。無条件の置換文字化や厳格化による拒否を避ける。 | 同じ親名の連続・再出現、長短交互、非BMP、区切り、空の必須名。既存の有効入力を拒否し得る場合は、影響を示して判断を仰ぐ。 |

### グループ列挙と失敗の選択

- [EverythingRootFileEnumerator](../../BeMusicSeeker/Models/Utils/Scanning/EverythingRootFileEnumerator.cs) からグループ名ごとに直接収集する。ABI用の数値ID・ハッシュ・予約IDを廃止する。`PathsByGroup`、`EntriesByGroup`、更新日時、ヒット数、グループ別時間、`TotalFileCount` を従来の比較規則で返す。`__all__` がある場合と複数グループの重複を区別する。全グループ成功後だけ公開する。
- 空要求と検索成功0件を区別する。グループ全体が空でルートがある場合の `TryProbeRootVisibility` は、対象ルートをまとめて一度フォルダ照会し、1件以上見えれば空を採用、見えなければ問い合わせ失敗。ルート別の追加走査を導入しない。LR2の `.lr2folder` なし、アプリ管理ディレクトリ除外、`folderinfo.txt`、プレイリスト経由、追加ディレクトリの更新日時を試す。
- `RootFileEnumerationService`、`ChartFileScannerResultBuilder`、`Lr2FolderDirectoryEnumerationService`、`Lr2FolderFileDiscoveryService`、`Lr2FolderInfoCandidateEnumerationService`、`Lr2SongDbSyncInputBuilder`、`Lr2SongDbSyncInputSurfaceHelper`、`Lr2SynchronizationPorts`、`BMSLibrary.Lr2SynchronizationOwner`、`BMSPlaylist` の依存と経路判定を追う。テスト等で列挙役が注入されている場合は実IPCへ出ない。既存の除外条件と列挙範囲を保つ。
- 応答を完全に取得できない場合は既存の問い合わせ失敗として部分結果を破棄し、呼出元の通常失敗時だけFastを一回使う。成功0件を失敗に変換しない。Fastも不完全なら両原因を残し、削除・保存に進まない。内部の不変条件違反や取消を通常失敗として握り潰さない。旧DLL欠落・export・ABI不一致専用の分岐は原因ごと廃止し、IPCの失敗へ名称だけ移さない。

## 3. 固定走査の取得・集約・反映

[起動仕様](../spec/runtime/startup.md)、[長いパスとファイル入出力](../spec/core/path-length-and-io.md)、[データと索引](../spec/core/data-and-indexes.md)を同時に確認する。

1. [EverythingFileScanner.Scan](../../BeMusicSeeker/Models/Utils/Scanning/EverythingFileScanner.cs) のルート事前確認、正規化、拡張子選択、空要求を維持する。譜面・音声・画像・動画を別接続で並列に検索し、`includeTextSurface` のときだけテキストを加える。`includeDirectorySurface` は別のディレクトリ列挙であり、失敗時も含めて一つの走査として判定する。
2. 譜面とテキストは実際のフルパスと更新日時を保持し、既存の `ChartFileEntriesByPath`、`ChartFilePaths`、`ChartDirectories`、`AddDirectTextFileEntries` とディレクトリ情報を満たす。パスの大小文字やルート表記、重複排除、登録ルートの表記補正を変更しない。
3. 資源はUTF-8バイト列で末尾区切りを見つける。親は必要時に復号してディレクトリ別に集約し、直前の親と一致する場合は再利用する。入力の整列を仮定しない。末尾名の最後の拡張子を除き、所有者決定までUTF-8のまま保持する。1,024バイト程度のブロックを追加し、長い1項目は必要長で収める。受信領域の再利用と保持期間を分離する。名前の境界は長さか、埋込みNULを許さない契約を確認した区切りで示す。全件のフルパスや名前ごとの文字列を作らない。
4. 譜面ディレクトリ確定後に資源の親から祖先へたどり、対象の譜面ディレクトリと相対接頭辞を一度求める。自己所有は最寄りの譜面ディレクトリ、祖先を含む所有は該当する全階層。所有者なしの資源は検索件数には含め、索引から除く。ドライブルート・UNCの根、親子の区切り、名前の先頭だけが一致する兄弟を試す。
5. 種別・所有者単位に作業を分け、名前を必要時に復号して共通のキーを計算する。件数から容量を見積もり、各配列をソート・重複除去する。全件が自己所有と分かるときは一時リストを重複させず、同一の確定配列を共有する。書込み中のリストは共有しない。入力規模を固定上限にしない。
6. 逆引きは祖先を含む所有の3配列から作る。`((ulong)hash << 32) | (uint)directoryIndex` を上位8ビットで計数し、累積個数から一つの配列の256区間へ分配する。区間内で並列ソートし、同じキーの連続範囲を確定する。候補1件なら同じディレクトリの不変配列を共有し、複数件なら必要数だけ確保する。空種別に大規模な領域を確保しない。16ビットに限定しない。候補順が推定結果へ及ぼす影響も調べ、必要な順序は集合比較と別に確認する。
7. 索引は `LibraryResourceIndex` へ直接渡し、`ChartScanResult` に同じ資源辞書を再構築しない。全体で並列度を管理する。8論理CPUの目安は所有割当最大7、逆引きは音声5・画像1・動画1。CPUの少ない環境や小規模入力でも固定並列数を強制しない。初回参照まで逆引き構築を先送りしない。
8. `LibraryFileScanPipelineOwner.ExecuteChartScanWithManagedFallback`、`BmsLibraryInitializationService`、`BMSLibrary` で、実際の `ScanSource`、`Success`、`IsComplete`、走査上限、Fastへの切替理由・通知の世代を保つ。正常な空DBの初回、既存登録がある全体0件の保護、一部が索引外の通常削除、両経路失敗を分ける。追加ディレクトリ照会の失敗を部分成功にしない。テストの隔離DBで確認する。
9. `EBridge_ScanSourceRoots` は公開シンボルと実際の製品利用を区別する。利用元がなければ再実装しない。導入先推定の `BoundedSourceSurfaceEnumerator` とルートごとの項目上限を無制限のIPC照会に置き換えない。

## 4. WAV/OGG重複探索

- [重複音源の仕様](../spec/library/audio-duplicates.md)と [WavOggCollisionFinder](../../BeMusicSeeker/Models/Utils/Scanning/WavOggCollisionFinder.cs) を読む。`wav;ogg` のみ一回照会し、同じディレクトリと拡張子を除いた名前の組を集計する。リソースハッシュの衝突や拡張子別名で同一視しない。
- `WavOggCollisionAggregator` と規則を共有する。ディレクトリと名前は大文字小文字を無視し、結果はWAV側の表記でディレクトリ・名前の序数順。ディレクトリ単位で名前を保持して集計し、全音声のフルパスのリストやフルパス相当の辞書キーを作らない。順不同、複数ピリオド、空の幹、同一側の重複、大小文字、ドライブルート、MP3/FLACのみ、別の親の同名を確認する。
- 成功0組を採用する。失敗時の一回の代替、両方失敗の診断、注入された列挙役の優先、`SearchAudioDuplicateFolders` の割当・結果の失効と再利用を維持する。探索要求から結果公開までを測り、固定走査の数値で代用しない。変換・削除など後続のファイル操作は変更しない。

## 5. 旧経路・配布依存の撤去

### 製品と診断

- `BMSLibrary` と `BMSPlaylist` からの構築、LR2と起動処理への引渡し、終了処理を追い、`EverythingNative`、静的DLLレジストリ、呼出しリース、finalizer、P/Invoke、構造体・offset復号、解放・shutdown、DLLパス解決を削除する。単なる転送用の互換型を作らない。既存の `ApplicationPathSnapshot` は他の用途を維持する。
- `RootFileEnumerationService.IsBridgeContractFailure`、`LibraryFileScanPipelineOwner.IsNativeBridgeContractFailure`、`WavOggCollisionFinder.SelectResult` の旧資産向け判定と理由文字列を除く。`ChartScanExecutionResult`、初期化結果、起動・導入推定のスナップショット、`ChartFileScannerResultBuilder`、性能ログ、検証補助で旧名称・旧メトリクスを消す。`NativeBridgeUsed` などの診断値に業務判断を依存させない。
- 代わりに経路、ヒット数、接続・検索受信と集約、所有判定、逆引き、索引完成、失敗段階を既存のログ窓口に出す。未計測と0件を分け、廃止したパック時間等に別の値を流用しない。並列時間は加算しない。ログの個人情報を増やさない。既存の利用者通知を優先し、新規文言が必要な場合だけリソースと6言語を同時更新する。

### テストの置換

| 現行の確認箇所 | 残す保証と移行先 |
| --- | --- |
| `native/EverythingBridge/tests/EverythingBridgeQueryTests.cpp`、`PinnedSdkResult.h` | 先に条件表を確認。パス完全性、長短交互・補助文字、失敗後の部分非公開、ディレクトリ表記、所有・逆引き・仕事量、衝突名をCoreの決定的入力へ移す。SDK容量照会やポインターのバイト配置自体は退役。 |
| `EverythingNativeRuntimeTests`、`EverythingNativePathIdentityTests` | DLLの機械種別・ハッシュ・export・fixture制御は退役。製品の受信から健康度・推定までの接続、通常の親子・絶対ドライブルートを実データ非依存で再現する。OSのパイプ接続は固有名のローカル試験サーバー等でWindows側に分ける。 |
| `RootFileEnumerationTests`、`WavOggCollisionFinderTests`、`LibraryFileScanPipelineOwnerTests`、LR2・起動・プレイリスト・導入の試験 | 失敗時の回数、成功0件、可視性照会、上限、除外、通知、DB非反映を保つ。専用DLLなしを装うテストは明示した接続不能や列挙結果の注入へ替え、開発PCの実索引を使わない。 |
| `DirectoryResourceLookupCacheTests`、`ChartDirectoryScanBuilderTests`、健康度・推定・世代分岐の試験 | 空・単一・複数所有、共有候補の一方だけを差替え、元世代の不変性、上位8ビットの境界、65,535/65,536/65,537ディレクトリ、1並列と複数並列を検証。単純な独立辞書から期待値を作る。 |
| `tests/BeMusicSeeker.TestSupport/Verification/` と各module | `NativeQueryVerification.cs`、`VerificationRunner` の `native-query` とfixture生成、`VerificationPlan` の専用suite・環境変数・対象件数を整理。`VerificationRunnerTests`、`VerificationPlanTests`、`RepositoryFormatterTests`、`tests/Fixtures/ProcessFixture/Program.cs` の専用分岐も追う。他のプロセス制御・外部試験は残す。 |

### ビルド、配布、更新、文書

1. `BeMusicSeeker/BeMusicSeeker.csproj` の2つの `None`、`VerifyEverythingNativeAssets`、`CopyPublishedNativeAssets` の2つのコピーと不要な作成先だけを消す。7-Zipや他の必須部品を残す。`scripts/portable-package-layout.ps1` の `Get-PortableMainAppRequiredFiles` から2本を外す。名称に `Sdk` が入る別の必須ランタイム群を削除しない。
2. `tests/BeMusicSeeker.TestSupport/Verification/DistributionArtifact.cs` の固定ハッシュと `DistributionArtifactTests`、`ManagedDependencyOutputPolicyTests`、`ReleaseScriptVersionSourceTests` の必須ファイル・擬似配布物・テスト前提を変更する。検査対象を丸ごと削らず、他部品の欠落、ハッシュ違い、CPU種別違いを引き続き検出する。
3. `native/Everything3_x64.dll`、`native/EverythingBridge_x64.dll`、`native/EverythingBridge/` の追跡対象一式（C++、プロジェクト、ビルド・試験スクリプト、テスト、README）を削除する。`.claude/settings.json` の該当スクリプト限定の許可だけを取り除き、許可範囲を広げない。`native/` 全体を削除しない。
4. `ThirdPartyNotices.txt` と `ThirdPartyNotices.ja.txt` の該当2項目、`third_party/licenses/16-Everything3-MIT.txt` と参照を整理する。通信形式に従う独自実装とし、第三者ソースを製品に転載しない。残るコードに表示義務のある部分がないことを確認してから不要な表記を消す。他部品のライセンス番号を一括変更しない。
5. [ポータブル更新](../spec/integration/portable-update.md)に従い、新規build・publish・配布ZIPと `update-managed-files.txt` に旧2本や不要なライセンスが混入しないことを確認。以前の出力がある状態も試し、古いDLLが残っても製品がロードしないことを確認する。`UpdaterPackageSyncTests` は旧一覧にだけある管理ファイルの退役、巻き戻しと復元、一覧なしの管理外保護を検証する。更新ツールの通常の旧新一覧差分を使い、名前指定の利用者ファイル削除や空ディレクトリ一括整理を足さない。
6. `devdocs/setup.md`、`spec/core/{architecture,data-and-indexes,path-length-and-io}.md`、`spec/runtime/startup.md`、`spec/library/{audio-duplicates,install-estimation}.md`、`spec/development/test-runtime.md`、`tools/BeMusicSeeker.Verify/README.md`、CompatibilityのREADME、`docs/log-level-info-guide.md` と生成HTMLを実装に合わせる。現行仕様から旧検証・旧資産への導線を消す。設計判断から移行中表現と削除先リンクを取り除き、選択理由は自立した記述にする。利用者向け文書は[編集方針](../README.md#利用者向け文書の編集方針)に従う。

## 6. 統合受入と完了条件

### 正しさ

- 接続候補を決定的に制御し、セッション付きのみ、従来名のみ、両方で異なる応答、`1.5a` のみ、全不在、ビジー、拒否、接続後の切断を確認する。選択先・試行回数・他の索引へ切り替わらないこと・資源回収を観測する。プロセスのセッション番号を固定しない。
- 固定走査5検索で、譜面・音声・画像・動画・テキストのパスを重複数込みで照合し、譜面・テキストは更新日時も照合する。必要なら測定外の検証専用入力を使う。取得と索引を別に検査し、所有者なしの資源を取りこぼさない。全体の0件、テキストなし、`folderinfo.txt` あり、追加ディレクトリあり、グループ・衝突探索を別途試す。
- 最終結果は譜面パス、譜面・テキストの日時付き項目、譜面ディレクトリ、テキストのあるディレクトリ、folderinfoのパスの6項目、3カテゴリ×所有2種類、3逆引きの合計15項目。正規順の件数と内容で比べる。逆引きは受渡し済みの実辞書を読む。候補配列の値と必要な順序は別に見る。
- 変換差は実名から対象・所有者を独立に特定し、変更前の所属、変更先の既存所属と重複を確認してから、期待値のコピーだけを置き換える。画像名 `ǋ` の代表では画像の祖先を含む所有・自己所有・逆引きだけが変わる。全画像や該当ディレクトリを除外しない。対象データが変わった場合は新旧とも再取得する。他の差、受信・検証失敗、比較中の索引変更を合格にしない。
- テスト用のDBとファイルで、部分失敗時の非反映、空保護、正常な差分反映、既存の健康度に移行起因の書込みがないことを確認する。従来のDBを実機で変更して試さない。

### 性能と配布

- Release / win-x64、同じ端末・ランタイム・セッション・索引・ルート・検索式・並列度で、変更前と**製品の新しい入口**を交互に各4回以上、初回とウォーム時を区別して比較する。プロセス起動、転送、結果照合は区間外。開始から逆引きと実際の索引が使えるまでを計測し、クリーンアップを後回しにしない。中央値・範囲、件数、段階別実時間、CPU、管理割当、GC停止・世代別回数、照合前のピークワーキングセットを残す。並行区間を合算しない。通常の自動検証に実Everything・固定端末の秒数を必須化しない。
- 約21万譜面・約3万ディレクトリ・約800万逆引きキーを想定する。主判定は完了時間。著しいばらつきや退行は、検索先、索引変動、並列度、名前の重複保持、辞書の再構築、GCを切り分けて再確認する。小規模、重複探索、ディレクトリ列挙、起動全体の応答性を固定走査だけから推定しない。実機は[検証方針](../spec/development/testing.md#検証方針)と利用者が許可した範囲で行い、確認できなかった条件を明示する。
- 反復時は対象moduleの局所MTP、コミット・統合時は `dotnet run --project tools/BeMusicSeeker.Verify -- verify`。配布に関わる単位ではWindowsのクリーンなbuild・publish、ローカルの配布物生成と内容検査、更新シナリオの該当試験を追加する。`full` は[実行範囲の選択](../spec/development/testing.md#実行範囲の選択)に従う。公開・送信は実施しない。
- 開始時の検索を再実行し、現行製品、ビルド、標準・追加検証、配布物、運用・開発資料から旧実装への依存が消えたことを確認する。現行資料・手順はクリーンなチェックアウトと明示した通常の開発環境だけで完結させる。歴史的な公開記録と他部品を誤って削らない。残った一致は用途ごとに説明できること。Everything専用DLLが一切ないクリーンな環境で製品とテストが成立することを確認する。
- 各単位で日本語XMLドキュメント、仕様・テストの対応、参照、UTF-8・LF、`git diff --check` を確認する。完了した契約は正本へ反映し、残作業がなくなったら本計画と[計画一覧](README.md)の行を削除する。未完了なら残った判断、具体的な再開地点と検証の不足だけを残す。
