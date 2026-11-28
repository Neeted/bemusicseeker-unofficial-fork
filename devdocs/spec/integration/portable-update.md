# ポータブル自動更新

## 目的と適用範囲

ZIP配布のポータブル運用を維持したまま、更新確認・検証・別プロセスによる適用・失敗回復を行う契約を定めます。配布物の作成と公開は[リリース手順](../development/release.md)を参照します。

## 用語

[共通用語集](../glossary.md)を参照します。コードの識別子は原表記を使います。

## 仕様

### 更新情報

更新情報の正本は次の `update.json` です。取得失敗、時間切れ、JSON不正、版の不一致、資産の検証失敗を、別形式の更新情報へ切り替えて隠しません。

JSON解析と整数トークンの範囲外変換だけを `UpdateManifestValidationException` へ変換し、元のJSON例外・`OverflowException` を、取得・検証の管理主体が診断に使えるよう保持します。内部故障・資源不足をマニフェスト不正へ包装しません。版、HTTP URL、資産のハッシュ・サイズは常に検証し、形式と更新ツールプロトコルの版は記載された場合に検証します。

`minimumUpdaterVersion` と更新要求・監視要求のPIDは、既存の整数文法をInvariantで解析します。protocolの標準出力・ready内容、PIDの引数・marker、更新情報URLの時刻整数も地域に依存しない整数表現を使います。protocol値、PIDの正数条件、既存7組の引数の値、既存オプションの失敗条件は変えません（新しい `--restart-arguments-json` の拒否条件は[引数と境界](#引数と境界)に従います）。引数はアプリ側が `ArgumentList` で1つずつ渡すため、コマンドライン上の引用の形ではなく、更新ツールが受け取る引数の値で契約します。

```text
https://raw.githubusercontent.com/Neeted/bemusicseeker-unofficial-fork/main/update.json
```

同じ `main` のルートにある `version.txt` は、v2.1.0.0より前のアプリが更新通知に使う互換資源として `2.1.6.0` に固定します。現行アプリは読み取らず、リリース時にも生成・更新しません。`update.json` の代替や現行版の正本には使いません。

アプリが必須とするのは、更新の判断と取得に使う値だけです。

| フィールド | 契約 |
| --- | --- |
| `version` | 必須。更新先の版。 |
| `releasePageUrl` | 必須。GitHub Releaseのページ。 |
| `assets` | 必須。1件以上。配信側が推奨する順に並べ、アプリは並べ替えずに先頭を初期選択する。 |
| `schemaVersion` / `packageFormatVersion` | 任意。省略時は1とみなし、記載された場合だけ1以外を拒否する。`Int32`範囲外は原因を保持する変換失敗とする。 |
| `minimumUpdaterVersion` | 任意。更新ツールのプロトコル版で、記載された場合だけ対応版1を超える値を拒否する。 |

各資産は `fileName`、`url`、`sha256`、`sizeBytes`、`includesChartInfoMetadata` を必須とします。`sizeBytes` は正の`Int64`を受理し、`long.MaxValue` も有効です。`Int64`範囲外だけを型付き変換失敗とし、非正数の意味検証を維持します。新たな入力上限は設けません。画面の名前と説明は、資産の中身を表す `includesChartInfoMetadata` から多言語リソースを選びます。

#### v3.1.0.0以前のアプリとの互換

v3.1.0.0以前のアプリは、`releaseTag`（`v{version}`）・`schemaVersion`・`packageFormatVersion`・`minimumUpdaterVersion` と、各資産の `kind`・`label` を必須とし、`kind=app` の資産がない更新情報や、`app`・`app-with-metadata` 以外の `kind` を拒否します。配信側はこれらを出力し続けます。現行アプリはこれらを読まないか、上の任意項目として扱います。

旧版の `kind` は画面の名前と説明だけを決め、取得・検証・更新ツールの起動には使いません。更新ツールは、ZIPに `chart-info-metadata.7z` があるかどうかでメタデータを扱います。そのため配信側は `kind` を中身ではなく並び順の目印として付け、先頭の資産を `app`、2件目を `app-with-metadata` とします。メタデータ同梱版だけを配信する版では、同梱版の1件に `kind=app` を付けます。旧版はこれを「本体のみ」と表示しますが、同梱版として正しく更新します。

`--update-manifest-url=` で検証用URLを指定できます。ローカル検証は `scripts/prepare-local-update-test.ps1 -StartServer` を使い、`dist/` にある通常版・同梱版から更新情報を作ってHTTP配信します。`-MetadataBundleOnly` を付けると、正式配信の同名指定と同じく同梱版だけを載せます。

起動するアプリは、配布ZIPを未使用の検証用ディレクトリへ展開した `BeMusicSeeker.exe` を使います。同じディレクトリに `BeMusicSeeker.Updater.exe` が必要です。スクリプトは展開・起動のコマンド例を表示し、アプリの起動や配布構成の生成は行いません。`-OutputDir` には空白を含むパスも指定でき、Pythonの作業ディレクトリを配信先にしてHTTP配信します。停止時は、起動時と同じ `-OutputDir` を指定して `-StopServer` を実行します。

### 取得と適用の受付

起動時に非同期で更新を確認し、現在より新しい版があればダイアログを表示します。資産は更新情報の順に並べ、先頭を初期選択とします。適用ボタンは、選択できるパッケージが1件以上あれば、起動時の初期化の進行中でも有効です。適用操作ではリリースページも開き、開けたらダイアログは選択結果を返して閉じます。開けなかった場合は閉じず、取得も始めません。

選択したZIPは `update_work/downloads/` へ取得し、サイズとSHA-256の両方を検証します。実行中のアプリは自分のファイルを置き換えません。配布物に含まれる単一ファイルの `BeMusicSeeker.Updater.exe` を `update_work/current/` へコピーして起動します。

#### ZIPの転送

応答ヘッダーの受信後、本文を完成名に `.download` を付けた一時ファイルへ逐次書き込みます。全文をメモリへ溜めず、受信量とSHA-256を同じ読取りで計算してファイルを読み直しません。受信量が資産の `SizeBytes` を超えた時点で失敗にし、それ以上読み取りません。EOFでサイズとハッシュの両方が一致した場合だけ完成名へ移します。

- 転送全体の時間制限は設けません。応答ヘッダーの受信までと、本文の各読取りに、通信設定に依存しない固定30秒の期限を適用します。本文を受信するたびに期限を更新し、ディスク書込みの時間は含めません。受信が続く限り、累計時間では打ち切りません。期限切れは取消以外の失敗です。
- 呼出し側の取消は、ヘッダー待ち・本文読取り・ファイル書込みへ伝わり、`OperationCanceledException` で終わります。通常の失敗へ変換しません。
- 途中切断・期限切れ・取消・書込み失敗・サイズ不一致・ハッシュ不一致・HTTPエラーのすべてで、本文のストリームを閉じてから自分が作った `.download` を消し、完成名のファイルを残しません。保留中の実I/Oが終わってからTaskが完了し、回収の失敗で元の失敗・取消を置き換えません。同名の完成ファイルが転送前から存在する場合、開始時には消さず、成功時は置き換え、失敗・取消時は触りません。
- 受信済み量と合計（資産の `SizeBytes`）を進捗として通知できます。通知は受信量と経過時間でまとめ、読取り回数に比例しません。返したTaskの完了後には通知しません。
- 不正なファイル名は、HTTP要求と `update_work` 配下のディレクトリ作成のどちらよりも前に `UpdateManifestValidationException` で拒否します。

#### 取得の開始と初期化との合流

ダイアログが選択結果を返した直後に、起動時の初期化の完了を待たず、ZIPの取得を始めます。押下前には取得しません。更新ツールの起動を確定するまでの判断は、`StartupUpdateWorkflowOwner` が管理主体のlock内で一度だけ行います。

- 更新ツールの起動準備と起動は、ZIPのサイズ・SHA-256の検証の成功と、初期化の成功がそろった時点で一度だけ行います。どちらが先でも同じです。初期化の成功は、`ShellActivationWorkflowOwner.StartupCompletion` の結果が `StartupInitializationResult.IsCompletedSuccessfully`（`Outcome` が `Succeeded`、`CompletionPublished` が真、`Failure` が空）であることです。起動完了後の案内ダイアログを閉じた後に確定し、任意の起動後処理の完了は待ちません。
- 初期化が成功以外（失敗・設定要求・終了要求・退出要求・例外・取消・案内の表示失敗を伴う成功・完了未公開）で終わった場合は、自動適用へ進みません。転送中なら取得を取り消してその終わりを待ち、検証済みZIPがあれば破棄します。更新ツールは起動せず、失敗の表示・案内・アプリの終了要求も出しません。初期化の結果と退出の経路は変えず、更新の取消が初期化を止めることもありません。ダイアログの選択の時点ですでに成功以外で終わっていれば、取得を始めません。
- 初期化の完了の待ちは、この実行の取消で解ける待ちで行い、初期化のTask自体の終端は待ちません。取得の終わり、取消付きの待ちの終わり、一時物（`.download` と検証済みZIP）の回収の後にだけ、終端を一度だけ公開します。
- 取得・検証の失敗（通信失敗・期限切れ・サイズ・ハッシュの不一致）は、初期化の完了を待たず直ちに失敗として公開し、失敗の表示を要求して起動しません。初期化結果の待ちは自分の取消で解いてから公開し、その後に初期化が成功以外で終わっても結果を変えません。
- ZIPの取得・検証が成功した後に更新ツールを起動しない全経路（終了・明示取消・初期化の成功以外・起動準備の失敗、および起動後に終了が先着して起動を中止した経路）では、検証済みZIPを終端の公開より前に破棄します。

終端の種類は `StartupUpdateWorkflowOutcome` を使い、新しい種類を設けません。明示取消と、初期化が成功以外で終わったための取消は `Cancelled`、終了の通知による取消は `Closing` です。原因が重なった場合は、管理主体のlock内で最初に記録した原因で決め、その後に別の原因が届いても変えません。

#### 進捗と明示取消

メイン画面の進捗表示に、取得を1行で出します。

- 転送中は、転送開始の時点（最初の進捗通知の前）から、受信済み量と合計（資産の `SizeBytes`）と取消操作を示します。ZIPの検証が先に済んで初期化を待つ間は、「ダウンロード完了・初期化待ち」と取消操作を示します。
- 表示値は、管理主体が注入されたUIへの配送を通して、UIスレッドで変更不能な値として発行します。同期の進捗通知は最新値を保持し、未配送の印でUIへの配送を一件にまとめ、配送先ではその時点の状態から値を作ります。受信量と段階は後戻りせず、段階が変わった後や終端の後の古い通知で行が戻ったり復活したりしません。
- 取消を受け付けた後は、終端まで行を残して取消操作だけを外します。終端の後に行は消えます。更新ツールの起動を確定した後は取消操作を出しません。
- 明示取消は転送中と初期化待ちのどちらでも受け付け、HTTP・ファイルI/O・初期化結果の待ちへ伝えます。回収の後に `Cancelled` を公開し、失敗は表示しません。更新ダイアログは再表示しません（更新確認は起動ごとに一度です）。取消の後に初期化が成功しても起動しません。起動を確定した後の取消は効果がありません。

更新ツールの起動前の通常終了は、更新の取消として扱います（[終了仕様](../runtime/shutdown.md#更新の取得中の通常終了)）。

### 終了前の合意

#### 受付と決定

1. 更新ツールは、要求を解析できた時点で `current/updater-ready.txt` を公開します。
2. アプリはこれを確認してから[終了準備](../runtime/shutdown.md)を実行し、成功した場合だけ `current/updater-decision.txt` に `proceed` を公開します。終了準備の失敗・中断では `cancel` を公開します。
3. 更新ツールは、決定を受け取ってから、親プロセスの終了待ちと適用を開始します。

アプリの寿命は、どの時点で失敗したかで決まります。

| 状況 | アプリ |
| --- | --- |
| 受付の確認前に、更新ツールが終了した・起動に失敗した | 終了せず、更新失敗を通知する。 |
| 更新要求が終了準備を開始した後に失敗した | 更新失敗として扱い、アプリの終了を続ける。 |
| 通常の終了・動作モードの変更が先着していた | 先着した終了を続ける。 |

#### 取消後の更新ツールの終端

`cancel` の公開に成功した場合は、既存の停止期限の中で、更新ツールの正常な終端を待ちます。公開に失敗した場合と期限を超えた場合だけ、既存の強制停止と終端の確認へ進みます。

正常な取消では、更新ツール自身がジャーナルと回復登録を退役させ、更新トランザクションの排他権を保持したまま、所有する監視プロセスを停止して実際の終了を確認します。監視プロセスは親の終了を待つため、親は子の自然な終了を待ちません。アプリ側も、親の終了だけから監視プロセスの終了を推測せず、次回の `current/` への更新ツールの再配置へ接続します。

#### 受付・決定マーカーの公開と読取り

受付・決定マーカーは、完成名と同じディレクトリの一意な一時名へ全内容を書き、`Flush(true)` とクローズの完了後に完成名へ移動して公開します。書込み中は完成名を新たに公開せず、通常の読取り側は完成名の存在を確認した直後に読み取れます。受付は既存の完成名を拒否し、決定は既存の完成名を置換します。内容はUTF-8・改行なしとし、受付はInvariant整数のプロトコル版、決定は既存の `proceed` / `cancel` を維持します。境界・reparse pointの検査と更新ツールの長パス変換は呼出側が担います。

Windowsでは完成名への変更後も、移動用の `DELETE` 権限を持つハンドルが閉じるまで残る区間があります。受付・決定の読取りは `FileShare.Read | FileShare.Delete` とし、この区間でも完成内容を一回の読取りで取得します。書込み共有は許可せず、UTF-8とBOMの検出、前後空白の除去、内容の比較、期限、例外の扱い、決定の消費は維持します。根拠はMicrosoftの[名前変更とハンドル寿命の説明](https://devblogs.microsoft.com/oldnewthing/20211022-00/?p=105822)と[CreateFileWの共有仕様](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew)です。

作成・出力・永続化・クローズ・移動の失敗を成功へ読み替えず、作成できた自分の一時ファイルだけ削除を試みます。他の書込み主体の一時物、旧固定名の `.tmp`、既存完成ファイルを回収しません。一時物の削除にも失敗した場合は元の公開失敗とスタックを保持し、残ったパスと回収失敗を補助診断へ添えることを試みます。強制終了で残った一時物の自動掃除や、読取り失敗の再試行は加えません。失敗記録・ジャーナル・管理ファイル一覧の保存と回復はそれぞれの既存契約に従います。

#### 期限

受付の期限は、更新ツールとのプロセス境界（Gateway）の起動処理が `Process` を返した後、受付を待つ入口で一回だけ設定する10秒です。親の終了待ちの60秒、決定待ちの延長、回復・停止の期限とは独立しており、厳密な10.000秒の精度は保証しません。

- 受付の公開に失敗した場合と、未公開のまま期限が切れた場合は、受付の確認結果を返さず、開始した更新プロセスの終端を確認します。アプリは終了準備を開始せず、更新失敗を通知して存続します。
- 受付の確認結果を得た後に終了準備を受理してから失敗した場合は、[受付と決定](#受付と決定)の終了継続に従います。

アプリが終了準備中で生存している間は、更新ツールは決定待ちを延長し、親の終了待ちの60秒を先に消費しません。再起動したアプリは、動作中の更新ツールが使う `current/` を掃除せず、次回の更新ツールの準備で置き換えます。

#### アプリと更新ツールの合意

図は `updater-ready.txt` の確認後に、更新要求が終了受付を獲得できるかと、その後の合意を示します。受付確認前の起動失敗と、決定ファイルの公開自体が失敗する経路は本文に従います。矢印はプロセス間の通知と処理順です。`Proceed` は適用完了ではなく、親プロセスの終了と組み合わせて上書きを許可する条件です。取消側のアプリ終了可否は、既に終了を受理したかに応じて[終了仕様](../runtime/shutdown.md)に従います。

```mermaid
sequenceDiagram
    participant App as 実行中アプリ
    participant Updater as 更新ツール
    App->>App: ZIPのサイズ・SHA-256の検証と初期化の成功がそろう
    App->>Updater: 待機状態で起動
    Updater-->>App: updater-ready.txt
    App->>App: 終了要求の先着受付を試みる
    alt 更新要求が先着
        App->>App: 終了準備
        alt 終了準備が成功
            App->>Updater: updater-decision.txt：proceed
            App->>App: 共通の終端処理・プロセス終了
            Updater->>Updater: proceed受領と親プロセス終了の両方を確認
            Updater->>Updater: 事前検査・退避・更新適用
        else 終了準備の失敗・中断
            App->>Updater: updater-decision.txt：cancel
            Updater->>Updater: 適用せず終了
        end
    else 終了・モード変更が先着
        App->>Updater: updater-decision.txt：cancel
        Updater->>Updater: 適用せず終了
    end
```

### 引数と境界

プロトコル版は `BeMusicSeeker.Updater.exe --version` で確認できます。

| 引数 | 契約 |
| --- | --- |
| `--app-dir` | アプリのディレクトリ。 |
| `--package` | 同ディレクトリの `update_work/downloads/` 内の検証済みZIP。境界外は拒否する。 |
| `--backup-dir` | 同ディレクトリ直下の `update_backup/` と完全一致すること。 |
| `--ready-file` / `--decision-file` | `update_work/current/updater-ready.txt` / `updater-decision.txt`。境界外は拒否する。 |
| `--pid` | 最大60秒の終了待ちをする親プロセス。 |
| `--restart-exe` | 必須。アプリ内の既存ファイルで、更新ZIPにも同じ相対パスがあり、適用後も存在すること。 |
| `--restart-arguments-json` | 任意。更新を開始したアプリが起動時に捕捉した再起動引数を、文字列だけのJSON配列で1トークンとして渡す。実行ファイルのパスは含めず、動作モード変更の再起動と同じ件数・順序・値（検証起動の絶対manifestパスを含む）にする。未指定は空配列。NUL要素・不正なJSON・配列でない値・文字列でない要素は既存の不正引数と同じく拒否し、ready公開より前に非0で終了してjournal・回復登録・本体変更・再起動を行わない。重複は後の値、値の欠落は拒否で、他のオプションと同じ。 |

更新後の再起動（適用成功後と、`--recover` および内部の `--watch` からの復旧後）は、`--restart-arguments-json` の引数列を再起動先へ `ProcessStartInfo.ArgumentList` でそのまま渡します。再起動先のアプリが受け取る引数は、更新を開始したアプリが起動時に捕捉した引数と完全に一致し、テスト専用の分岐はありません。`UseShellExecute` は維持します。`false` にすると、非昇格の更新ツールが「管理者として実行」設定の本体を起動できずログオン時の復旧が失敗する恐れがあるためです。孤立サロゲートは置換文字（U+FFFD）に変わることがあり、値の保持は保証しません。コマンドライン全体はOSの上限（32,767文字）以内である必要があります。JSONの既定のエスケープでは非ASCII文字が `\uXXXX` の6文字（サロゲートペアは12文字）に膨らむため、非ASCII文字を多く含む引数は上限に早く達します。上限を超えると更新ツールの起動が受付通知の前に `UpdaterLaunchFailureException` で失敗し、目に見える更新失敗になります。

書込み可能な既存のドライブルート配置も受理します。ディレクトリは拡張パス接頭辞を除去して絶対化した後に、ルートを保って末尾区切りを整えます。同じドライブの子ディレクトリを作業場所にしても、`D:\` をドライブ相対の `D:` として解決しません。包含判定・相対パスのURI基点・宛先ディレクトリの親比較も同じ正規化へ揃えます。通常ディレクトリ・長パス・UNCの既存表現、専用領域と再起動先の境界、reparse pointの拒否条件は維持し、保存するパスに拡張パス接頭辞を付加しません。

### 保持するファイル

最上位の `config/`、`data/`、`log/`、`logs/`、`update_backup/`、`update_work/` は保持します。`imported_metadata/` と最上位の `chart-info-metadata.db`、`chart-info-metadata.7z` はアプリ管理対象です。更新時に旧メタデータを整理し、同梱版だけ新しい7zを最上位へ置きます。次回起動の取込み後は `imported_metadata/` へ移します。

配布ZIPの `update-managed-files.txt` が管理ファイルの一覧です。新一覧のファイルで置き換え、新版から消えた管理ファイルを削除します。更新元に一覧がない場合は、新版と同じ相対パスの既存ファイルだけを置換対象とし、利用者の追加ファイルを消さないことを優先します。

管理外のディレクトリは空でも保持します。登録済みの検索ルートや導入先を失わないよう、アプリ配置先全体の空ディレクトリ整理は行いません。旧管理ファイルを削除した後の空の親ディレクトリも、残ることを許容します。

### 適用と巻き戻し

退避先は `update_backup/previous/` の1世代です。退避の入替えや本体変更の前に、既存管理ファイル全体を排他アクセスで確認します。[再試行の期限](#一時的なファイル競合の再試行)を過ぎても確認できないパスが一つでもあれば、本体・退避世代を変更せず、ZIPと利用者データを保持して失敗を記録します。事前確認後の競合や電源断を完全に吸収する保証ではありません。

再起動先の `Process.Start` 成功までは巻き戻せる段階です。適用失敗では、その更新のZIP・展開領域を整理し、退避内容から復元します。復元は本体を先に一括削除せず、隣接する作業領域へ退避内容をコピーしてから置換します。型が変わる項目は隣接領域へ隔離して入れ替えます。利用者の追加ファイルと保持対象は変更しません。通常の適用失敗では、復元が成功した時点で退避とジャーナルを片付けて失敗記録を残し、[更新前のアプリを再起動](#失敗後の旧アプリの再起動)します。

復元にも失敗した場合は再起動・確定を行いません。適用と復元の両原因を記録し、唯一の退避内容、作業領域、ジャーナルを削除しません。障害解消後にジャーナルから、旧版または新版の完全な構成へ収束できる状態を維持します。

再起動先の起動成功が更新の確定点です。ZIP・展開領域の後片付けは再起動前に試み、失敗は警告として次回起動へ引き継ぎます。再起動後に更新ツールが同じ一時領域を並行して掃除しません。

ZIPと展開先の一時物の回収は、それぞれ独立して試み、一方の削除失敗で他方を放棄しません。これは一時物に限る扱いであり、復元用の退避・ジャーナル・回復登録の退役順序は変えません。

- 再起動の直後は、属性の取得でZIPと展開先がなくなったことを確認した場合だけ、退避・ジャーナル・回復登録を既存の順序で退役させます。親プロセスの終了の監視も、同じ条件に従います。
- ジャーナルが `Restarting` でも、再起動したプロセスのPID、または既存の実行ファイルの一致で起動を証明できれば、先に `Committed` を保存します。
- 一時物が残っている、型が異なる、読み取れない場合は、確定済みのジャーナル・退避・回復登録を保持し、後日の回復処理が一時物から整理します。
- 削除の原因と対象のパスを診断しますが、標準エラー出力や原因の文字列化の失敗を、更新・再起動・実際の復元の成否へ加えません。終了コードと、失敗記録の保存の試行も、診断の成否から独立させます。

#### 更新の確定点と復元

図は通常の更新適用で、本体変更の有無と復元が必要になる境界を示します。矢印は次の段階へ進む条件です。ライブラリ変更の補償とは別契約であり、ここでは再起動先の `Process.Start` 成功が更新確定点です。中断後のジャーナル回復は次節に従います。

```mermaid
flowchart TB
    Preflight["管理ファイル全体の排他アクセスを事前確認"] -->|成功| Backup["退避を作成"]
    Preflight -->|失敗| Untouched["本体・退避世代・ZIPを保持して失敗：旧アプリを再起動"]
    Backup -->|本体変更開始前に失敗| BeforeMutation["本体は変更せず失敗：旧アプリを再起動"]
    Backup -->|準備完了| Apply["本体適用"]
    Apply -->|適用成功| Cleanup["再起動前の後片付け（失敗は警告）"]
    Apply -->|本体変更後に失敗| Restore["退避から復元を試みる"]
    Cleanup --> Restart["再起動先のProcess.Start"]
    Restart -->|失敗| Restore
    Restart -->|成功| Committed["更新確定：以後は巻戻さない"]
    Restore -->|成功| Old["旧構成を保持し失敗記録：旧アプリを再起動"]
    Restore -->|失敗| Keep["両原因・唯一の退避・作業領域・ジャーナルを保持"]
```

再起動前の後片付けだけの失敗は警告として引き継ぎ、適用失敗とは区別します。旧アプリを再起動する条件と起動しない場合は[失敗後の旧アプリの再起動](#失敗後の旧アプリの再起動)に従います。

#### 一時的なファイル競合の再試行

ウイルス対策や索引作成は、書込み直後のファイルやプロセス終了直後の実行ファイルを短時間だけ開くことがあります。更新ツールは、この種の一時的な保持による失敗を、待機して同じ操作をやり直すことで吸収します。再試行は成否が変わる場合にだけ結果へ影響し、失敗の意味・巻き戻し・失敗記録の契約は変えません。

対象は、更新ツールがアプリ配置先・`update_work/`・`update_backup/` に対して行う次の操作です。適用・退避・ジャーナルの保存・失敗記録の保存・復元・回復・後片付けのどの段階でも同じです。

- ファイルの移動・置換・削除と、書込み用のオープン（コピー先の作成を含む）。
- ディレクトリの移動・削除。
- 事前確認で行う、管理ファイルの排他アクセスの確認。

再試行する失敗は、次のWin32エラーに限ります。これ以外の失敗は、待たずに従来どおり失敗させます。

| エラー | 対象の操作 |
| --- | --- |
| 共有違反（32）、ロック違反（33）、アクセス拒否（5） | 上記のすべて。アクセス拒否は、削除保留中のファイルや走査中のファイルでも返るため含める。 |
| ディレクトリが空でない（145） | ディレクトリの削除。 |
| 置換先を削除できない（1175）、置換元を移動できない（1176） | ファイルの置換。 |

期限と待機は次のとおりです。

- 一回の操作は、最初の失敗から10秒まで再試行します。待機は50ミリ秒から始めて倍に伸ばし、500ミリ秒を上限とします。
- 事前確認は、管理ファイル全体で一つの期限を共有し、事前確認の中で最初に起きた失敗から30秒まで再試行します。ファイルごとに期限を取り直しません。
- 期限を過ぎたら、最後の失敗をそのまま送出し、再試行がない場合と同じ失敗・巻き戻しへ進みます。
- 期限と待機は更新ツールの固定値で、コマンドライン引数や環境変数では変えません。

ファイルの置換をやり直すときは、置換先の有無を確認し直します。置換元を移動できない失敗（1176）では、置換先がなくなり置換元が元の名前で残るため、やり直しは移動として行います。

次は対象外で、従来どおり一回で判定します。

- 受付・決定マーカー、ジャーナル、失敗記録、管理ファイル一覧、ZIPの読取り。
- 受付マーカーの公開（[既存の公開契約](#受付決定マーカーの公開と読取り)に従います）。
- 更新トランザクションの排他権の取得（保持者の終了を待つ既存の待機に従います）。
- アプリ側の処理（更新ツールの `current/` へのコピー、起動時の一時物回収）。

#### 失敗後の旧アプリの再起動

更新ツールが親アプリの終了を確認した後に更新が失敗し、本体が更新前の構成であると確定できた場合、更新ツールは更新前のアプリを再起動します。利用者には、更新を適用した結果としてアプリが元の版で戻り、失敗が通知されます。親アプリの終了を確認する前の失敗（決定の受領前後の失敗、取消）は対象外です。

対象は次の二つです。

- 事前確認の失敗など、本体を変更する前の失敗。
- 適用の失敗、または再起動先の起動の失敗の後に、復元が成功した場合。

再起動は、失敗記録の保存を試み、その失敗の段階に応じた片付けを終えた後に行います。片付けの範囲は再起動の有無で変わりません。本体を変更する前の事前確認の失敗では、ジャーナルと展開領域を片付け、ZIPと既存の退避世代を保持します。退避の入替えを始めた後の失敗では、ZIP・展開領域・今回の退避・ジャーナルを片付けます。再起動先は更新要求の `--restart-exe`、引数は更新成功時と同じ再起動引数です。失敗記録を保存できなかった場合も再起動します。再起動したアプリは、[失敗記録](#失敗記録と回復要求)を通知し、その起動では更新確認を行いません。

次の場合、更新ツールは旧アプリを起動しません。

| 状況 | 扱い |
| --- | --- |
| 復元に失敗した | 従来どおり再起動せず、退避・作業領域・ジャーナル・回復要求を保持する。 |
| 親アプリが60秒の終了待ちの間に終了しなかった | アプリが生存しているため起動しない。 |
| 再起動先と同じ実行ファイルのプロセスがすでに動いている | 二重に起動しない。回復経路と同じく、プロセスの実行ファイルの正規化した完全パスが再起動先と一致することで判定する。 |
| 片付けに失敗してジャーナルが残った | 更新ツール自身は起動しない。ジャーナルは、本体変更後の復元済みでは `rolled-back`、本体変更前では `prepared` または `backing-up` のまま残る。`rolled-back` は復元の完了を片付けの前に保存済みなので、監視プロセスが既存の[回復経路](#失敗記録と回復要求)で復元を繰り返さず、旧アプリを起動してから片付ける。本体変更前の段階は、監視プロセスが先に片付けを済ませてから旧アプリを起動する。本体変更前の段階で保持が続いて片付けが失敗する間は、監視プロセスも起動せずに回復登録を残し、次の回復で再試行する。 |

旧アプリの起動に失敗した場合は診断へ残し、再試行しません。更新の失敗記録、終了コード、片付け済みの状態は変えません。

### 起動時の一時物回収と同期ロック

新版アプリの起動直後は、ジャーナルの退役後も更新ツールまたは監視プロセスが `update_work/update-transaction.lock` を排他保持している場合があります。このファイルは一時物ではなく、ハンドルを閉じても削除せず、次の更新・回復で `OpenOrCreate` により同じパスを再利用する同期用ファイルです。起動時の回収では、保持中・解放済みにかかわらず削除対象から除外します。ロックの解放待ちや再試行は行いません。

起動時は既存の未完了トランザクション回復を先に行い、回収できる古いdownloads等を削除します。更新ツールが使う `current`、同期ロック、未確認の失敗記録とその `.tmp` を保持します。同期ロックの保持だけで更新失敗を通知せず、失敗記録があればその本来の内容を通知します。失敗記録を通知した起動では更新確認を行わず、記録を消費した後の起動で確認します。他の一時物の削除失敗では、更新確認を止めて失敗を通知し、例外全体を抑制しません。

### 失敗記録と回復要求

アプリ終了後の適用・復元失敗は `update_work/update-failure.txt` に一時ファイルから不可分に公開します。移動できなければ `.tmp` を同じ失敗記録として残します。次回起動は記録を読み、更新失敗のダイアログが正常終了した後だけ削除します。終了中などで表示を抑止した場合は記録を保持します。

事前確認のジャーナルを作った時点で、次の回復コマンドを利用者単位の `RunOnce` と永続的な `Run` 監視項目へ登録します。

```text
update_work/current/BeMusicSeeker.Updater.exe --recover --app-dir <app-dir>
```

`RunOnce` 名は `!` と再試行世代を含みます。回復開始時に次の世代を登録し、排他の競合、復元失敗、回復自体の中断後も次回ログオンで要求を受け取れるようにします。取消、回復完了、通常の適用失敗での復元成功（退避とジャーナルの片付け後に更新ツールと監視プロセスがジャーナルの不在を確認した時）、または更新確定後に所有する一時物・バックアップ・ジャーナルの退役が完了した時だけ、そのアプリディレクトリのハッシュに対応する登録をすべて解除します。

再起動引数はジャーナルの任意項目 `RestartArguments`（文字列の配列。他の項目と同じ表記）として保存し、`Version` は1のままです。更新ツールは各phaseでジャーナルを書き直しても値を失わず、項目がない旧ジャーナルは空配列として読みます。項目があって値がnull・配列でない・文字列でない要素・NULを含む場合は不正なジャーナルとして失敗記録を残し、回復登録を再設定して再起動しません。`--recover` と内部の `--watch` はともにジャーナルの値で旧アプリを再起動します。

アプリと更新ツールは同じ版の組合せで動きます。アプリは自身の配置の更新ツールを `current/` へコピーして使うため、旧版の更新ツールを新しいアプリで使うのは配置を手で混在させた場合だけです。旧版の更新ツールは未知の `--key value` を読み捨て、ジャーナルの未知項目も無視して `Version` 1を要求するため、旧版は再起動引数なしで動作します。

`--recover` と `--watch` の回復経路は、次のように進みます。

- 復元の完了を `rolled-back` として保存し、旧アプリの起動に成功した後に、退避とジャーナルを整理します。後片付けが中断しても、復元を繰り返しません。
- 起動の成功後に `Restarting` へ記録した正のPIDは、確定の証拠として扱います。PIDのない未確定の区間だけ、実行ファイルの同一性で判定します。

同じアプリが生存している場合の扱いは、ジャーナルの段階で分かれます。

| 段階 | 扱い |
| --- | --- |
| 有効な `prepared` | 更新トランザクションの排他権を取得した後、通常の更新入口・明示的な回復のどちらでも、既存の回復の分岐へ渡す。 |
| `Preflight` の両方の値 | 本体と以前の退避は未変更なので、展開状態とジャーナルを退役させ、稼働中のアプリを重複して起動しない。 |
| `backing-up`・`applying` など変更を始めた後の段階 | 生存中の本体を変更せず、終了コード2と回復要求を残す。回復の開始時に登録した次世代の要求をそのまま保持し、生存による延期だけでは重ねて登録しない。 |

### 配布形態と旧版互換

本体はトリミングしないマネージド単一バンドルとReadyToRun、更新ツールは自己完結型の単一EXEです。本体のネイティブ依存はEXEに隣接配置し、実行時の自己展開や `app.config` の探索先に依存しません。通常のReleaseビルドへ更新ツールを混在させず、配布時にそれぞれの公開プロファイルから組み合わせます。

v2.1.6.0からの更新受入には、[固定成果物の定義](../../acceptance/v216-first-hop/artifact.json)が指定する実ZIP内の更新プログラムを使い、現行実配布ZIPのファイル適用と利用者データの保持を確認します。別版やソース再ビルドへ置き換えません。旧アプリのGUIや更新通知は検査対象にしません。旧更新ツールのファイル適用と、現行版の受付確認・決定ファイルによる更新を区別します。この一時的な配布構成移行の検査、退役条件、現行配布物の起動・移行の受入は[検証手順](../development/testing.md)を正本とします。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 完成名への変更後・移動用ハンドル解放前の読取り | [`Program`](../../../BeMusicSeeker.Updater/Program.cs) の `WaitForLaunchDecision`、[`WindowsUpdaterProcessGateway`](../../../BeMusicSeeker/Models/Update/UpdaterProcessGateway.cs) の `WaitForReady` | [`UpdateMarkerReaderSharingTests`](../../../tests/BeMusicSeeker.Windows.Tests/Update/UpdateMarkerReaderSharingTests.cs) は実際に名前変更へ使ったDELETEハンドルを保持し、旧共有の読取りが共有違反32となる同じ区間で、本番のproceed/cancel判定・決定消費と、通常Gatewayのready receipt・完全bytes・読取りハンドル回収を確認する。このケースが使う限定反射は、既存managed fixtureの `UpdateRequest.Parse` と `WaitForLaunchDecision` に絞る。再試行と失敗後の再起動を扱う別のケースは、再試行を判断する入口・ファイル操作・本番のジャーナル準備・`ApplyUpdate` までを反射で呼び、本番API追加を避ける。通常の狭い本番境界が責務整理で得られた時に退役する。公開処理と実CLIの保証は既存テストが分担する。 |
| ローカル更新検証の配信先・起動案内 | [`prepare-local-update-test.ps1`](../../../scripts/prepare-local-update-test.ps1) の起動例と `StartServer` / `StopServer` | 恒久テストは設けず、python / pyの両経路で空白入り `OutputDir` からHTTPでmanifest・ZIPを取得し、サイズ・SHA-256を照合する実行確認を行う。案内する配布ZIP展開先の本体・Updaterの共存と、同じ `OutputDir` を指定した停止後の待受・所有プロセスの解放を確認する。 |
| 不正JSONの分類と原因保持 | [`UpdateCheckService`](../../../BeMusicSeeker/Models/Update/UpdateCheckService.cs) の `ParseManifest` | [`UpdateCheckServiceTests`](../../../tests/BeMusicSeeker.Core.Tests/Update/UpdateCheckServiceTests.cs) の `ParseManifest_MalformedJsonRetainsValidationCause` は検証失敗への変換と元原因の保持を確認する。有効・無効マニフェストの資産検証は同クラスの既存ケースが分担する。 |
| マニフェスト整数の`Int32`/`Int64`上下範囲外と`BigInteger`、表現可能な非対応版・非正数、最大サイズの維持 | [`UpdateCheckService`](../../../BeMusicSeeker/Models/Update/UpdateCheckService.cs) の `ReadOptionalInt` / `ReadRequiredLong` | [`UpdateCheckServiceTests`](../../../tests/BeMusicSeeker.Core.Tests/Update/UpdateCheckServiceTests.cs) の `ParseManifest_OutOfRangeIntegerRetainsValidationCause`、`ParseManifest_RepresentableIntegerKeepsSemanticValidation`、`ParseManifest_MaximumInt64SizeRemainsAccepted` は実JSON解析から型付き失敗・元原因・既存の意味検証と正の上限受理を確認する。 |
| 更新情報・資産選択・取得検証 | [`UpdateCheckService`](../../../BeMusicSeeker/Models/Update/UpdateCheckService.cs)、[`UpdateDownloadService`](../../../BeMusicSeeker/Models/Update/UpdateDownloadService.cs) | [`UpdateCheckServiceTests`](../../../tests/BeMusicSeeker.Core.Tests/Update/UpdateCheckServiceTests.cs)、[`UpdateDownloadServiceTests`（Coreの判断検査）](../../../tests/BeMusicSeeker.Core.Tests/Update/UpdateDownloadServiceTests.cs)、[`UpdateDownloadServiceTests`（実配布payload）](../../../tests/BeMusicSeeker.Scenarios.Tests/Update/UpdateDownloadServiceTests.cs)、[`UpdateDownloadServiceTests`（reparse専用）](../../../tests/BeMusicSeeker.Compatibility.Tests/Update/UpdateDownloadServiceTests.cs)、[`UpdateAvailableDialogViewModelTests`](../../../tests/BeMusicSeeker.Core.Tests/Update/UpdateAvailableDialogViewModelTests.cs) |
| 取得の開始・初期化との合流・進捗行・明示取消・終了前の取消 | [`StartupUpdateWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupUpdateWorkflowOwner.cs)、[`ShellActivationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/MainWindow/ShellActivationWorkflowOwner.cs)、[`OperationProgressHubViewModel`](../../../BeMusicSeeker/ViewModels/MainWindow/OperationProgressHubViewModel.cs)、[`UpdateAvailableDialogViewModel`](../../../BeMusicSeeker/ViewModels/Update/UpdateAvailableDialogViewModel.cs) | [`UpdateAvailableDialogViewModelTests`](../../../tests/BeMusicSeeker.Core.Tests/Update/UpdateAvailableDialogViewModelTests.cs) は、押せる条件がパッケージの有無だけであることを確認する。[`StartupUpdateWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Startup/StartupUpdateWorkflowOwnerTests.cs) は、実際の管理主体と取消・進捗を受ける取得の代替で、ダイアログの完了の直後だけに取得が始まること、初期化とZIPのどちらが先でも起動準備・起動が一度だけであること、初期化が成功以外の場合・明示取消・終了通知を、転送中と初期化待ちの両段階で、取得の保持中は終端が出ず、解放後に検証済みZIPの削除、`Cancelled` または `Closing` の終端の順で、起動準備・失敗の表示・アプリの終了要求がないこと、取消後の初期化の成功で起動しないこと、起動確定後の取消が効果を持たないこと、終了通知の呼出し元のスレッドで後続処理が走らないこと、取得の失敗が初期化の完了を待たず `Failed` になることを確認する。[`ShellActivationWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/ShellActivationWorkflowOwnerTests.cs) は、実際の接続で成功以外の全種類の結果が起動処理のTaskと起動完了の結果を変えないこと、成功では初期化の処理が戻った後だけ起動準備に進むことを確認する。[`OperationProgressHubViewModelTests`](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/OperationProgressHubViewModelTests.cs) は、手で順に処理する配送で、転送開始直後の行、受信量と段階が戻らないこと、取消受付後に操作だけが外れること、終端後に行がなく復活しないことを確認する。実際の構成と取得サービスでの取消行と回収は [`MainWindowProgressStatusBarWpfTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowProgressStatusBarWpfTests.cs)、終了との接続は [`ShellShutdownWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownWorkflowOwnerTests.cs) が分担する。 |
| 受付確認・終了準備・起動失敗 | [`StartupUpdateWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupUpdateWorkflowOwner.cs) | [`StartupUpdateWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Startup/StartupUpdateWorkflowOwnerTests.cs)、[`UpdaterProcessGatewayTests`（Coreの判断検査）](../../../tests/BeMusicSeeker.Core.Tests/Update/UpdaterProcessGatewayTests.cs)、[`UpdaterProcessGatewayTests`（Windowsの実プロセス検査）](../../../tests/BeMusicSeeker.Windows.Tests/Update/UpdaterProcessGatewayTests.cs) |
| ZIPの逐次転送・固定期限・取消・失敗時の回収 | [`UpdateDownloadService`](../../../BeMusicSeeker/Models/Update/UpdateDownloadService.cs) の `DownloadAndVerifyAsync` | [`UpdateDownloadServiceTransferTests`](../../../tests/BeMusicSeeker.Core.Tests/Update/UpdateDownloadServiceTransferTests.cs) は、実の `HttpClient` 経路・実ファイル・手動時計で、累計300秒超でも受信が続けば成功し書込みの時間を期限へ含めないこと、ヘッダー・本文の30秒期限と呼出し側の取消が各段階へ伝わり保留中の実I/Oの終了までTaskが完了しないこと、短い本文・超過・ハッシュ不一致・途中切断・書込み失敗・HTTP 404で一時ファイルと完成名を残さず本文を閉じること、進捗が受信中に始まり回数がまとまり完了後に増えないこと、不正なファイル名が要求とディレクトリ作成の前に拒否されることを確認する。 |
| 起動時回収・同期ロックの寿命・本来の失敗通知 | [`UpdateDownloadService`](../../../BeMusicSeeker/Models/Update/UpdateDownloadService.cs) の `CleanupPreviousWorkDirectory`、`StartupUpdateWorkflowOwner` | `UpdateDownloadServiceTests.CleanupPreviousWorkDirectoryPreservesActiveUpdaterPayload` はjournal・receiptなしで解放済みlock/currentの元bytes保持とdownloads回収・同じロックパスの再利用を、`CleanupPreviousWorkDirectoryPublishesAndConsumesUpdaterFailureReceipt` は実排他保持中の本来のreceipt通知・lock/current/未確認receipt保持・downloads回収・確認後だけの消費を確認する。`StartupUpdateWorkflowOwnerTests.Start_CleansUpWithHeldTransactionLockAndPublishesNoUpdateTerminal` は実service清掃から実ownerの確認・NoUpdate終端までロック解放前に待ち、確認1回・終端1回・失敗提示なしを確認する。`CleanupFailurePublishesFailureBeforeCheckingForUpdates` は実download削除失敗の原因保持・提示1回・確認なしを分担する。receipt提示成功後の確認・提示失敗/延期/終了中の未確認保持は既存ownerケースが担う。実CLIのready・proceed前不変・適用・実再起動・journal退役は既存のProgram/Gateway検証が担い、標準compositionとactivationへの清掃接続は静的に点検する。これらの分担は単独では連続した流れの検証ではなく、失敗記録の公開から次回起動の通知・閉じた後だけの消費・配信を切り替えた次の更新までの連続した流れは、[`UpdateRestartFailureDesktopTests`](../../../tests/BeMusicSeeker.Desktop.E2E.Tests/Update/UpdateRestartFailureDesktopTests.cs)のSC-15Cが担う。 |
| マーカーの完成後公開・重複と置換・所有一時物の回収 | [`UpdateMarkerPublisher`](../../../BeMusicSeeker/Models/Update/UpdateMarkerPublisher.cs)、更新ツールの `PublishReadyHandshake`、Gatewayの `TryPublishDecision` | [`UpdateMarkerPublisherTests`](../../../tests/BeMusicSeeker.Core.Tests/Update/UpdateMarkerPublisherTests.cs) は実FSでready重複拒否・元bytes保持、decision置換、旧固定一時名・他writerの保護、部分出力失敗の元例外同一性と所有一時物回収、readonlyによる実回収失敗の元例外と残パスを確認する。`UpdaterProcessGatewayTests.WindowsGatewayAcceptsReadyOnlyAfterMarkerPublicationCompletes`（Windowsの日常検証）はproducer保持中の完成名不存在、writer完了前に開始した通常Gatewayのreceipt、完成内容と排他openによるclose済みを分担する。Gateway開始通知だけで保持中の存在検査を観測したとは扱わず、`Flush(true)`・close・Moveの順序はコード点検も併用する。 |
| 未公開の受付期限・失敗後の停止とアプリ寿命 | [`WindowsUpdaterProcessGateway`](../../../BeMusicSeeker/Models/Update/UpdaterProcessGateway.cs)、`StartupUpdateWorkflowOwner`、`ShellShutdownWorkflowOwner` | `UpdaterProcessGatewayTests.WindowsGatewayStopsUpdaterWhenReadyPublicationRemainsIncomplete`（Windowsの日常検証）は未公開のproducerとstdin待ち実fixtureを保持し、1秒へ注入した受付期限での受付失敗・process停止・両pipeと試験所有writerの個別回収を確認する。製品の構築が受付10秒・停止10秒・回復2分の既定値を使うことは、Coreの `UpdaterProcessGatewayTests.ProductGatewayUsesDefaultDeadlines` が確認する。既存のdecision公開失敗2ケースは元原因・停止・既存file保護と失敗temp非残存を分担する。`ShellShutdownWorkflowOwnerTests.StartupUpdatePublishesReadyBeforePreparationAndTerminalBeforeClose` と `AcceptedOperationModeRestartInvalidatesLaterStartupUpdateContinuation`、`StartupUpdateWorkflowOwnerTests.ProcessStartFailureBeforeShutdownPreparationDeletesPackageAndKeepsApplicationOpen` と `ShutdownPreparationFailureRetainsBoundaryForDelayedUiNotification` が受付と終了準備の順序・アプリ寿命を分担する。Programのマーカー内容・実CLI接続・proceed前の非適用・親終了待ちとcancelは `UpdaterPackageSyncTests` の既存ケースが担う。 |
| 配布境界・管理ファイル・巻き戻し | [更新ツール](../../../BeMusicSeeker.Updater) | [`UpdaterDeploymentBoundaryTests`（Coreの判断検査）](../../../tests/BeMusicSeeker.Core.Tests/Update/UpdaterDeploymentBoundaryTests.cs)、[`UpdaterDeploymentBoundaryTests`（実プロセス・配布検査）](../../../tests/BeMusicSeeker.Scenarios.Tests/Update/UpdaterDeploymentBoundaryTests.cs)、[`UpdaterPackageSyncTests`](../../../tests/BeMusicSeeker.Scenarios.Tests/Update/UpdaterPackageSyncTests.cs)。実OSが再起動先を起動できない場合の前版への巻き戻し・前版の自動再起動・回復登録の解除は、実配布を使う[`UpdateRestartFailureDesktopTests`](../../../tests/BeMusicSeeker.Desktop.E2E.Tests/Update/UpdateRestartFailureDesktopTests.cs)のSC-15Cが代表の一つとして確認し、巻き戻しの組合せは前者のケースが担う。 |
| 管理外の空ディレクトリと保存済み検索ルートの保持 | 更新ツールの `ApplyExtractedPackage`、`LibraryDirectoryPreflightService` | `UpdaterPackageSyncTests.UpdaterAppliesDriveRootPackageOnlyAfterProceedFromSameDriveChildDirectory` は実ZIP・manifest・CLI更新後の空Songsと別名の空階層、管理外ファイル・保護領域の保持を確認する。専用設定へ保存したルートを更新後の新しいreaderで読み戻し、実preflightへ渡して利用可能なことを確認する。アプリ全体の起動初期化とは分担し、空ルートの読取り専用検査と欠落時の拒否は [`LibraryDirectoryPreflightTests`](../../../tests/BeMusicSeeker.Core.Tests/Library/LibraryDirectoryPreflightTests.cs) が担う。 |
| ドライブルート配置・同ドライブの子作業場所・長パス・受付と取消・巻き戻しと回復 | [`Program`](../../../BeMusicSeeker.Updater/Program.cs) の `NormalizeDirectoryPath` / `EnsurePathUnderDirectory` / `GetRelativePath` / `CreateDestinationDirectory`、[`WindowsUpdaterProcessGateway`](../../../BeMusicSeeker/Models/Update/UpdaterProcessGateway.cs) | [`UpdaterPackageSyncTests`](../../../tests/BeMusicSeeker.Compatibility.Tests/Update/UpdaterPackageSyncTests.cs) の `UpdaterAppliesDriveRootPackageOnlyAfterProceedFromSameDriveChildDirectory` は非Zの所有ドライブで実CLIのready・proceed前保持・適用・長い管理ファイル・旧管理ファイル削除・保持領域・実再起動を確認し、`WindowsGatewayAcceptsDriveRootReadyReceiptAndCancelsWithoutApplying` は本番がArgumentListで渡す引数から実CLIのready receipt・cancelと全所有プロセスの回収へ接続する。`ApplyUpdate_RollbackRestoresAppManagedMetadataArtifactsAfterFailure` は同rootで本番準備・適用と呼出し単位の起動失敗代替から元例外・旧本体・メタデータ・利用者データ・失敗記録を確認し、`RecoverCommandDoesNotTrustReusedApplicationPidAfterRestart` は同rootの実`--recover`でPID再利用の誤認拒否・旧版復元・実再起動・journal退役を確認する。実CLI成功とmanaged境界の通常巻き戻しを分担し、専用領域外・再起動先・reparse pointの拒否は既存ケースを維持する。UNCは正規化・包含・URI基点の静的確認とし、実共有の更新成功は未確認とする。 |
| 一時物回収・任意診断の分離 | [`Program`](../../../BeMusicSeeker.Updater/Program.cs) の `ApplyUpdate` / `TryCleanupTemporaryUpdateArtifacts` / `WriteDiagnosticBestEffort` | [`UpdaterPackageSyncTests.ApplyUpdate_TemporaryCleanupAndDiagnosticFailurePreserveRestartFailure`](../../../tests/BeMusicSeeker.Scenarios.Tests/Update/UpdaterPackageSyncTests.cs) が再起動前の回収順と元起動失敗・旧版復元を、`ApplyUpdate_PostRestartDiagnosticFailureKeepsCommittedApplication` が実再起動と新版・残留ジャーナルの保持、削除可能なZIPを監視処理が保持して後続の明示回復だけが退役することを確認します。既存の配布プロセス検証と巻戻し二次故障の回復材料保持は継続します。 |
| [一時的なファイル競合の再試行](#一時的なファイル競合の再試行)（対象エラーと操作の対応、待機と10秒・30秒の期限、期限後の元例外の送出、置換のやり直し） | [`UpdaterFileRetry`](../../../BeMusicSeeker.Updater/UpdaterFileRetry.cs)、[`UpdaterFileSystem`](../../../BeMusicSeeker.Updater/UpdaterFileSystem.cs)、`Program` の `PreflightManagedPathsForMutation` / `EnsureManagedFileHasExclusiveAccess` | [`UpdaterTransientFileRetryTests`](../../../tests/BeMusicSeeker.Windows.Tests/Update/UpdaterTransientFileRetryTests.cs)（Windowsの日常検証）は、実ファイル・実ハンドルを使い、時刻と待機だけを呼出し単位の仮想時計へ代替する。エラーコードと操作の全組合せ（データ駆動）、50・100・200・400・500ミリ秒の待機と最初の失敗から10秒での断念・最後の例外の無包装送出、置換先が保持された置換と置換先が消えた状態のやり直し、空でないディレクトリの削除（145）、読取り専用ファイルの削除（5）、事前確認と退避入替えの一時保持からの成功、事前確認の15秒後の解除での成功と、最初に滞留したファイルが25秒後に解け次のファイルが保持され続けるときの、最初の失敗から30秒の共有期限での失敗（本体・退避世代不変、排他確認の失敗と元のWin32原因の記録、旧アプリの再起動）を確認する。置換元を移動できない失敗（1176）は実機で再現できず、1176そのものは未観測である。置換先が消えた状態をやり直しの前に人為的に作り、分岐だけを確認する。実CLIでの事前確認の失敗が30秒以上かかることは [`UpdaterPackageSyncTests.ApplyUpdate_PreflightManagedLockLeavesCanonicalAndPreservedTreesUnchanged`](../../../tests/BeMusicSeeker.Scenarios.Tests/Update/UpdaterPackageSyncTests.cs) が下限だけ確認し、同じケースが旧アプリの再起動後に回復登録が解除済みであること（EnvironmentIntegration）も確認する。復元成功後の解除は、実アプリの SC-15C が終了後に確認する。期限と待機が固定値でコマンドライン引数・環境変数で変わらないこと、アプリ側と対象外の操作を再試行しないことは静的に点検する。 |
| [失敗後の旧アプリの再起動](#失敗後の旧アプリの再起動)（本体変更前の失敗・復元成功での一度の起動、起動しない場合、起動失敗の無影響） | `Program` の `ApplyUpdate` / `TryRestartPreviousApplication` / `TryDiscardPreparedTransactionJournal` | [`UpdaterFailureRestartTests`](../../../tests/BeMusicSeeker.Windows.Tests/Update/UpdaterFailureRestartTests.cs)（Windowsの日常検証）は、同一プロセスの `ApplyUpdate` へ渡した起動の受け口が呼ばれた時点の状態を記録し、事前確認の失敗と、新版の起動失敗・適用の失敗の後の復元成功で、起動情報・失敗記録・片付けが済んでから一度だけ起動すること（回復登録の解除は日常検証では扱わず、Scenarios の事前確認のケースと SC-15C が担う）、失敗記録の保存失敗でも起動すること、復元の失敗と片付けの失敗（ジャーナルが残る）では起動しないこと、旧アプリの起動失敗が例外・失敗記録・片付け済みの状態を変えず再試行しないことを確認する。同じ実行ファイルの生存では起動しないことは `UpdaterPackageSyncTests.ApplyUpdate_FailureDoesNotRestartWhileSameExecutableRuns`（`WindowsProcessProbe` の実プロセス。更新後のZIPに再起動先が含まれず、親の終了確認後・事前確認の前に失敗する入力）、実CLIの起動情報・起動1回・終了コード非0と、片付け失敗後に監視プロセスだけが一度起動すること（起動記録の親が更新ツール本体でないこと）は同クラスの事前確認のケースと `ApplyUpdate_CleanupFailureAfterRollbackIsRecoveredByWatchdogWithSingleRestart` が確認する。実アプリでの再起動と通知は [`UpdateRestartFailureDesktopTests`](../../../tests/BeMusicSeeker.Desktop.E2E.Tests/Update/UpdateRestartFailureDesktopTests.cs) のSC-15Cが担う。親アプリが60秒以内に終了しない場合は静的に点検する。 |
| 再起動引数の引継ぎ（`--restart-arguments-json`、journalの`RestartArguments`、適用後・`--recover`・`--watch`の再起動、不正値の扱い） | [`UpdateDownloadService`](../../../BeMusicSeeker/Models/Update/UpdateDownloadService.cs)、[`WindowsUpdaterProcessGateway`](../../../BeMusicSeeker/Models/Update/UpdaterProcessGateway.cs) の `Prepare` / `RecoverIncompleteTransaction`、[`Program`](../../../BeMusicSeeker.Updater/Program.cs) の `UpdateRequest.Parse` / `CreateRestartStartInfo` / `ValidateTransactionJournal` | Coreの [`UpdateDownloadServiceTests.PrepareUpdaterLaunchCopiesUpdaterAndPublishesTypedRequest`](../../../tests/BeMusicSeeker.Core.Tests/Update/UpdateDownloadServiceTests.cs) は捕捉引数が要求へ件数・順序・値のまま渡ることを、[`UpdaterProcessGatewayTests`](../../../tests/BeMusicSeeker.Core.Tests/Update/UpdaterProcessGatewayTests.cs) の `WindowsGatewayMapsTypedRequestToUpdaterProcessStartInfo` / `WindowsGatewayPassesEmptyRestartArgumentsAsEmptyList` / `WindowsGatewayRecoveryPassesRecoverCommandTokens` は `ArgumentList` の値・JSON1トークン・空配列・復旧起動の引数を確認する。Scenarios/Updateの [`UpdaterPackageSyncTests`](../../../tests/BeMusicSeeker.Scenarios.Tests/Update/UpdaterPackageSyncTests.cs) は、`UpdaterRestartsAppliedApplicationWithRestartArgumentsUnchanged`（難集合の完全一致と、未指定・空配列で引数なし）、`UpdaterRejectsInvalidRestartArgumentsJsonBeforeReadyWithoutMutation`（不正値8件をready前に拒否し無変更）、`RecoverCommandRestartsRestoredApplicationWithJournalRestartArguments`（`--recover`）、`RecoverCommandRejectsInvalidJournalRestartArgumentsWithoutRestarting`（journalの不正値は失敗記録・回復登録の再設定・再起動なし）と、`UpdaterWaitsForProceedDecisionBeforeApplyingOrWaitingForApplicationExit`（Version 1と項目の保持）・`WatchdogRecoversApplyingTransactionAndRestartsPreviousApplication`（項目なしの旧journalと`--watch`で引数なし）が分担する。SC-CurrentUpdateは引き継いだ `--update-manifest-url` の別loopbackで後継が更新確認することを確認する。標準compositionから `UpdateDownloadService` への捕捉引数の接続は静的に点検し、UIの更新ダイアログから再起動までの連続したE2Eは、[`CurrentToNextUpdateDesktopTests`](../../../tests/BeMusicSeeker.Desktop.E2E.Tests/Update/CurrentToNextUpdateDesktopTests.cs)のSC-15Aが担う。 |
| UIからの提示・適用・別PIDの再起動と、同じ配信での非循環 | [`UpdateAvailableDialog`](../../../BeMusicSeeker/Views/Dialogs/UpdateAvailableDialog.xaml)（AutomationIdは `UpdateAvailableDialog`、現在版 `UpdateCurrentVersion`、最新版 `UpdateLatestVersion`、package一覧 `UpdatePackages`、`UpdateApply`）、[`StartupUpdateWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupUpdateWorkflowOwner.cs)、検証起動の外部shell記録窓口 [`ApplicationScenarioExternalShell`](../../../BeMusicSeeker/Runtime/ApplicationScenarioExternalShell.cs) | [`CurrentToNextUpdateDesktopTests`](../../../tests/BeMusicSeeker.Desktop.E2E.Tests/Update/CurrentToNextUpdateDesktopTests.cs)（SC-15A）は、展開したCurrentをtest sessionで起動し、ダイアログの現在版・最新版・Next ZIPの項目をUIAで確認して適用する。外部shellの要求がmanifestの配布ページとちょうど一致し、loopback配信がpackageを1回送り切り、更新確認がAppliedで終端してCurrentがexit 0で退出し、別PIDの新版が同じ引数で `app` から再起動することを確認する。終了後は管理ファイルのNext ZIPとの一致、旧管理ファイルの除去、保持領域・管理外・profile設定の不変、回復登録の不在を確認し、新版の更新確認がNoUpdateで、配信の要求がmanifest・package・manifestの3件だけであることで循環しないことを示す。 |

Windowsの実際のGatewayの検査は、既存の `WindowsProcessProbe` の中で実際のテスト用プロセスを起動し、親の `OwnedProcess` が全ての子孫を所有します。期限切れの経路は、Gatewayへ注入した短い期限（受付1秒、cancelを読まないfixtureの停止2秒、復旧50ミリ秒）で確認し、製品既定の実時間を待ちません。これらと、停止後の実際のルートと両方のパイプを観測する5秒は、ケースの契約として維持し、親の全終端の期限360秒と失敗時の回収10秒で置き換えません。公開関数の復元・公開の引数は、[`UpdaterDeploymentBoundaryTests`](../../../tests/BeMusicSeeker.Windows.Tests/Update/UpdaterDeploymentBoundaryTests.cs) の既定の出力・明示したルート・次版の3条件で検査します。実際のReadyToRunの生成と配布出力は公開候補の準備（prepare-candidate）の実際の公開処理が担い、`full` は指定した同じ候補を利用します。

`full` での実配布の更新境界は、非Dailyの `Scenarios/Update` 全体で検査します。現行版の実際の更新ツール・公開ルート・ZIPと、固定した旧版（Legacy）のZIPを配布候補の目録（`catalog.json`）から受け取り、専有の領域で元の故障入力と表明を保持します。

- 公開済みの旧版の配置を現行の更新ツールで更新する保証には、専用のケースを設けません。旧配置を旧版の更新ツールで現行版へ更新する方向は `LegacyUpdaterDistributionMigrationTests`、旧データからの現行の更新ツールによる適用と実際の再起動はSC-CurrentUpdate、旧manifestのない旧DLL配置への現行の更新ツールの適用は [`UpdaterPackageSyncTests`](../../../tests/BeMusicSeeker.Scenarios.Tests/Update/UpdaterPackageSyncTests.cs) が分担します。
- マネージドのコールバックだけは明示的にビルドしたテスト用プロセスを使い、実際のプロセスが必要な生存による延期・再起動の診断は既存の `WindowsProcessProbe` に置きます。
- 全ての親のJobの終端後のHKCUの登録と一時ファイルの回収は、親のケースが所有します。

## 関連資料

[配布方式の設計判断](../../decisions/updater-distribution-size.md)、[リリース手順](../development/release.md)、[検証手順](../development/testing.md)を参照します。
