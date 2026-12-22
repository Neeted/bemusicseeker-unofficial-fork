# 終了と再起動

## 目的と適用範囲

通常終了、更新、動作モードの変更、管理データの撤去を共通の終了処理へ接続し、追跡しているDB・ファイル処理と再生の実完了を待つ契約です。構成で共有する受付の閉鎖もここで定めます。致命的例外やOSによる強制終了に同じ保証はありません。

操作の受付分類・競合結果・必要な継続の寿命は[操作の競合ポリシー](../core/operation-concurrency-policy.md)を正本とします。本書は、終了の入力・処理・資源の所有と結果の固有の契約を定めます。

## 用語

[共通用語集](../glossary.md)を参照します。LとPは[操作の競合ポリシーの用語](../core/operation-concurrency-policy.md#用語)に従います。コードの識別子は原表記を使います。

| 用語 | 意味 |
| --- | --- |
| 終了準備 | 新規の受付を止め、追跡中の処理の実完了または規定の取消完了を待つ段階。完了してもウィンドウは閉じない。 |
| 終端処理 | 終了準備の後に、再生の停止・資源の解放・設定の保存・最終確認・後継の起動を行う段階。 |
| 最終の終了 | 終端処理のTaskの完了後に、メイン画面が認可するアプリの終了。 |

## 仕様

### 終了要求の受付

| 要求 | 受付と結果 |
| --- | --- |
| 通常終了 | `MainWindow.OnClosing` が最初の要求を取り消し、[通常項目の保存の確認](#終了時の設定保存)を行う。合意後に終了準備を開始し、終端処理のTaskを待って最終の終了を認可する。再入した `OnClosing` と `Closed` は後片付けを繰り返さない。 |
| 更新 | 先にパッケージと起動情報を準備し、待機状態の更新プログラムを起動してから、同じUI Dispatcherで終了を受け付ける。既知の処理の完了後に `Proceed` を送り、更新プログラムはその通知と現プロセスの終了の両方を待って上書きする。終了やモード変更が先に受理されていた場合は `Abort` を送る。 |
| モード・LR2基礎パスの変更 | 通常項目を保存した後、同じDispatcherで先着順を確定する。環境変更に必要な最小の組だけを保存する。保存の失敗では終了準備へ進まず、設定画面へ返す。保存・再起動の受理後は、該当するLとPを解放してから、`MainWindow.Close`、終了の合流、後継の起動へ進む。 |

`MainWindow` は、自分が所有するプロパティ・一括編集のダイアログへも、`OnClosing` の入口で終了を伝えます。受理済みの適用は捨てずに追跡し、ダイアログの終了を全てのPの終端待ちより後に遅らせて循環待ちを作りません。

beatorajaの変更と新旧のBMT処理は再起動を伴わない[設定の局所操作](settings.md#beatorajaの局所反映)です。モード・LR2の反映と取消は[設定](settings.md#lr2の場所と設定xml)に従います。

終了準備は不可逆です。開始後に更新プログラム等の起動が失敗しても、半分停止したアプリとして継続せず、失敗を記録して共通の後片付けと終了へ進みます。

#### 終了時の設定保存

通常終了は、不可逆な受付の前に[通常項目の非同期保存](settings-persistence.md#通常項目の非同期保存)の完了を待ちます。失敗した場合は利用者の選択に従います。

| 選択 | 結果 |
| --- | --- |
| 再試行 | 通常項目をもう一度保存する。成功すれば終了準備へ進み、失敗すれば同じ選択を求める。 |
| 保存せず終了 | 未保存の通常項目を破棄して終了準備へ進む。正常に保存した項目は保持し、終了時の復元状態も保存する。 |
| 取消 | 終了を受け付けず、最新の公開値と未保存の差分を保ったまま利用を続ける。 |

環境変更による再起動では、再起動のためのL・Pを取得して重要な設定を保存する前に、通常項目の保存を終えます。失敗時は再起動の要求を受け付けず、共通の案内から保存を再試行できます。更新や撤去など、既に不可逆な終了では、通常項目の保存を待ち、失敗を診断・通知した上で終了を続けます。

#### 更新の取得中の通常終了

ZIP取得中・検証後の初期化待ちでも、ウィンドウの閉鎖・モード変更による再起動・アプリデータ撤去を受け付けます。更新状態は終了の受付条件にしません。

| 先に成立した事象 | 終了と更新の扱い |
| --- | --- |
| 更新プログラムの起動前に終了 | 更新を取り消し、HTTP・ファイル入出力の停止、一時物と検証済みZIPの回収、`Closing` の公開まで待つ。更新プログラムを起動せず、失敗も表示しない。初回描画前など初期化の結果が届かない場合も、取消で待機を解く。 |
| 初期化が成功せず取消を回収中に終了 | 取得の終端まで待ち、先に受け付けた `Cancelled` を一度だけ返す。 |
| 更新だけを明示的に取り消す | アプリの閉鎖・終了準備を始めない。 |
| 更新プログラムを起動済み | [終了要求の受付](#終了要求の受付)の順序で `Proceed` または `Abort` を送る。 |

終了側がロックを保持していても通知できるよう、取消は非同期で要求し、その場では完了を待ちません。更新の回収・終端の公開・画面への配送を通知元のスレッドで同期実行しません。

### 終了開始後の画面反映

最初の終了要求を受理したら、保留中の表示処理は可能なら取り消します。設定画面の表示を含め、反映直前にも終了状態を確認し、遅れて戻ったメニュー・整列・選択・フォーカス・成否の通知で閉鎖中や閉鎖後の画面を変えません。

破棄するのは表示結果だけです。DB・ファイル・通信などは、実完了または規定の取消完了まで待ちます。ウィンドウ状態の取得と設定保存は[終端の順序](#再生の受付停止と終端の順序)に従います。

#### 設定画面と音声の操作

終了開始時に設定画面の表示を失効させ、新規の受付を止めます。通常の閉鎖・再表示や手動同期に伴う自動閉鎖だけで、受理済みの要求を取り消したり完了とみなしたりしません。

- 局所操作と明示的な音声テストは、画面ごとではなく[設定の単一操作受付](settings.md#画面の所有と単一操作受付)が追跡するTaskを待ちます。初期化の事前準備と、L・P解放後の必須UIの終端も含みます。
- [音声一覧の取得・能力照会・テスト](settings.md#音声一覧の非同期取得)は、表示の失効で新しい照会を止めてから完了Taskを取得します。背景での列挙・方式間の切替・古い照会・ネイティブ資源の解放まで待ち、取消不能な処理は強制解放しません。
- 再起動・撤去の要求元自身を待つ循環は作りません。撤去は受理後に設定操作を解放し、そのTaskと通常終了の全処理を回収した後に限ります。成否の通知を待ち、通知に失敗しても終了を続けます。

### 終了準備で待つもの

終了準備は、`ShellShutdownWorkflowOwner` が実行中・完了後とも同じTaskを返します。最初に `BMSLibrary.RequestShutdown` と `BMSPlaylist.RequestShutdown` を呼び、新しい処理の受付を止めます。

| 対象 | 終了時の扱い |
| --- | --- |
| 起動の必須処理 | 開始済みのTaskと後片付けの実終端まで、親のLとPを保持する。LR2の終了による取消も既存の `ShutdownRequested` へ伝播し、受付の解放後の初回完了・操作解禁・外部同期の投入を中止する。設定の借用と完了コールバックにも同じ条件を適用する（[起動の結果の分類](startup.md#結果の分類)）。 |
| 起動の必須な後続 | スケジューラーの `chart_info_hydration`、`maintenance_hydration`、`installable_maintenance` は、依存待ちと未到達の登録完了待ちを緩め、実処理の枠と先行する必須処理の終端の順を保って終結させる。各処理は終了要求を確認し、DB・ファイル処理へ入らずに状態を戻す。 |
| その他の未実行の起動処理 | 実行せず `discarded` として終える。終了要求の後の新しい受付も行わない。 |
| URL取得 | 単発・一括・外部APIの本文の入出力を取り消す。表示の終了後に導入の引渡しや未受理の後片付けを待つ要求も含めて、開始済みの全Taskの実終端を待つ。 |
| 譜面ビューア登録 | 終了の受付で右クリック・一括登録の両入口と、未登録画面の公開一覧の準備を閉じ、進行中の操作へ[中断](progress.md#譜面ビューア登録の進捗と中断)を要求する。開始済みの公開一覧準備と、登録の送信応答・確定済みの永続除外の保存・一時コピーの回収を含む実終端まで待つ。終了受付の後は新しい確認・結果通知・保存警告やビューアの起動を抑止する。これらを回収してから、アプリの一時領域の最終回収へ進む。 |
| プレイリスト・履歴 | 入力の構築、絞込み、参照索引の事前計算を取り消す。履歴の条件・表示先の更新、参照の反映、外部同期、再読込みの後片付け、出力と読込み、プレイリストの局所受付の必須の公開・通知・後片付けの実終端まで待つ。 |
| ライブラリ変更 | 登録済みの通常の改名とその更新、ドロップ導入から直接の自動推定まで、手動推定を、取り消すか実完了まで待つ。取消後も開始済みの全評価のTaskと後片付けを待ち、未反映の兄弟の成功は適用しない。改名の失敗でも、残りの待機を省かない。 |
| 後続のデータ読込み | 譜面情報、保守、スコア、順位などが、終了要求を確認して処理を終えられるようにする。 |
| 同期と接続 | 起動・再読込みのセマフォ、各待機対象、同じ構成が所有するsong・scoreの再入の排他、読取り専用を含む全てのSQLite接続の実終端を待つ。 |
| 受付の空き | ライブラリの受付とプレイリストの受付の実際のidleのTaskを待つ。音声変換のネイティブの解放、通信・必要な出力・後片付けを、実行中フラグだけから完了と推定しない。 |

起動の追加処理の表示親が消えても、終了の待機はスケジューラーが追跡する全ての仕事と事前準備の実終端を、スケジューラーの全体idleのTaskで待ち、定期的な状態確認で代用しません。難易度表リストの取得も、通信からUIへの適用まで同じ仕事として追跡し、終了による取消を保ちます。表示親の寿命を、終了の待機の条件に使いません。

順位キャッシュの読取りから保存・反映の完了までを、スケジューラーの一つの仕事として追跡します。終了要求は保存前の受付待ちにも伝播します。実処理と受付の終端を待ってからアプリ所有データを撤去します。

譜面プロパティの独立した窓は、最初のメイン画面のClose受付で新規の表示・読取りを止め、全ての窓を閉じます。終端の画面処理で、先に個別にCloseした窓も含む開始済みの読取りのTaskを待ってから、`CompleteTerminalShutdownAsync` へ進みます。通常の失敗は既存の表示モデルがログ・回収し、閉鎖後に反映しません。表示中の終了の再入の後は読取りを開始せず、遅れて戻る表示の失敗の新しい通知も抑止します。詳細は[譜面プロパティ](../ui/chart-properties.md)を参照します。

#### 待機の時間と診断

未完了の処理や待機条件の成立を待ち始めるときに `wait_start target=...` を一回記録します。主処理は60秒、キューと事前計算は20秒を超えたら `shutdown wait_slow` を一回記録し、待機は続けます。時間超過や診断の失敗で未完了の処理を切り離しません。強制終了は外部の責務です。

### 構成で共有する受付の閉鎖

構成の寿命で共有するLとPの受付は、アプリの終了でだけ閉じます。終了の開始時に新規の非待機の受付を不可逆に閉じ、生存中の権限の借用と、登録済みの必須の背景継続は保持します。受付の分類・開始と権限の借用は[競合ポリシー](../core/operation-concurrency-policy.md#受付の開始終端と権限)を正本とします。

| 契機 | 共有受付 | 個別の扱い |
| --- | --- | --- |
| アプリの終了 | 閉じる。 | 通常のCloseは、現在の受理済みのプレイリスト処理の通知・後片付けを含む実終端を待つ。 |
| モデルの置換 | 閉じない。個別のモデルの停止・取消だけを通知する。 | Lを待っていた旧い仕事は、取得後に自分のモデルの停止を確認してDBの変更前に終端する。現在のモデルの受理済みの継続は実終端まで回収する（[起動のモデルの組](startup.md#モデルの組と任意処理の寿命)）。 |
| 旧いDB窓口の終了要求 | 閉じない。 | プレイリストの受付と各DB窓口の終了状態は分離し、後継の操作の生存中の権限を解放・失効させない。 |

再構築の必要な継続は、自身が保持する受付のidleを待たず、明示された権限を借用します。

### 再生の受付停止と終端の順序

`CompleteTerminalShutdownAsync` も同じTaskを共有します。最初の非同期の待機より前に、再生パネルの新しい再生・操作・自動送りを停止します。

- UI上でプレイヤーのロックを待ちません。
- 先行していた曲の解決が戻っても新しい再生へ進めず、古い終了通知も次の曲を開始しません。
- 通常の停止・次の曲・プレイヤーの変更では、この終端専用の受付を閉じません。

内蔵プレイヤーの終了は、先行する曲の開始に合流し、先読みの取消後も入力・デコーダーの後片付けを待ってから、現在の曲と実行基盤を解放します。終了の受付後に変更側が再生の停止を要求した場合は、その変更を取消として終え、終端の停止を待たずに書込みへ進ませません。

終端では次の順序を維持します。

1. UI上でウィンドウの状態を捕捉する。
2. プレイヤーの終了と実際の解放を作業スレッドで行い、UIを止めずに待つ。
3. 設定画面の閉鎖時などに開始した通常項目の保存へ合流し、残りの差分を処理する。最後のプレイヤーの配置などの復元状態も保存し、失敗の通知を処理する。
4. 通常の譜面の停止、音声基盤、一時領域、DBの最終確認を完了する。
5. 必要なら後継プロセスを起動し、最終のアプリの終了を要求する。

設定の保存の失敗は記録・通知したうえで後片付けを続けます。待機の打切り、プレイヤーの切離し、強制的なネイティブの解放は追加しません。

LR2の試聴の終了は、プレイヤーの終端かプロセスの終了通知へ合流します。構成が保持する同じLR2の所有者の現在の正本を出力して、後続の登録と通常値・欠落を保ち、復元と所有の解消の後にだけ次を受け付けます。設定の保存のロック内で、UI、プロセスの待機、ウィンドウの操作を行いません。詳細は[外部起動](../ui/external-launch.md)の仕様に従います。

### 再起動と最終の終了

アプリ全体の[一時領域](../core/managed-temp-files.md#所有範囲)は、DBなどの開始済みの処理を回収した後、後継の起動前に終了します。管理ルートが未確定なら既定ルートを使います。画面を持たない構成ではプロセス全体の一時領域を削除せず、テストの準備側が自分の末端のディレクトリを回収します。

一時セッションは専有範囲に新しいGUIDのディレクトリを作り、v2の目印を `FileShare.None` で保持してから末端のディレクトリを返します。

| 時機 | 扱い |
| --- | --- |
| 起動時の回収 | 範囲内で直列化し、排他取得できる既知の目印だけを回収する。生存中・未知の版・旧い目印・目印なし・所有を確認できない候補は保持する。 |
| 終了 | 新規の取得を止め、開始済みの回収のTaskの終端、生存中の保持の解放、自分のセッションの削除の順で完了する。繰返しの終了は同じTaskを返し、セッションを復活させない。 |
| 強制終了 | 残ったセッションは、OSが保持を解放した後の起動で回収する。 |

通常の再起動と[更新後の再起動](../integration/portable-update.md#引数と境界)は同じ起動時の引数を引き継ぎます。検証起動のmanifestは絶対パスで渡します。引数の引用はWindowsのプロセス起動時だけ行います。

`IApplicationLifetimePort.RequestShutdown` は、通常の準備と後片付けを通過した後にWPFの終了へ接続する境界です。差し替え可能であっても、前段を短絡しません。

モード変更の `RestartApplicationAsync` は、ミューテックスを解放して後継プロセスを起動するだけで、自身ではWPFを終了しません。起動失敗の通知の完了・失敗・非表示も観測してから、終端のTaskを完了します。メイン画面だけが、そのTaskの完了後に終了を認可します。後継の起動と、旧いプロセスの最終の終了が短時間重なることは許容します。

#### 終了準備から真の終端まで

通常終了の制御順を示します。矢印は次へ進める条件、シーケンス内の待機はTaskの実完了を待つことを表し、UIスレッドの同期的な待機ではありません。既知の失敗は記録し、規定の後片付けを継続します。`MainWindow` が所有するダイアログ等の終端と、その所有処理・後片付けの収束は、終了準備の完了からウィンドウ状態の捕捉までの内部の詳細として省略します。

```mermaid
sequenceDiagram
    participant Window as MainWindow
    participant Shutdown as 終了管理主体
    participant Work as 追跡中の処理
    participant Player as 再生・音声資源
    participant Lifetime as IApplicationLifetimePort
    Window->>Shutdown: 通常項目の保存を確認し、終了を要求
    Shutdown->>Work: 新規受付停止・規定の取消
    Work-->>Shutdown: 実完了・取消と後片付けの完了
    Note over Window,Shutdown: 終了準備完了だけではCloseを認可しない
    Shutdown-->>Window: 終了準備完了
    Window->>Window: UI上でウィンドウ状態を捕捉
    Window->>Shutdown: 捕捉した状態を渡し、終端処理を要求
    Shutdown->>Player: 再生の新規受付を停止
    Shutdown->>Player: 作業スレッドで終了・実解放を待つ
    Player-->>Shutdown: 解放完了
    Shutdown->>Shutdown: 通常項目の保存に合流し、最後の復元状態を保存
    Shutdown->>Shutdown: 音声基盤・一時領域・DBの最終確認
    opt 再起動が必要
        Shutdown->>Shutdown: 後継起動と起動失敗通知まで観測
    end
    Shutdown-->>Window: 終端Task完了
    Window->>Window: 最終終了を認可
    Window->>Shutdown: 最終のアプリ終了を要求
    Shutdown->>Lifetime: RequestShutdown
    Lifetime-->>Window: OnClosing再入（後片付けしない）
```

更新の `Proceed` と親プロセスの終了の条件は[更新の合意](../integration/portable-update.md#終了前の合意)を参照します。

### 検証起動の制御通信の終了

明示的な検証起動の終了要求も、実際の `MainWindow.Close` を通し、通常の業務処理・DB・一時領域の終端を先に待ちます。その後に、制御通信の未配送の要求と観測の待機を取り消し、読取りと配送のTaskを回収してから `Shutdown` します。

- 業務のTask自体の取消・結果は、通信側で作りません。
- 同じセッションの再入は一つの終了のTaskへ結び、同期的な `Application_Exit` から、Dispatcherに依存するTaskを待ちません。
- 通信の回収の失敗は非0の退出に反映します。通常起動の終了経路と、復元不能時の強制退出は変えません。

制御のClose応答は、要求を配送した事実だけを表します。テスト側は `OwnedProcess` で、ルート・両方の出力パイプ・所有する子孫の実際の退出を確認し、未知のパイプの切断を正常終了へ置き換えません。ケース本体の失敗と回収の失敗を別々に保持します。

### SQLiteと失敗の観測

#### 接続の所有

構成ごとに一つの `ApplicationDatabaseScope` が、アプリの寿命を通じて楽曲・スコアDB別の再入可能な排他と接続を管理します。再構築前後のライブラリ・プレイリスト、全プレイヤーのスコアと履歴、バックアップ、DB構造の操作、撤去・終了には同じ管理主体を明示的に渡します。省略やプロセス共通の代替は認めず、構成間で排他・接続数・閉鎖の失敗を共有しません。

| 段階 | 契約 |
| --- | --- |
| 書込み接続の生成 | 書込みの排他の取得、接続の保持の取得、ネイティブのopen、パスとタイムアウトの初期化、呼出し側の初期化の順に行う。 |
| 読取り専用の接続の生成 | 書込みの排他を取得せず、同じ管理主体の寿命へ登録する。 |
| 同期の無効化 | AppContextスイッチ `BeMusicSeeker.Testing.DisableSQLiteDurableSync` がtrueのプロセスだけ、全種類の接続のopen直後、パス・タイムアウトと呼出し側の初期化より前に `PRAGMA synchronous=OFF` を実行する。読取り専用と `:memory:` も区別しない。スイッチが未設定または falseのプロセスでは同期設定に触れない。失敗は握りつぶさず、次の行の生成・初期化の失敗に従う。 |
| 生成・初期化の失敗 | 取得済みの資源を解放し、後片付けの二次例外で最初の失敗を置き換えない。生の値を読む `GetRawValuesAsString` も、例外時に準備済みの文を解放する。 |
| 解放 | ネイティブのclose、接続の保持、書込みの排他の順で一度だけ行う。closeの失敗でも接続数は解放するが、その管理主体の累積の失敗を保持する。 |
| idleの通知 | 最後の接続の保持が実際に解放されたときだけidleのTaskを完了し、次の接続群には新しいidleのTaskを作る。 |

接続数が0でも、終了準備の開始時との差分が0でも、接続の解放に成功したとは限りません。過去も含めた `close` の失敗は終了準備の失敗として通知し、更新の `Proceed` を許可しません。

#### 終了時の待機

終了は新規の受付を止め、所有するTaskの実終端、song・scoreの排他の排出、自分の管理主体の接続のidleの順に待ちます。メタデータのATTACHも、同じ接続の保持と所有するTaskに含めます。撤去が必要ならその後に同じ管理主体で実行し、再度idleと累積のcloseの失敗を確認します。異なる構成の生存中の読取り専用の接続は、待機の対象にしません。

終端でのLR2の楽曲DB・スコアDBのロックの確認は、取得後に必ず解除します。取得できなければ、遅延の警告の後も待ちます。これは通常の終了準備の後の最終確認であり、先行する処理の追跡を代替しません。

#### 失敗の通知と最終防壁

統制された終了中に限り、未解放の文・未完了のバックアップを理由にしたSQLite接続の終了エラーは、非常用ダイアログを出さずに記録します。通常の動作中の同じエラーは抑止しません。CLRが終了を決定済みの `AppDomain` の例外も、この条件で回復扱いにしません。

未処理例外の最終防壁では、`NullReferenceException`・`InvalidOperationException`・`COMException` の型やHRESULTだけを理由に、記録なしで継続しません。元の原因のローカル診断と非常用の案内を個別に試し、自動送信しません。案内の成否、`MainWindow` の不在・`Close` の失敗にかかわらず、非デバッグ時は既存の最終の終了へ到達します。窓のCloseはUIスレッドの場合だけ行い、UIスレッド以外の `AppDomain` の例外では、窓を操作・待機せずに最終の終了へ進みます。

通常の診断の非同期保存は、正常終了・起動失敗・未処理例外による最終の終了で、標準のフラッシュを最大2秒だけ試します。

- 起動失敗も、`Shutdown` が発火するExitイベントで一回だけフラッシュし、失敗処理の中では重ねて待ちません。
- 基本環境の収集のTaskは、終了の待機に加えません。
- ログの失敗は元の例外を置き換えず、再帰的に記録しません。
- 通常終了では、性能診断と通常のログの保存の失敗がミューテックスの解放を飛ばしません。起動失敗では、ミューテックスの解放の失敗が `Shutdown` の呼出しを飛ばしません。
- 通常のDB・ファイル・通信の整合性の待機を、この診断専用の上限で打ち切りません。

### 既存宛先の復元不能による終了

所持先を退避・変更した後に元へ戻せず、具体的な危険が残る場合は、[ファイルとDBの整合](../library/file-db-consistency.md#局所的なファイル処理と補償)に従って操作を中止します。先行した正常な対象の一回の保存と、当該操作が所有する処理・受付・排他の終端を経て、構成から最終の終了へ渡します。新しいファイル操作と再生の受付を止め、通常の画面反映や後続の操作へ戻しません。

この明示的な入口は、既存の非常用の案内と、`finally` の `Environment.Exit(1)` を使います。`MainWindow.Close` と通常のShellの終端は経由せず、設定の保存、一時領域の一括削除、更新・再起動を始めません。復旧の候補を保全し、案内の表示の成否で終了を取り消しません。私有の一時物の残留や、補償済みの通常の失敗だけでは、この入口へ進みません。

この経路は当該操作の通常の終端を待ちますが、通常のCloseが行う全ての処理の待機・全ての資源の解放は追加で保証しません。プロセスの終了後の自動修復や回復の記録も設けません。

### メイン画面の配置の保存と次回の復元

終了時のウィンドウの配置（`GetWindowPlacement` の結果）は、表示状態・通常時の矩形・最小化と最大化の位置・復元先を示すフラグを含めて設定へ保存します。次回起動では、保存値の表示状態を次のとおり決めて `SetWindowPlacement` へ渡し、最小化で起動しません。

| 保存した表示状態 | 復元する表示状態 |
| --- | --- |
| 最小化で、元に戻すと最大化するフラグ（`WPF_RESTORETOMAXIMIZED`）あり | 最大化 |
| 最小化で、フラグなし | 通常 |
| 最大化 | 最大化 |
| 通常（フラグの有無によらない） | 通常 |

その他の表示状態と、位置・通常時の矩形は保存値のまま渡し、フラグは0にします。外部プレイヤーのウィンドウにはこの規則を適用しません。

### 保証の範囲

[終了準備で待つもの](#終了準備で待つもの)に挙げた長時間のDB・ファイル・通信処理を追跡します。すべての非同期処理の安全性を保証するものではありません。長時間の処理を加える場合は終了要求で停止するか、実完了を待つ対象に登録します。個別の進捗画面の取消はその所有者に従います。未処理の致命的例外による `Environment.Exit(1)` では通常終了の整合性の待機を保証しません。共有する受付の扱いは[構成で共有する受付の閉鎖](#構成で共有する受付の閉鎖)に従います。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 通常項目の保存失敗時の選択、再起動の未受理と不可逆な終了の継続 | [`MainWindow`](../../../BeMusicSeeker/Views/MainWindow/MainWindow.cs)、[`ShellShutdownWorkflowOwner`](../../../BeMusicSeeker/ViewModels/MainWindow/ShellShutdownWorkflowOwner.cs)、[設定の環境確定](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.Confirmation.cs) | [`MainWindowViewHostTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowViewHostTests.cs) の `MainWindowCloseWithUnsavedVolumeWaitsForDecision` は実Closeから三択とその後の状態を、`MainWindowOperationModeRestartDeferredSaveFailureLeavesRestartUnaccepted` は環境の保存と再起動が始まらないことを確認する。[`ShellShutdownWorkflowOwnerTests.StartupUpdateTerminalDeferredSaveFailureReportsAndStillSavesState`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownWorkflowOwnerTests.cs) は更新時の失敗通知と復元状態の保存を確認する。 |
| 検証起動のCloseと実process終端 | [`AppApplicationLifetime`](../../../BeMusicSeeker/AppApplicationLifetime.cs)、[`ApplicationScenarioDriver`](../../../tests/BeMusicSeeker.TestSupport/Scenarios/ApplicationScenarioDriver.cs) | [`LibraryReloadScenarioTests`](../../../tests/BeMusicSeeker.Scenarios.Tests/Library/LibraryReloadScenarioTests.cs) は終了前の保存照合、正常Close後の所有process完全退出、同profileの新規起動を確認する。pipe取消・配送回収・二重要求の共有と同期Exitで非同期Taskを待たない接続は独立静的レビューで確認する。 |
| 構成別DB排他、readonly寿命、生成失敗とclose失敗 | [`ApplicationDatabaseScope`](../../../BeMusicSeeker/Models/ApplicationDatabaseScope.cs)、[`SQLiteConnectionEx`](../../../BeMusicSeeker/Models/LR2/SQLiteConnectionEx.cs) | [`ApplicationDatabaseScopeTests`](../../../tests/BeMusicSeeker.Core.Tests/Runtime/ApplicationDatabaseScopeTests.cs) は再入・DB種別とownerの独立、readonlyの非排他、生成失敗後の再取得、idle世代、実接続解放後の故障注入による累積失敗と一回解放を確認する。初期化失敗と二次close失敗の組合せで元例外を保持する制御は静的に確認する。 |
| 自ownerだけの接続待ちと、過去close失敗の終了・更新への伝播 | [`ShellShutdownWorkflowOwner`](../../../BeMusicSeeker/ViewModels/MainWindow/ShellShutdownWorkflowOwner.cs) | [`ShellShutdownDatabaseScopeTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownDatabaseScopeTests.cs) は同一processのA/B readonly非干渉、自ownerのDispose前の未終端、active 0でも更新準備と通常終了が失敗することを確認する。更新のAbort・失敗通知・終了は既存の [`StartupUpdateWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Startup/StartupUpdateWorkflowOwnerTests.cs) の準備失敗ケースへ分担する。 |
| metadata接続とarchiveまでの所有Taskの両終端 | [`ChartInfoMetadataBundleStartupImporter`](../../../BeMusicSeeker/Models/BmsLibraryInternal/ChartInfo/ChartInfoMetadataBundleStartupImporter.cs)、`ShellShutdownWorkflowOwner` | [`ShellShutdownDatabaseScopeTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownDatabaseScopeTests.cs) の `WindowClose_JoinsMetadataAttachmentAndImporterArchiveTerminal` は実ATTACH後とclose済み・archive前を別々に保持し、schedulerが受理した実importerと終了の未完了、解放後のarchive・再open・移動を確認する。実startupの所有接続は静的配線と [`StartupRequiredInitializationTests`](../../../tests/BeMusicSeeker.Core.Tests/Startup/StartupRequiredInitializationTests.cs) の `RequiredInitialization_HeaderFailureJoinsStartedFileTaskBeforeReleasingAdmissions` へ分担する。 |
| 進捗終端後もURL取得の実終端を待つ | `ShellShutdownWorkflowOwner`、`PlaylistWorkspaceViewModel.PlaylistUrlAcquisition` | [`PlaylistUrlAcquisitionOwnershipTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionDeadlineTests.cs) の `WindowClose_JoinsEarlierCleanupAndDisallowsLaterAcquisition` は先行取得の未受理入力を回収する間の後着取得の抑止、ブラウザー配送の許可と、先行取得の実終端までの終了待ちを確認する。 |
| アプリの起動失敗・最終防壁と、診断・終了の分離 | [`App`](../../../BeMusicSeeker/App.cs) | 必須起動準備と収集待ちの非干渉は [`ApplicationStartupCompositionOwnerTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Startup/ApplicationStartupCompositionOwnerTests.cs) / [`ApplicationStartupCompositionOwnerTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Startup/ApplicationStartupCompositionOwnerTests.cs)、通常終了は [`ShellShutdownWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownWorkflowOwnerTests.cs)、上限付きフラッシュは [`NLogWrapperTests`](../../../tests/BeMusicSeeker.Windows.Tests/Runtime/NLogWrapperTests.cs) が分担する。ローカル診断の捕捉、限定したSQLite抑止、CLR終端、通知・窓閉鎖の失敗後も最終終了へ進む制御、非UIで窓を操作しないこと、各終端からのフラッシュ接続とミューテックス解放は静的に確認する。致命的な終了の実行は自動テストでは未確認。 |
| テストホストでのSQLite同期の無効化 | [`ApplicationDatabaseScope`](../../../BeMusicSeeker/Models/ApplicationDatabaseScope.cs) の同期の無効化、[Core](../../../tests/BeMusicSeeker.Core.Tests/BeMusicSeeker.Core.Tests.csproj)・[Windows](../../../tests/BeMusicSeeker.Windows.Tests/BeMusicSeeker.Windows.Tests.csproj) のスイッチ設定 | `ApplicationDatabaseScopeTests` はCoreのテストホストで8種の接続の `synchronous` が0で `journal_mode` が `delete` のままであることを確認する。[`SQLiteDurableSyncConfigurationTests`](../../../tests/BeMusicSeeker.Windows.Tests/Runtime/SQLiteDurableSyncConfigurationTests.cs) はWindowsのテストホストの設定の欠落と、スイッチ未設定のfresh processで8種の接続がSQLiteの既定値を保つことを確認する。[`ManagedDependencyOutputPolicyTests`](../../../tests/BeMusicSeeker.Core.Tests/Verification/ManagedDependencyOutputPolicyTests.cs) は製品出力の `runtimeconfig.json` にスイッチがないことを確認する。PRAGMA失敗時の扱いと他projectにスイッチがないことは静的に確認する。 |
| 既存宛先の復元不能と通常終了の区別 | [標準構成](../../../BeMusicSeeker/ViewModels/MainWindow/ApplicationComposition.cs)、[lifetime境界](../../../BeMusicSeeker/AppApplicationLifetime.cs)、[最終終了](../../../BeMusicSeeker/App.cs) | 操作所有者からの終了到達は[整合性のテスト分担](../library/file-db-consistency.md#実装とテストの対応)で確認する。Appの明示入口から非常用案内と最終終了への接続、通常Close・設定保存・一時領域削除・再起動を通さないことは静的に確認する。実プロセスの最終終了は代替しており、自動テストで実行しない。 |
| 譜面ビューア登録の受付閉鎖と送信・回収の終端 | [`ShellShutdownWorkflowOwner`](../../../BeMusicSeeker/ViewModels/MainWindow/ShellShutdownWorkflowOwner.cs)、[`ApplicationComposition`](../../../BeMusicSeeker/ViewModels/MainWindow/ApplicationComposition.cs)、[`ScoreViewerRegistrationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/ChartOperations/ScoreViewerRegistrationWorkflowOwner.cs) | [`ShellShutdownWorkflowOwnerTests.WindowClose_AwaitsScoreViewerUploadResponseAndTemporaryCopyCleanup`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownWorkflowOwnerTests.cs) が、標準構成で新規受付を止め、送信応答の待機中は終了を保留し、応答と一時物回収の後に終了することを確認する。[登録情報のCoreケース](../../../tests/BeMusicSeeker.Core.Tests/ChartOperations/ScoreViewerRegistrationCatalogueTests.cs)は公開一覧の開始済み要求の回収と送信から確定した永続除外の保存を確認する。 |
| 局所プレイリストの空の結果記録の配送終端を待つ終了 | [`ShellShutdownWorkflowOwner`](../../../BeMusicSeeker/ViewModels/MainWindow/ShellShutdownWorkflowOwner.cs) | [`ShellShutdownWorkflowOwnerTests.WindowClose_AwaitsEmptyPlaylistDropNotificationDeliveryAndAdmissionCleanup`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownWorkflowOwnerTests.cs) は、同じ構成のPへ接続した実ドロップの空の結果記録の購読処理中も受理Task・Pを保持し、競合改名の拒否・無副作用と終了管理主体の待機を確認する。配送後はドロップと `RequestWindowCloseAsync` が終端し、構成LとPが非活動となり、拒否した改名を予約実行しない。実WindowのClose受付・Dispatcher応答・終端後Closedは [`MainWindowViewHostTests.MainWindowPlayerDrainKeepsDispatcherResponsiveAndDefersTerminalClose`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowViewHostTests.cs) に分担する。実ダイアログの表示待ちを確認するケースではない。 |
| 更新の取得中・初期化待ちの通常終了 | [`StartupUpdateWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupUpdateWorkflowOwner.cs)、[`ShellShutdownWorkflowOwner`](../../../BeMusicSeeker/ViewModels/MainWindow/ShellShutdownWorkflowOwner.cs) | [`ShellShutdownWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownWorkflowOwnerTests.cs) の `ShutdownBeforeUpdaterLaunch_CancelsTransferAndWaitsForRecovery` は、実際のShell終了処理と実際の更新の管理主体で、終了の種類（閉鎖・動作モード変更・撤去）と段階（転送中・初期化待ち）の組ごとに、受理、転送中の段階では取得の保持中は閉鎖の受領が未完了で解放後に完了すること（初期化待ちの段階は保持する取得がなく、検証済みZIPの削除の後に閉鎖が完了すること）、`Closing` の終端が一回、起動準備・失敗の表示なし、初期化結果は未完了のままであることを確認する。`ClosingDuringInitializationCancelRecovery_KeepsTheEarlierCancelledCause` は先に受け付けた原因の維持を、`ExplicitUpdateCancel_DoesNotCloseTheShellOrStartShutdownPreparation` は明示取消がシェルへ及ばないことを確認する。終了通知の呼出し元のスレッドで後続処理が走らないことは、`StartupUpdateWorkflowOwnerTests` が確認する。 |
| 通常・更新時の終了、再入、UI応答、順序とTask共有 | [`ShellShutdownWorkflowOwner`](../../../BeMusicSeeker/ViewModels/MainWindow/ShellShutdownWorkflowOwner.cs)、[`MainWindow`](../../../BeMusicSeeker/Views/MainWindow/MainWindow.cs) | [`ShellShutdownWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownWorkflowOwnerTests.cs)、[`MainWindowViewHostTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowViewHostTests.cs)、[`ApplicationCompositionTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/ApplicationCompositionTests.cs) / [`ApplicationCompositionTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ApplicationCompositionTests.cs)。`MainWindowShutdownCapturePrecedesShellCompletion` は終了受付後の即時表示要求と、受付前に予約した遅延表示要求の抑止も確認する。`TerminalAsyncPlayerCloseRunsOnWorkerBeforeUiSettingsSave` は非同期player停止の同期部分も作業スレッドで実行し、解放後の設定保存はUI上で行うことを確認する。 |
| 実導入・player・保存・終了の順序 | [`ShellShutdownWorkflowOwner`](../../../BeMusicSeeker/ViewModels/MainWindow/ShellShutdownWorkflowOwner.cs) | [`MainWindowViewHostTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowViewHostTests.cs) の `MainWindowPlayerDrainKeepsDispatcherResponsiveAndDefersTerminalClose`: 通常Closeでは実導入実処理の終端前にplayer停止・終端保存・最終終了へ進まず、導入とplayerの全Task終端後に保存と終了を行う。 |
| 設定の閉鎖・再表示をまたぐ処理とネイティブ音声処理の終端待機 | [`SettingsDialogViewModel`](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.Operation.cs)、[`MainWindow`](../../../BeMusicSeeker/Views/MainWindow/MainWindow.cs) | `SettingsWindowPresentationTests.MainWindow_NormalSettingsCloseEndsModalBeforeActualFileDiffTerminates` は差分処理中の受付とL・Pを、`MainWindow_OwnerShutdownWaitsForAcceptedAudioWorkBeforeRuntimeShutdown` は通常閉鎖後の同じ設定Taskと独立音声終端を確認する。`SettingDialogOperationShutdownTests` は初回準備・必須UIと手動同期の先行閉鎖後の待機を分担する。 |
| idleのmode変更と最小保存、実Closeとの接続 | [`SettingsDialogViewModel`](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.cs)、[`ShellShutdownWorkflowOwner`](../../../BeMusicSeeker/ViewModels/MainWindow/ShellShutdownWorkflowOwner.cs) | [`MainWindowViewHostTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowViewHostTests.cs) の `MainWindowOperationModeRestartDrainsPlayerBeforeStartAndShutdown`、`MainWindowCloseDuringModeConfirmationPreservesEarlierCloseWithoutModeSave`、`MainWindowOperationModeRestartSaveFailureRetainsSettingsWithoutShutdown` は実Close、player終端、実XMLの最小保存、保存失敗時の編集再開・終了抑止を確認する。Busyの保存拒否は設定仕様の実導入caseに分担する。 |
| 再起動失敗通知の完了・非表示・例外と終端 | [`ApplicationComposition`](../../../BeMusicSeeker/ViewModels/MainWindow/ApplicationComposition.cs)、[`ShellShutdownWorkflowOwner`](../../../BeMusicSeeker/ViewModels/MainWindow/ShellShutdownWorkflowOwner.cs) | [`ShellShutdownWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownWorkflowOwnerTests.cs) の `ComposedOperationModeRestartFailureAwaitsNotificationBeforeTerminalCompletion`、`ComposedOperationModeRestartNotificationUnavailableCompletesTerminal`、`ComposedOperationModeRestartNotificationExceptionCompletesTerminal` はWindowなしで標準構成の実VM・通知接続を通す。実XMLのmode・履歴だけの保存、元起動失敗の通知、通知保持中の未終端、非表示・通知例外後の終端と報告、最終終了一回を確認する。 |
| 終端後の再生禁止、先行の曲解決、通常停止後の再開 | [`PlaybackPanelViewModel`](../../../BeMusicSeeker/ViewModels/Playback/PlaybackPanelViewModel.cs) | [`PlaybackPanelViewModelTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playback/PlaybackPanelViewModelTests.cs) / [`PlaybackPanelViewModelTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playback/PlaybackPanelViewModelTests.cs) |
| 起動処理の全体idleのTaskの完了 | [`StartupBackgroundTaskSchedulerOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupBackgroundTaskSchedulerOwner.cs) | [`StartupBackgroundTaskSchedulerOwnerTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Startup/StartupBackgroundTaskSchedulerOwnerTests.cs) の `WaitForFullyIdleAsync_CompletesOnlyAfterUntrackedTerminalAccountingOutsideLock`・`WaitForFullyIdleAsync_CompletesAtSynchronousTransitions`・`WaitForFullyIdleAsync_RecreatesTaskAfterAcceptanceAndCompletesAfterFailedWork` が、全体idleのTaskの完了時点（追跡対象外の計上後・ロック外の継続）、同期的な遷移での完了、受理による作り直しと失敗時の完了を確認する。 |
| 起動処理とプレイリストの終了待ち | [`StartupBackgroundTaskSchedulerOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupBackgroundTaskSchedulerOwner.cs) | [`StartupBackgroundTaskSchedulerOwnerTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Startup/StartupBackgroundTaskSchedulerOwnerTests.cs) の `ShutdownDrainsRequiredWorkAndDiscardsOtherWorkOutsideLock`・`ShutdownDiscardsUnstartedCustomFolderRepairExactlyOnceWhileRequiredMaintenanceDrains` が必須処理の排出と未開始の仕事の一回の破棄を、[`PlaylistShutdownCoordinatorTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistShutdownCoordinatorTests.cs) がプレイリストの終了待ちを確認する。 |
| 試聴の現在正本による復元、開始・終了失敗と明示再試行 | [`LR2body`](../../../BeMusicSeeker/Models/LR2/LR2body.cs)、[`Lr2ConfigOwner`](../../../BeMusicSeeker/Models/LR2/Lr2ConfigOwner.cs) | [`ExternalPlayerProcessGatewayTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Processes/ExternalPlayerProcessGatewayTests.cs)。プロセスの終了後の復元の再試行は、同じクラスの[試聴の管理主体の部分](../../../tests/BeMusicSeeker.Core.Tests/Processes/Lr2PreviewOwnerTests.cs)が確認する。 |
| 拡張データ削除の受付、実処理終端後の撤去、失敗通知後の終了、LR2既存テーブルの保護 | [`ApplicationDataUninstallWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Settings/ApplicationDataUninstallWorkflowOwner.cs)、[`LR2SongDB`](../../../BeMusicSeeker/Models/LR2/LR2SongDB.cs) | [`ApplicationDataUninstallWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Settings/ApplicationDataUninstallWorkflowOwnerTests.cs)、[`ShellShutdownWorkflowOwnerTests`の撤去の部分](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownUninstallTests.cs)、[`SettingsWindowPresentationTests`](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingsWindowPresentationTests.cs)、[`LR2SongDBExtendedUninstallTests`](../../../tests/BeMusicSeeker.Core.Tests/Lr2/LR2SongDBExtendedUninstallTests.cs) |
| 再起動の引数、実行パス、作業ディレクトリと引渡し順 | [`ApplicationRestartRequest`](../../../BeMusicSeeker/Models/Utils/Processes/ApplicationRestartGateway.cs)、[`ApplicationRestartArgumentsPolicy`](../../../BeMusicSeeker/Models/Utils/Processes/ApplicationRestartGateway.cs) | [`ApplicationRestartGatewayTests`](../../../tests/BeMusicSeeker.Core.Tests/Processes/ApplicationRestartGatewayTests.cs) |
| 一時領域の保持と終了順 | [`TemporaryDirectorySession`](../../../BeMusicSeeker/Runtime/TemporaryDirectorySession.cs)、[`AppApplicationLifetime`](../../../BeMusicSeeker/AppApplicationLifetime.cs) | [`TempDirectoryPublisherTests`](../../../tests/BeMusicSeeker.Core.Tests/FileOperations/TempDirectoryPublisherTests.cs)が独立した所有者で既知・未知・使用中の目印と回収の終端を、[`RuntimeIsolationProcessTests`](../../../tests/BeMusicSeeker.Windows.Tests/Runtime/RuntimeIsolationProcessTests.cs)が実プロセスの生存中の保全・強制停止後の回収・所有範囲の分離を確認する。一時領域の回収と後継起動の順序は[`ShellShutdownWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownWorkflowOwnerTests.cs)が分担する。 |
| 同じ構成の読取り専用接続とメタデータ処理の待機漏れ | `ShellShutdownWorkflowOwner.CollectShutdownPreparationResultAsync` | [`ShellShutdownDatabaseScopeTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownDatabaseScopeTests.cs) は、終了側の `wait_start` 到達通知を終了処理と並行して待ち、待機の呼出し漏れを検出する。呼出しを残して `await` だけを外した場合は検出できないため、SQLiteと起動スケジューラーの待機の呼出しと内部の `await` は独立した静的レビューで確認する。 |
| 更新Gatewayによる実プロセスの停止 | [`UpdaterProcessGateway`](../../../BeMusicSeeker/Models/Update/UpdaterProcessGateway.cs) | [`UpdaterProcessGatewayTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Update/UpdaterProcessGatewayTests.cs) は、stdinのreleaseを送らず、製品Gatewayによる実root終了と両pipeのEOFを観測する。その後の親Job回収を正常停止の表明には使わない。 |
| 最小化のまま終了した次回の表示（最小化のフラグ付きなら最大化、なければ通常） | [`MainWindowViewSettingsPolicy.ResolveRestorePlacement`](../../../BeMusicSeeker/ViewModels/MainWindow/MainWindowViewSettingsStore.cs)、[`MainWindow.OnSourceInitialized`](../../../BeMusicSeeker/Views/MainWindow/MainWindow.cs) | [`MainWindowPlacementRestoreTests`](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/MainWindowPlacementRestoreTests.cs) の `RestorePlacement_MapsSavedShowCommand` は、最小化とフラグは最大化、フラグなしの最小化は通常、最大化は最大化、通常はフラグがあっても通常、契約外の値は素通しで、結果が最小化にならず渡すフラグが0であることを、`RestorePlacement_KeepsNormalRectangleAndPositions` は位置と矩形の保持を確認する。実HWNDへの `SetWindowPlacement` の結果は自動テストでは確認していない。 |

## 関連資料

[起動](startup.md)、[設定](settings.md)、[音声基盤](audio.md)、[外部起動](../ui/external-launch.md)、[自動更新](../integration/portable-update.md)を参照します。
