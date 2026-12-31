# ファイルとDBの整合

## 目的と適用範囲

ファイルシステムとSQLiteの両方を変更する処理について、保存前の保全、失敗の報告、保証しない範囲を定めます。操作の受付と反映順序は[ライブラリの変更](mutations.md)に従います。

## 用語

[共通用語集](../glossary.md)を参照します。コードの識別子は原表記を使います。

| 用語 | 意味 |
| --- | --- |
| 永続確定 | 対象のDBトランザクションが確定した状態。他の保存先や通知の成功までは意味しない |
| 補償 | 失敗した局所的な物理処理について、保全済みの情報を使って変更を戻す処理 |
| 確認候補 | 利用者が状態を調べるためのパス。存在や回復成功を保証するものではない |

## 仕様

| 操作 | 物理変更と保存の境界 |
| --- | --- |
| [フォルダ改名・ルート移動](mutations.md#実際の移動と診断だけの計画) | 停止前に確定した実際の移動元・先を物理処理とDBに共用する。診断計画を排他・変更対象へ戻さず、宛先を再正規化・再採番しない。成功分は同じ変更セッションに集約し、予期しない物理失敗でも確定済みの先行分と未処理の後続分を保持する。 |
| [登録ルートの保護](mutations.md#登録ルートの保護) | 登録BMSルート本体とその祖先を理由付きで別ルートへの移動対象から除き、物理配置・DB・登録を保持する。除外後に通常子を祖先へ集約し、成功した子だけを同じ変更セッションへ渡す。[対応表](mutations.md#実装とテストの対応)を参照。 |
| [登録ルート全体削除](mutations.md#登録ルートを含む全体削除) | 承認済み登録と物理削除の成功範囲から残存一覧を求め、共通保存主体へ渡す。登録の保存・公開とカタログの反映は互いの失敗で省略せず、物理成功件数と双方の原因を区別する。登録保存に失敗した欠落ルートは通常の事前検査で不備とし、自動解除・再作成・再試行しない。 |

### 保証の前提

外部ツールで譜面・資源を変更するときは、本アプリを終了し、次の起動前に変更を終える前提です。LR2・beatorajaの通常の成績記録は除きます。起動前の変更は通常走査で読み取り、アプリ自身の操作の整合性と安価な実行直前の存在確認等は維持します。観測後の外部変更への即時追従・完全回復は保証せず、監視・強制全走査・自動再試行は追加しません。

更新判定に用いる更新日時が同一なら、内容も同一として扱います。各機能がこの前提を覆し、ライブラリ・資源索引・保存ハッシュの整合性を局所的に再検証する設計は追加しません。

外部変更後の不足状態は、ライブラリのリロードで資源索引を更新し、その完了後に対象譜面を再スキャンして確認します。譜面本体が不変ならリロードだけでは保存済み保守値の全再評価を行わず、再スキャンだけでは資源索引を取り直しません。操作案内は[マニュアルのメンテナンスFAQ](../../../docs/manual.ja.md#メンテナンスの問題)を参照します。

保留候補・配置の追従と失効も、要求集合や事後のファイル存在から成功を推測せず、物理成功が確定した改名・移動・削除・統合の範囲だけをカタログ確定後に適用します。複数成功は一変更セッションにまとめ、失敗・未処理範囲の保留状態を保持します。状態遷移と確定DSTの優先は[変更操作](mutations.md#操作ごとの反映範囲)を正本とします。

ファイルシステムと複数のDBを、一つの原子的なトランザクションとして扱いません。各保存先の既存のトランザクション境界を維持し、一回の操作で確定した変更をまとめて渡します。アプリ内では同じ対象の書込みを排他しますが、外部アプリによる同時変更まで防止しません。

失敗は、原因、確認済みの成功、失敗対象、未処理対象を結果へ残し、利用者へ必要な案内を行います。診断を残すだけで通常成功にしません。ファイルが実内容の正本であっても、お気に入り、プレイリスト、導入情報など全てのDB情報を再生成できるとは限りません。

強制終了、電源断、媒体故障、外部変更による検査後の差替え、全ての通知先・診断先の停止に対し、完全な回復や必達の通知は保証しません。この非保証範囲を、アプリ自身が原因を隠す理由にはしません。

### 実行前の保全と確定

対象と実際の移動先を変更不能な計画として固定し、上書き先と型衝突を確認します。DBが書けることを確かめるための試験的な確定は行いません。

同じDBで一体に保存すべき行は一つのトランザクションで扱います。対象集合の一時表やSQL引数の分割は許容しますが、対象ごとに全体を読み直したり、同じ保存処理を繰り返したりしません。

不変な共通変更事実から、DB境界で保存行へ変換します。DB確定前に共通現在値を変更せず、確定後に共通現在値と派生索引を一回適用し、既存の排他を解放してから通知します。確定済みの事実を通知時に読み直しません。必須反映の失敗はDB確定前の失敗と区別し、保存を再実行しません。

カタログの確定、メモリ上の必須反映、補助的な公開を区別します。予期しない物理処理の失敗では安全に続けられない後続を止め、確認済みの成功集合に一回だけ確定を試みます。全体の巻戻し、DB処理の再実行、継続不能を永続化する新たな全体状態は追加しません。

### 重複する保留の登録整理

通常追加では、[物理範囲の整理](install-estimation.md#検出した物理範囲の保持)で完全に読めた旧群の複数削除と新単位の複数追加を、既存の変更セッションの一トランザクションへ集約します。入力回収を伴う`RemovePendingPackagesAsync`は使わず、DB成功後に状態を公開します。読取不完全な群は旧登録を保持し、独立正常群は処理できます。DB失敗では同じトランザクション内の全未確定登録を保全し、新集合や成功を公開しません。群別のセーブポイント・先行別確定は追加しません。

起動・全再初期化の保留復元は、初期のDBスナップショットから全対象を切り離した状態で取得・分類し、警告と完成集合を事前構築します。正常な不存在は整理候補とし、不正保存パスの既存処理による実失敗、アクセス・列挙・譜面読取失敗が一つでもあれば試行全体を破棄して全旧登録・既存一覧を保ちます。完成した場合だけ、捕捉した全生キーの完全一致差分と正規登録を既存一トランザクションで確定し、完成一覧を一度交換します。DB確定前の失敗は原因付き専用失敗として返し、確定後の同期・公開障害を復元の再試行へ再分類しません。

明示された一覧初期化は、導入全登録だけを一トランザクションで削除し、成功時だけ保留を空にします。DB失敗では全旧行と既存一覧を保ち、元入力・導入済み曲・他表を削除しません。管理入力の通常寿命は別とし、`RemovePendingPackagesAsync`の物理回収を流用しません。専用段階と失敗選択の接続範囲は[起動復元](../runtime/startup.md#導入とプレイリストの準備完了)に従います。

登録整理が未確定で物理成功もない段階の協調取消は、旧群と入力を保持します。読取り完了だけを永続確定と扱いません。同じ重複群に通常導入の物理成功が既にある場合は、成功結果記録と同群の残る全新保留を同じ変更セッションで確定します。独立した物理成功のない群は、他群の成功を理由に置換せず、取消で旧登録を保持します。消費済み範囲を覆う旧親を復活させず、未実行分を導入成功へ数えません。物理成功後のDB失敗は既存の確認候補と失敗結果記録を維持し、物理処理の全体ロールバックや登録だけの先行確定を行いません。

### 単一ファイルの置換

単一ファイルは同じ親ディレクトリの一意な一時ファイルへ全内容を書き、閉じてから公開します。既存ファイルは `File.Replace`、初回は `File.Move` で公開し、先に既存ファイルを削除しません。公開に失敗した場合は旧ファイルを保全し、一時ファイルの回収失敗で元の例外を置き換えません。永続的な回復日誌をこの規則のためだけに増やしません。

成功したTXT配置の親直下にある存続BMSは、追加譜面とは分けて同じsongトランザクション内でtxt列だけを更新します。最終配置の評価、共通現在値、保守後の全所属反映は[ライブラリ変更](mutations.md#譜面所有境界とtxtの局所反映)に従います。

### SQLiteの確定失敗

`SQLiteConnectionEx.Commit()` は基底の確定を一回だけ呼びます。`Busy` や `Locked` を再試行で隠しません。sqlite-netは確定失敗時に内部状態を変更して巻戻しを試みるため、二回目の `Commit` が何もせず成功したように見える経路を作りません。

`BmsLibraryDbGateway.ExecuteSongDbTransaction` は、処理本体または確定の例外に対して元の保存点への巻戻しを一回試みます。巻戻しの失敗は診断へ分離し、元の例外とスタックを維持します。既に成功した別のトランザクションまで未実行に戻ったとは報告しません。カタログの局所フォルダ保存は専用短命接続を所有し、`RAISE(ROLLBACK)` 後の失効保存点への巻戻しエラーでも元SQLite原因を保って接続を解放します。失効保存点だけを根拠に共有状態不整合とは扱いません。

SQLite ネイティブのbusy待機60秒とSQLの外側で再試行しない契約は[SQLiteの競合待機](../core/performance-and-scale.md#sqliteの競合待機)に従います。確定の再実行や、接続の管理状態を無視した別経路の保存は行いません。LR2楽曲チャンクの既存直接SQL巻戻しは保存の再実行とは区別し、SQLiteの実終端を確認します。安全な巻戻しと未解決状態、確定後の必須反映は[LR2同期](../integration/lr2-song-db.md#楽曲チャンクの確定と必須反映)に従います。

プレイリストのレベル上書きでは、負値を0とし、小数部を切り捨てます。元の値がInt32の上限を超える曲は既存のLEVELを保ちます。他の曲の処理は続けます。

プレイリストのレベル上書きは、既存の対象BMSの`song` 行の `level`だけをDBへ保存してから所有現在値へ反映します。後続行の更新または確定が失敗し、トランザクションが戻った場合は、DB・現在値・新たな表示投影を旧値に保ちます。失敗した要求値を次の明示操作へ混ぜません。対象外BMS、BMSON、未登録行と他の列は変更しません。取消・おすすめ表の拒否・Busyの非受付でも保存しません。

### 局所的なファイル処理と補償

パッケージの物理処理では、上書き保護が必要な範囲に限り、一時配置とバックアップを保持します。準備中に失敗した場合は、同じ計画に基づいて公開済みのファイルを戻し、バックアップを復元する補償を一回だけ試みます。一時領域とバックアップは同じ対象を管理する処理が所有します。

補償にも失敗した場合は `ManualRecoveryRequired` を残し、入力元、バックアップ、一時配置、確認候補を保全して操作を止めます。回収、再帰的な補償、処理の再実行で証拠を失わせません。

退避した既存宛先を復元できなかった事実は、私有の一時配置の回収失敗と区別して `HasUnrestoredExistingDestination` に残し、操作全体の結果へ引き継ぎます。既存宛先が未復元なら通常利用へ戻さず、当該操作の開始済み処理と受付・排他の終端後に[最終終了](../runtime/shutdown.md#既存宛先の復元不能による終了)へ進みます。`ManualRecoveryRequired` だけを終了の条件にはしません。

一括処理の途中でこの危険が判明しても、それ以前に正常に物理処理できた対象だけは一度保存します。失敗対象と未処理の後続は採用せず、入力と保全物を残して終了します。先行成功の保存・後片付けで、未復元の事実を消しません。操作全体の巻戻しや保存の再実行は行いません。

物理準備が成功した後のセッション確定失敗を、物理処理の失敗へ戻して補償しません。永続確定後は補償せず、入力元の後片付けも永続確定より前には行いません。

| 結果 | 扱い |
| --- | --- |
| 物理準備の失敗 | 確認できる局所補償を一回試み、元の失敗を保持する |
| 補償の失敗 | 手動確認が必要な状態と確認候補を残す。入力や保全物を回収しない |
| カタログの確定失敗 | 準備済みの物理変更を保持し、成功公開しない。全体補償や再実行をしない |
| 確定後の必須反映失敗 | `DurableFinalizationFailed` として永続確定を保持し、完全成功の公開を止める |
| 後片付けだけの失敗 | `CompletedWithCleanupFailure` として確定成功を保持し、警告する。新たな導入を始めない |

必須反映と後片付けの両方に失敗した場合は、両方を保持します。必須反映の失敗を単なる後片付け警告へ格下げしません。局所的な `FileDbMutationReceipt` と、操作全体の `LibraryMutationSessionReceipt` は混同しません。

導入のカタログ確定・局所的な物理完了後に導入先の列挙か逆引き索引反映で例外が出た場合も、必須反映失敗です。

- セッションの `FinalizationFailure` に実原因を残し、`DurableCommit`・`HasRequiredFailure`・`HasDurableFinalizationFailure` を `true` にします。確定対象、確認候補、発生済みの後片付け失敗、変更済みのファイル・DB・現在値を保持します。
- 依存する必須保守・集合状態反映と完全成功の公開を止め、補償・物理処理の再実行・再確定はしません。
- `TryBuildFromRoots` が `false` を返す不完全走査はスキップし、性能警告の診断先だけの失敗は必須反映失敗にしません。

#### 失敗地点と保全するもの

矢印はパッケージの局所的な物理準備から確定へ進む順序と、失敗地点ごとの扱いです。物理成功分は一操作の変更セッションへ集約し、パッケージごとに確定しません。操作全体の結果状態を網羅する状態図ではなく、各失敗を一つだけ選ぶものでもありません。

```mermaid
flowchart TB
    Prepare["局所的な物理準備"] -->|成功分| Collect["一操作の成功集合へ集約"]
    Collect --> Commit["セッション確定を一回試みる"]
    Prepare -->|失敗| Compensate["局所補償を一回試みる"]
    Compensate -->|成功| Failed["元の物理失敗を保持"]
    Compensate -->|失敗| Manual["手動回復が必要：入力・保全物を残す"]
    Commit -->|失敗| Keep["準備済み物理変更を保持：全体補償・再実行なし"]
    Commit -->|永続確定成功| Finalize["必須反映と規定の後片付け"]
    Finalize -->|両方成功| Complete["正常完了"]
    Finalize -->|必須反映失敗・後片付け成功| FinalizeFailed["必須反映失敗：完全成功にしない"]
    Finalize -->|必須反映成功・後片付け失敗| CleanupFailed["後片付けのみ失敗：確定成功を保持・警告"]
    Finalize -->|両方失敗| BothFailed["必須反映失敗＋後片付け失敗：両方保持"]
```

必須反映と後片付けの両方が失敗したときは、必須反映失敗に後片付けの失敗も保持します。永続確定後の失敗から補償へ戻る矢印はありません。確定前の失敗でも、既に成功した別の保存先まで戻ったとは保証しません。

[資源索引への反映](mutations.md#資源索引への反映)に必要な列挙は必須反映です。falseや不完全結果も既存の `FinalizationFailure` とし、例外では元原因を保持します。同じセッションの配下変更や祖先項目の部分結果を先行公開せず、旧スナップショット・六分類・逆引き・世代を保ちます。成功済みファイルと確定DB・成功集合は保持し、巻戻し、永続修復状態、予約や再試行を追加しません。外側の祖先に影響しない導入先・統合先の任意の列挙だけは、失敗しても見送ります。

### 型衝突の拒否

上書き許可は、ファイルとディレクトリの種類を変更する許可ではありません。最初の変更前に計画全体を検査し、個々のバックアップ直前にも種類を再検証します。削除だけの操作はこの上書き検査とは区別します。

導入では既存の採番・重複判定・対象除外を先に行い、決定した実際の導入先全体を読み取り専用で検査します。事前の拒否では入力元、導入先、DB、保留状態を保持し、成功件数に含めません。独立した後続パッケージは処理できます。リソース名を新たに変更して衝突を回避する機能は追加しません。

[保護資源の採番](drop-install.md#導入後の入力の寿命)では、後続の通常先・必要ディレクトリも含め、型検査と計画で同じ候補・実宛先を使います。空き名の制約と実最終先の重複検査は区別し、予約だけで実ファイルの衝突や同内容とはみなしません。同内容で省略した実体を終端まで保ち、確定前の入力元削除や新しい巻戻しは行いません。

同内容の宛先の再利用は、ディレクトリに記録された実名の拡張子が希望と一致する場合だけです。例えば短縮名が `.bms` でも実名が `.bmsbackup` なら元譜面を有効な拡張子の空き連番へ配置します。手動の無効化、同梱ファイルの保護採番、取り込み時のサブフォルダ譜面の整理に共通です。

フォルダ統合は一つの対象として全体を検査し、一部分だけを統合してから通常の拒否にしません。実行中の再検査で失敗した場合は物理処理・補償の結果として扱い、内部例外の型だけを見て無害な事前拒否へ置き換えません。

### 入力元の後片付け

`PackageSourceCleanupPolicy` は操作開始時の設定を固定して各変更へ渡します。実際に移動・消費した入力は設定が無効でも回収しますが、追加の残存物削除とは区別します。`delete_parent` は調べる範囲であり、再帰削除の許可ではありません。入力元と導入先が同じ、または包含関係にあるディレクトリ導入は変更前に拒否します。

`DeleteVerifiedResidualContents` では、本人のパッケージ内で[不要ファイルの除外](drop-install.md#不要ファイルの除外)に該当した原本を追加削除の対象に含めます。親へ広げた調査範囲にはこの例外を適用しません。別保留の保護は除外対象にも適用します。追加削除できるのは、除外対象以外の全残存候補をBMS・BMSONとして読め、ハッシュを確認でき、各候補に次のいずれかの裏付けがある場合だけです。入力元自身や未実行の予約は根拠にしません。

| 裏付け | 確認方法 |
| --- | --- |
| 今回の確定先 | 同じ計画で移す譜面のハッシュと照合。 |
| 削除範囲外の既所持コピー（同じ操作で先に配置成功した譜面を含む） | 所持索引から同じハッシュの譜面パスを引き、実ファイル一件の存在を確認。DB上の所持だけでは不可。 |

除外対象以外に未所持・非譜面・確認不能・未承認の所持実体が一つでもあれば、除外対象を含む追加削除を見送り、導入本体の移動・入力消費・確定は続けます。フォルダ統合で移動対象から除く譜面にも同じ確認を行い、確認できなければ[統合自体を物理変更前に見送ります](duplicate-files.md#最後のコピーの保護)。

推定先導入では[初期検出した物理範囲](install-estimation.md#検出した物理範囲の保持)を維持します。計画準備時に全保留を一度列挙し、要求開始時の本人識別・元入力パス・範囲種別を操作中だけ保ちます。参照範囲は単体ならファイル完全一致、ディレクトリなら本体と要素境界付きの配下で、`delete_parent` では広げません。

別保留（選択した後続や導入先なしで見送るものを含む）の参照が一つでも残存候補にあれば追加整理全体を見送り、本人の通常移動・入力消費・確定は続けます。捕捉後のパスや実在を再確認せず、全件成功後も再計画しないため、未登録の既所持残存物が残る場合があります。別保留の同時削除、全所持走査、索引・保護台帳の追加、自動再試行は行いません。

統合は `MergeOwnedSourceContents` により所持済みの入力元も回収できますが、残るコピーの確認は必要です。ディレクトリは空になった範囲だけを深い順に削除します。判定に使う所持ハッシュと、独立した残存コピーのパスは分けて確認します。

複数の重複グループを一回で統合する[一括整理](duplicate-files.md#最後のコピーの保護)では、所持ハッシュと独立した残存コピーのパスのどちらにも、全予定移動元（拒否・未処理・失敗になるグループの移動元を含む）の配下を除いた確定済みの所持と、同じ操作で配置に成功した譜面だけを使います。別の移動元の未確定の譜面を、残るコピーの根拠にしません。

### 回復操作

再実行は現在の対象、識別条件、承認、排他を取り直した新しい要求として扱います。不明な存在状態を「存在しない」と見なしません。再生成可能な情報だけを、入力が揃った場合に再構築します。

走査結果が0件だったことを根拠に既存DBを一括削除する保護解除は行いません。最後のファイルを削除した場合も、再起動だけで全てのDB情報が回復するとは保証しません。画面に存在しない回復操作や、自動的な全体修復を案内しません。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 資源索引への反映に必要な列挙の失敗と旧スナップショットの保持 | `LibraryMutationSession`、`LibraryResourceIndexOwner.ApplyFolderChanges` | [`BmsLibraryFolderRenameRefreshTests.FolderMutation_RequiredAncestorFailureKeepsDurableFilesystemAndPriorIndex`](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/BmsLibraryFolderRenameRefreshTests.cs) が、移動先の列挙がfalse・不完全・取得例外の場合の実ファイル・DB・成功集合と旧スナップショット世代の同時保持を確認する。最後の譜面の削除・フォルダ削除の直前・統合元の残存での失敗と、任意の列挙の見送りは [`LibraryMutationResourceIndexTests`](../../../tests/BeMusicSeeker.Core.Tests/Resources/LibraryMutationResourceIndexTests.cs) の `RequiredEnumerationFailure_KeepsPriorIndexAndCommittedChange` と `OptionalMergeDestinationFailure_SkipsOnlyTheNewEntry`、後続の差分の入力の失敗時の非公開は [`LibraryResourceIndexOwnerTests.ApplyFolderChanges_LateDeltaEnumerationFailureKeepsPriorSnapshot`](../../../tests/BeMusicSeeker.Core.Tests/Resources/LibraryResourceIndexOwnerTests.cs) が分担する。 |
| 実移動の確定、診断計画の非混入、部分失敗 | `FolderMoveBatch`、`LibraryMutationSession` | `FolderAutoRenameWorkflowOwnerTests.PreparedAutoRename_UsesPhysicalTargetsForAdmissionAndPlaybackStop` と `BmsLibraryFolderRenameRefreshTests.AutoRenamePreparedPlans_DiagnosticsDoNotBlockDisjointPhysicalMoves` が実ファイル/SQLiteの接続と非対象の保全を、`ApplyAutoRenamePlans_UnexpectedMoveFailureCommitsConfirmedPrefixAndStopsSuffix` が部分失敗を確認する。 |
| 後続通常先を保つ保護採番と確定後の消費 | `BmsLibraryPackageInstallService`、`FileDbMutationExecutor` | `BmsLibraryPackageInstallServiceTests.InstallPendingPackages_ProtectedNamesPreserveWholeBatchAndStoredPendingRemoval` は独立先行成功と衝突パッケージを一変更セッションへ通し、実バイト列・song・導入表・所持/保留・受付終端を確認する。`MovePackageFilesWithReceipt_SmartSameComponentDeletesSourceDuringFinalize` は通常同等と実在suffix同内容を永続確定後だけ消費する。正逆/3拡張子/親ディレクトリの条件は[導入の対応表](drop-install.md#実装とテストの対応)へ分担し、型衝突・確定失敗・回収の既存系列を維持する。 |
| 残存物の追加削除を実ファイルの裏付けに限る | `BmsLibraryPackageInstallService.TryBuildVerifiedResidualCleanupFiles`、`IInstalledChartLookupIndex.GetPathsByPrimaryHash` | `BmsLibraryPackageInstallServiceTests.MovePackageFilesWithReceipt_RetainsResiduals_WhenIndependentOwnershipHasNoActualFile` は、独立した所持がDB上だけ（実ファイル欠落）なら残存物と元の親を残して導入は成功し、欠落と実在が混ざる場合は候補の順序によらず削除することを確認する。`InstallPendingPackagesToEstimatedDestinations_MixedPackageSourceCleanupHonorsSetting` は、所持側の実ファイルが欠落した混在パッケージで、新しい譜面を導入しつつ所持済み側の元ファイルと元フォルダを残すことを確認する。フォルダ統合の見送りは[重複整理の対応表](duplicate-files.md#実装とテストの対応)が分担する。 |
| 保留候補・配置へ成功範囲だけを一変更セッションで反映、失敗・未処理・名前の先頭が共通な兄弟を保持 | `LibraryMutationSession`、`LibraryInstallDestinationChange`、`PackageStateMutationApplier.ApplyPackageReferenceFacts` | [`BmsLibraryFolderRenameRefreshTests.ApplyAutoRenamePlans_UnexpectedMoveFailureCommitsConfirmedPrefixAndStopsSuffix`](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/BmsLibraryFolderRenameRefreshTests.cs) が実ファイル/SQLiteの先頭から成功した部分だけの候補追従、`OwnedChartCollectionLibraryMutationTests.RemoveLibraryCharts_PublishesOneResourceGenerationForConfirmedFoldersOnly` が実削除APIの成功範囲だけの候補失効・確定DST解除を確認する。状態遷移の条件表は[変更操作の対応表](mutations.md#実装とテストの対応)へ分担する。 |
| 保留復元全体の確定・明示Resetと通常導入の部分成功の分離 | `BmsLibraryInitializationService.LoadInstallTable`、`PackageLifecycleOwner`、`BmsLibraryDbGateway` | `BmsLibraryInitializationInstallTests.ReloadInstallTable_IncompleteRestoreKeepsAllRowsAndExistingCollections`が重複群/孤立ファイルの読取りロックと正常群・別名・不存在の混在で全旧行/一覧/バイト列保持を、`ReloadInstallTable_InvalidStoredPathKeepsEveryRowAndExistingCollection`が不正保存パスの実失敗と全旧行保持を、`ReloadInstallTable_NormalizationDatabaseFailureKeepsRowsAndStopsBeforePublication`がINSERT後の中断を確認する。`ResetPendingPackages_ChangesOnlyInstallAfterAtomicSuccess`は実管理ルートと導入済曲を含む保持・最後のDELETE後の中断を、`ReloadInstallTable_CommittedPublicationFailureIsNotRestoreFailure`は確定後公開失敗の区別を分担する。実Libraryの`PendingRestoreStage_AwaitsRequiredPublicationBeforeReadiness`と`PendingRestoreStage_PropagatesPublicationFailureAfterCommit`が必須通知の非同期待合せ・今回Ready・確定後の故障・拒否を確認する。通常の`ApplyPendingPackageMutationDelta_NormalizationUsesOneTransactionBeforePublication`と`ProductionImport_SplitOverlapCommitsPhysicalPrefixAndRemainingUnitsOnCancellation`、既存ForceInstallの物理成功の先頭部分と未処理の後続部分・結果記録は維持する。 |
| 物理成功と登録保存・カタログの独立回収 | [`LibraryChartRemovalOutcome`](../../../BeMusicSeeker/Models/BmsLibraryInternal/FileOperations/LibraryChartRemovalOutcome.cs) | `OwnedChartCollectionLibraryMutationTests.RemoveLibraryCharts_RegistrationAndCatalogFinalizeIndependently` が4終端を実ファイル/SQLite/configで、`LibraryChartRemovalReportTests` と選択のワークフローの報告接続が両原因と物理件数の保持を確認する。 |
| 原子的な単一ファイルの公開と失敗時の保全 | [`AtomicFileWriter`](../../../BeMusicSeeker/Models/Utils/FileOperations/AtomicFileWriter.cs) | [`AtomicFileWriterTests`](../../../tests/BeMusicSeeker.Core.Tests/FileOperations/AtomicFileWriterTests.cs) |
| SQLiteの確定と巻戻し、元の例外の保持 | [`SQLiteConnectionEx`](../../../BeMusicSeeker/Models/LR2/SQLiteConnectionEx.cs)、[`BmsLibraryDbGateway`](../../../BeMusicSeeker/Models/BmsLibraryInternal/BmsLibraryDbGateway.cs) | [`SQLiteProviderRuntimeTests`](../../../tests/BeMusicSeeker.Core.Tests/Runtime/SQLiteProviderRuntimeTests.cs)、[`CatalogMutationOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/CatalogMutationOwnerTests.cs)。`SQLiteConnectionEx_CommitBusyRemainsFailureAndRollsBackUncommittedChanges` は`DELETE` ジャーナルの読取りトランザクションで確定時に `Busy` を発生させ、失敗・未確定行不在・先行行保持・次の明示トランザクションを確認する。`ApplyLr2NormalFolderSync_RaiseRollbackKeepsPrimaryFailureAndAllowsNextExplicitSave` は通常フォルダ（`type=1`）の保存中に実際の `ROLLBACK` トリガーで元SQLite原因・未変更DBと現在値・接続解放後の次の明示保存を確認する。生値読取りの`step`／`finalize`と元原因は既存SQLiteケースが分担する。 |
| 表レベルのDB先行確定と失敗値の非混入 | `CatalogMutationOwner.ApplyPlaylistLevelRows`、`BmsLibraryDbGateway.UpdateSongLevels` | [`CatalogMutationOwnerTests.ApplyPlaylistLevelRows_RethrowsAndPublishesFailureFact`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/CatalogMutationOwnerTests.cs) は後続UPDATE失敗と実Commit Busyで複数行のDB・所有現在値・新しい表示投影を旧値に保ち、別の明示保存へ失敗値を混ぜない。成功時の対象BMSの `level` だけの変更と対象外BMS・BMSON・未登録行の保全は [`BmsPlaylistMigrationAndRegistrationTests.PlaylistTableLevelOverwriteWorkflow_UpdatesOnlyExistingSongLevel`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistMigrationAndRegistrationTests.cs)、取消・おすすめ表拒否は `PlaylistWorkspaceActionWorkflowTests.PlaylistTableLevelOverwriteWorkflowOwnsRecommendationAndConfirmation`、Busyの値保全は `BmsLibraryLr2SongDbSyncTests.PlaylistTableLevelOverwriteWorkflow_PresentsBlockedWarningWithoutLibraryDialog` が分担する。 |
| 一時配置・バックアップ・一回限りの補償 | [`ResilientFileMutationService`](../../../BeMusicSeeker/Models/Utils/FileOperations/ResilientFileMutationService.cs) | [`ResilientFileMutationServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/FileOperations/ResilientFileMutationServiceTests.cs) |
| 別ボリュームへのファイル上書き・長い宛先へのディレクトリ移動・既存先統合・上書き禁止 | [`ResilientFileMutationService`](../../../BeMusicSeeker/Models/Utils/FileOperations/ResilientFileMutationService.cs) | [`ResilientFileMutationServiceTests`（Compatibility）](../../../tests/BeMusicSeeker.Compatibility.Tests/FileOperations/ResilientFileMutationServiceTests.cs) の `MoveFile_CrossVolumeOverwriteCopiesAndDeletesSource`、`MoveDirectory_CrossVolumeCreatesLongDestinationAndDeletesSource`、`MoveDirectory_CrossVolumeOverwritesExistingDestinationByMerging`、`MoveDirectory_CrossVolumeOverwriteFalseExistingDestinationThrowsAndPreservesBothSides` は実ボリュームのGUIDが異なる明示入力で内容・入力元削除または両側保持を確認する。 |
| 既存宛先の未復元と私有回収失敗の区別、成功分の保存と終了 | [物理境界](../../../BeMusicSeeker/Models/BmsLibraryInternal/FileOperations/FileDbMutationBoundary.cs)、[セッション](../../../BeMusicSeeker/Models/Library/BMSLibrary.LibraryMutationOwner.Session.cs)、[保留操作](../../../BeMusicSeeker/ViewModels/Install/PendingPackageWorkflowOwner.cs)、[重複統合](../../../BeMusicSeeker/ViewModels/Maintenance/DuplicateMaintenanceWorkflowOwner.cs) | [物理処理テスト（Core）](../../../tests/BeMusicSeeker.Core.Tests/FileOperations/ResilientFileMutationServiceTests.cs)で補償成功・既存宛先復元不能・私有一時物残留を区別する。[保留操作テスト（Core）](../../../tests/BeMusicSeeker.Core.Tests/Install/PendingPackageWorkflowOwnerTests.cs) / [保留操作テスト（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Install/PendingPackageWorkflowOwnerTests.cs)と[重複統合テスト（Core）](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/DuplicateMaintenanceWorkflowOwnerTests.cs) / [重複統合テスト（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Maintenance/DuplicateMaintenanceWorkflowOwnerTests.cs)で実ファイル・SQLiteの結果、先行成功だけの一回保存、保全物と当該処理の終端後の終了接続を確認する。`ManualInstallPackagesAsync_UnrestoredDestinationCommitsPrefixAndExitsAfterOwnedTerminal` は同じ推定先へのA成功・Bの公開と復元失敗・C未着手を通し、AのDB・現在値、Bの復旧用退避、Cの保留・元のバイト列・全譜面の導入先・未処理記録を保つ。導入済みだけの資源上書きの別経路は既存caseが分担する。 |
| 推定先導入で別保留の元入力を保護 | `BuildEstimatedInstallBatchPlan`、`PendingInstallInputProtection`、`TryBuildVerifiedResidualCleanupFiles` | [`BmsLibraryManagedArchiveInstallTests.cs`](../../../tests/BeMusicSeeker.Windows.Tests/Install/BmsLibraryManagedArchiveInstallTests.cs) の `InstallPendingPackagesToEstimatedDestinations_SplitZipKeepsOtherPendingInput` はZIP内子フォルダの通常取込み後のaのみ要求・a/b要求で、aの元消費とバイト列・song DB・所持・導入済み表示、bの入力バイト列・保留・導入行・独立所持コピーを確認する。`MovePackageFilesWithReceipt_DeletesParentDirectory_WhenOnlyInstalledChartsRemain` は参照なし・別単体完全一致・別ディレクトリ配下・名前の先頭が共通な兄弟で通常消費と追加整理全体の分岐を実結果記録/ファイルで確認し、`BuildEstimatedInstallBatchPlan_FiltersCandidatesWithoutReservingUncommittedHashes` は一回列挙・未確定ハッシュの非予約・無先行警告変更を確認する。設定OFF、未所持・非譜面・確認不能・削除範囲内所有実体と独立コピーの要件、確定失敗・通知は既存Install系列へ分担する。通常取り込みの初期単体範囲からの自動継続、同／別宛先×元削除設定と後続の明示子導入は[推定の対応表](install-estimation.md#実装とテストの対応)の `AutomaticContinuation_PreservesDetectedFileScopesAndChildPending` が分担する。型衝突・取消・確定失敗・先行成功の保持は同表と本表の既存導入系列で確認する。 |
| 導入と統合の型衝突、確定失敗、後片付け | [`BmsLibraryPackageInstallService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Install/BmsLibraryPackageInstallService.cs)、[`LibraryMutationOwner`](../../../BeMusicSeeker/Models/Library/BMSLibrary.LibraryMutationOwner.cs) | [`BmsLibraryPackageInstallServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Install/BmsLibraryPackageInstallServiceTests.cs) / [`BmsLibraryPackageInstallServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Install/BmsLibraryPackageInstallServiceTests.cs)、[`BmsLibraryDuplicateServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/BmsLibraryDuplicateServiceTests.cs) / [`BmsLibraryDuplicateServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Maintenance/BmsLibraryDuplicateServiceTests.cs) |
| 導入の走査・逆引き反映と永続確定後の必須反映失敗 | [`LibraryMutationSession.Commit`](../../../BeMusicSeeker/Models/Library/BMSLibrary.LibraryMutationOwner.Session.cs) | 走査・索引反映の例外を結果記録へ保持し、依存する必須後処理を止める制御は静的に確認する。この二つの例外経路は自動テストでは未確認。[`BmsLibraryPackageInstallServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Install/BmsLibraryPackageInstallServiceTests.cs) / [`BmsLibraryPackageInstallServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Install/BmsLibraryPackageInstallServiceTests.cs) の `UsesPreflightDestinationAndWarmDelta` を含む通常・推定・強制導入ケースは正常な逆引き差分と一回の確定を、[`BmsLibraryLr2SongDbSyncTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Lr2/BmsLibraryLr2SongDbSyncTests.cs) / [`BmsLibraryLr2SongDbSyncTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Lr2/BmsLibraryLr2SongDbSyncTests.cs) の `InstallPendingPackages_RollsBackNormalFolderBatchAndKeepsCatalogCommit` は別の必須反映失敗で永続確定の保持を確認する。 |
| 異常結果の分類と解放後の表示 | [`FileDbMutationReport`](../../../BeMusicSeeker/ViewModels/ChartOperations/FileDbMutationReport.cs) | [`FileDbMutationReportTests`](../../../tests/BeMusicSeeker.Core.Tests/ChartOperations/FileDbMutationReportTests.cs)、[`PendingPackageWorkflowOwnerTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Install/PendingPackageWorkflowOwnerTests.cs) / [`PendingPackageWorkflowOwnerTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Install/PendingPackageWorkflowOwnerTests.cs)、[`PackageInstallWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Windows.Tests/Install/PackageInstallWorkflowOwnerTests.cs)、[`SelectedChartMutationWorkflowOwnerTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/ChartOperations/SelectedChartMutationWorkflowOwnerTests.cs) / [`SelectedChartMutationWorkflowOwnerTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/ChartOperations/SelectedChartMutationWorkflowOwnerTests.cs) の `DeleteAsync_ReportsCatalogFailureAfterReleaseAndRetainsFacts`（表示成功／例外）は、報告時の再受付、操作中表示の終了、元の結果の保持を確認する。通知ごとの分担は[変更操作の対応表](mutations.md#実装とテストの対応)を参照する。 |
| 空の走査結果と既存データの保全 | [`BmsLibraryInitializationService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Startup/BmsLibraryInitializationService.cs) | [`BmsLibraryInitializationFileScanTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Startup/BmsLibraryInitializationFileScanTests.cs) / [`BmsLibraryInitializationFileScanTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Startup/BmsLibraryInitializationFileScanTests.cs) |

## 関連資料

[変更操作](mutations.md)、[パスとファイルI/O](../core/path-length-and-io.md)、[操作単位の設計判断](../../decisions/library-mutation-session.md)を参照します。
