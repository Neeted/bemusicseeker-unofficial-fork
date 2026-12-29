# LR2バックアップ

## 目的と適用範囲

起動時に選択されたLR2の設定・楽曲DB・スコアDBを保存し、世代を管理する契約を定めます。

## 用語

[共通用語集](../glossary.md)を参照します。

## 仕様

### 対象の選択

LR2連携の起動時に、設定フラグと元パスを `Backup.SaveSelectedBackupsWithResult` へ渡し、バックグラウンド処理の完了を待ちます。対象は `Target.Config`、`Target.SongDB`、`Target.ScoreDB` のフラグだけで選びます。

| 入力・状態 | 結果 |
| --- | --- |
| `Target.None`、対象コレクションがnullまたは空 | 保存しない。 |
| 空白パス、未選択対象の欠落 | 無視する。 |
| 選択した非空パスが一つでも欠落・消失、またはコピーエラー | 保存全体を失敗とし、保存先・選択対象と元例外を一度だけ局所診断に渡す。 |

起動側は警告をすべて通知し、`FailureException` があれば保存失敗を通知します。最適化の実行条件は通知と独立です。

### 保存と公開

保存先ディレクトリは既存のものに限ります。世代名は地域設定に依存しない `yyyy-MM-dd` です。形式が一致しても無効な日付なら保存失敗です。

ローカルの今日を一度だけ取得し、公開名と世代の判定に共用します。今日以前の世代で保存間隔（最低1日）と保持枠・削除を判定し、最新世代から間隔未満なら同日を含め上書きせず省略します。未来世代はその日まで対象外で、未来世代しかなければ今日を保存します。未来世代の内容・名前は変えず、警告や最終取得日時の保存も行いません。

すべての対象を、最終世代と同じ親の一意な作業ディレクトリへ、長いパスに対応した既存のファイル操作でコピーします。全コピー成功後だけ、上書きしない移動で日付世代として公開します。最終パスにファイル・ディレクトリが存在する場合は、競合先を保持して失敗とします。

コピーで各ディレクトリへ入る際は、その宛先の作成・内容列挙より前に属性を取得し、ディレクトリ再解析ポイント（ジャンクションなど）を拒否します。`Score` 自身と子孫を含み、リンク先の内外を解決せず、該当パスとリソース化した拒否理由で保存全体を失敗とします。属性取得の失敗もコピー失敗です。部分的なスキップや事前の全木検査は行いません。この拒否は共通 `CopyDirectory` の省略可能なオプションをバックアップだけが有効にし、他用途の既定動作は変えません。

公開前の失敗では `Saved=false` と主例外を返し、既存世代を変更しません。その保存で作った作業ディレクトリの削除は一度だけ試みます。存在確認または削除に失敗した場合は、その正確なパスを警告へ追加し、元の後片付け例外と処理段階を診断します。存在確認には失敗を保持する属性取得を使い、`FileNotFoundException` と `DirectoryNotFoundException` だけを不存在として扱います。同名のファイルは削除対象へ広げません。後片付けや任意診断の例外で主原因を置き換えません。

### 世代の整理と保証範囲

公開成功後に、古い日付世代から削除します。保持数 `genNum` は新世代を含み、最低1に補正します。一つの旧世代の削除失敗は他の旧世代の削除を止めず、失敗した正確なパスを警告と元例外の診断へ渡します。削除失敗と任意診断の失敗では `Saved=true`、`FailureException=null` を維持します。削除失敗や未来世代の保持により、保存先の総フォルダ数が設定数を超える場合があります。

残留した作業ディレクトリは世代に含めず、再利用や一括削除もしません。以前に作られた今日以前の日付世代は、作成元と内容に関係なく世代整理の対象です。このため、画面の保存先説明と日英マニュアルで、専用フォルダの指定とこの削除範囲を案内します。内容が不完全な旧世代の検出や移行は行いません。

保存成功はコピー呼出しの正常終了を示し、各DBが同一時点の内容であることやチェックサムの一致までは保証しません。再試行、全体の巻き戻し、復旧用の管理ファイル、属性の自動補正は行いません。通常ファイルのシンボリックリンク・ハードリンク、`Score` より上位の祖先、保存先・既存世代のリンク、処理中の外部差替えへの完全な防御は対象外です。互換API `SaveBackups` は主例外を再スローし、それ以外は `Saved` を返します。

### 公開後のDB最適化と任意診断

起動側は `Saved` が真（公開済み）のときだけ、選択済みの楽曲DB・スコアDBの最適化を準備します。スコアDBは `*.db` を再帰的に全件列挙してから最適化を始めます。この準備は保存対象の選別に使わず、準備・列挙の失敗を空一覧として続行しません。

`RebuildDatabase` は存在する対象を順に処理し、各DBで `VACUUM`、`REINDEX` の順に実行します。最初の失敗で停止し、正確なDBパスと元例外を診断して `false` を返します。列挙自体の失敗を、既に処理済みのDBの失敗として扱いません。

準備・列挙・実行の例外または `false` では、保存済み・最適化未完了の専用警告を一度返します。公開済みバックアップ、保存成功、世代削除の警告を保持し、再試行や巻き戻しは行いません。

例外の元原因と既知の対象パスは、`NLogWrapper` で局所診断します。`false` を受けただけの重複診断は行いません。ログの取得・出力の失敗はその場で抑止し、保存結果と通知を変えず、追加の診断・再通知・再試行を連鎖させません。

### 段階の通知

保存と最適化は、実行した段階だけの開始と終端（完了・失敗）を、実行順に任意の通知先へ渡します。段階は、コピー、公開、旧世代の整理、DBを開く処理、`VACUUM`、`REINDEX` です。DBの段階には、楽曲・スコアの種別、種別ごとの通番、ファイル名を添えます。削除する旧世代がなければ整理を通知しません。個々の旧世代の削除失敗は警告で扱い、整理の段階は完了とします。

保存を正常に省略した場合は段階を通知せず、対象なしと期限前を結果で区別します。起動側は同じ通知から[進捗の子行](../runtime/statusbar-progress.md#実行中の処理行)と[起動前半の性能記録](../runtime/startup.md#起動前半の処理区間)を作り、成功・省略・失敗のどれでも処理の終端で子行の消去を要求します。通知先の例外は抑止し、保存・最適化の実行、結果、警告を変えません。

## 実装とテストの対応

[`RecoveryScenarioTests.StartupBackup_PublishesAllScoreBeforeVacuum_AndKeepsTwoGenerations`](../../../tests/BeMusicSeeker.Scenarios.Tests/Recovery/RecoveryScenarioTests.cs) は、`full` プロファイルでの起動の代表です。実起動の保存終端後にConfig・SongDB・全Score subtreeの公開、新世代と最新旧世代だけの保持を独立に読みます。別player・深い子孫DB・非DBファイルを含むScore bytesを起動前manifestへ照合し、未使用pageのある子孫DBでVACUUM前コピーを識別します。最適化後sourceのschema・論理値を確認し、物理容量やbytesを固定しません。ConfigとSongDBは先行するschema準備・モデル構築を考慮し、全起動前bytes一致を要求しません。

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| DB整理の実VACUUM・REINDEX、schema・値と次保存の保全 | [`Backup.RebuildDatabase`](../../../BeMusicSeeker/Models/LR2/Backup.cs) | [`BackupTests.RebuildDatabase_PreservesRealSongAndScoreSchemaValuesAndAllowsNextSave`](../../../tests/BeMusicSeeker.Core.Tests/Settings/BackupTests.cs) は小さい実song・score DBの表・索引・値と対象外ファイルを保持し、整理後の次書込み・新readonly読戻しを確認する。DBの物理bytes・容量は固定しない。 |
| 選択済み対象の欠落・未選択対象・対象なし | [`Backup`](../../../BeMusicSeeker/Models/LR2/Backup.cs) | [`BackupTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Settings/BackupTests.cs) |
| 長いパス・コピー失敗・最終パス衝突・既存内容の保持 | [`Backup`](../../../BeMusicSeeker/Models/LR2/Backup.cs) | [`BackupTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Settings/BackupTests.cs) |
| 世代数・同日省略・作業領域の残留、削除失敗後の他世代回収 | [`Backup`](../../../BeMusicSeeker/Models/LR2/Backup.cs) | [`BackupTests.SaveBackupsWithResult_PruneFailureWarnsAfterSuccessfulPublication`](../../../tests/BeMusicSeeker.Core.Tests/Settings/BackupTests.cs) は最古世代の削除失敗後も他の旧世代を回収し、新世代バイト列・警告の正確なパス・保存成功を保持する。コピー失敗時の主原因、部分作業領域の回収と次の明示保存、欠落・公開先衝突の保証は同クラスの既存ケースへ分担する。 |
| 起動経路の実保存と最適化失敗の独立性 | [`StartupLibraryConstructionOwner.PrepareBackupAsync`](../../../BeMusicSeeker/ViewModels/Startup/StartupLibraryConstructionOwner.cs) | [`StartupLibraryFailureContractTests.PrepareBackupAsync_OptimizationFailurePreservesPublishedScoreBytesWithoutSaveFailureNotification`](../../../tests/BeMusicSeeker.Core.Tests/Startup/StartupLibraryFailureContractTests.cs) は正常な楽曲DBと、入れ子のコピー可能だがSQLite形式ではない `score.db` を選択し、実保存・再帰列挙・最適化失敗を通して公開bytes・元Score保持、専用警告一回と保存失敗通知なし、削除警告との共存を確認する。`PrepareBackupAsync_SuccessAndSameDaySkipDoNotWarn` は小さい実DBの正常保存と、同日保存済みの不正SQLiteの省略・内容保持・警告なしを確認する。 |
| 段階の通知の順序・終端・省略、通知先の故障の分離 | [`Backup`](../../../BeMusicSeeker/Models/LR2/Backup.cs)、[`BackupStageNotification`](../../../BeMusicSeeker/Models/LR2/BackupStageNotification.cs)、[`StartupLibraryConstructionOwner.PrepareBackupAsync`](../../../BeMusicSeeker/ViewModels/Startup/StartupLibraryConstructionOwner.cs) | [`StartupLibraryFailureContractTests`](../../../tests/BeMusicSeeker.Core.Tests/Startup/StartupLibraryFailureContractTests.cs) の `PrepareBackupAsync_SuccessAndSameDaySkipDoNotWarn` は公開・整理・`VACUUM` の前後の実状態と通知を照合し、期限前では段階がないことを確認する。`PrepareBackupAsync_OptimizationFailure...` は失敗した段階が一度だけ終端し後続がないこと、`PrepareBackupAsync_EmptyEffectiveRootExcludesOnlyScoreDirectory` は対象なし、`PrepareBackupAsync_InactiveBackupRecordsOnlySkipReason` は無効・単独動作を確認する。`PrepareBackupAsync_ThrowingObserversDoNotChangeResult` は進捗と性能ログの両方が毎回例外を投げても、成功とコピー失敗の結果・通知が変わらないことを確認する。 |
| 未来のみ・過去との混在、同日・間隔省略、無効日付 | [`Backup.SaveBackupsWithResult`](../../../BeMusicSeeker/Models/LR2/Backup.cs) | [`BackupTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Settings/BackupTests.cs) の未来世代テストは保持数0→1・1・複数で今日の保存、残る・削除する過去、未来内容保持と総数超過を確認する。同日・間隔ケースは未来を混在させ、無効日付は解析失敗と旧世代不変を確認する。 |
| Score自身・深い子孫の内向き／外向きディレクトリリンク、未選択と省略 | [`Backup`](../../../BeMusicSeeker/Models/LR2/Backup.cs)、[`LongPathFileSystem.CopyDirectory`](../../../BeMusicSeeker/Models/Utils/FileOperations/LongPathFileSystem.cs) | [`BackupTests`（Compatibility）](../../../tests/BeMusicSeeker.Compatibility.Tests/Settings/BackupTests.cs) の `SaveSelectedBackupsWithResult_DirectoryLinkFailsBeforePublication` は理由・パス、全体非公開、旧世代・リンク・先sentinel保持、stage回収を確認する。`SaveSelectedBackupsWithResult_DirectoryLinkDoesNotAffectSkippedOrUnselectedScore` は同日・間隔未到達とConfigのみ保存を別条件で確認する。[`LongPathFileSystemTests`（Compatibility）](../../../tests/BeMusicSeeker.Compatibility.Tests/FileOperations/LongPathFileSystemTests.cs) の `CopyDirectory_DefaultFollowsNonCyclicDirectoryLink` は既定コピーが非循環ジャンクションを辿る互換性を確認する。共通 [`DirectoryJunctionFixture.Run`](../../../tests/BeMusicSeeker.TestSupport/Files/DirectoryJunctionFixture.cs) がPowerShell 7による実junction作成・属性と参照先の確認・`OwnedProcess`の期限と全終端・リンク解除を所有し、ケースのTestWorkspaceが専有媒体を回収する。回収不能時は媒体を保持する。シンボリックリンク固有の差分は未自動確認。 |
| 専用保存先の説明と表示リソース | [`BackupSettingsPage`](../../../BeMusicSeeker/Views/Settings/Pages/BackupSettingsPage.xaml)、[`表示リソース`](../../../BeMusicSeeker/Properties/Resources.resx) | [`SettingsWindowPresentationTests.SettingsWindow_OperationAndPlayerDescriptionsAppearOnTheirOwningPages`](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingsWindowPresentationTests.cs) は実Backupページの保存先controlへの説明Bindingを確認する。辞書キー・書式・日本語全文一致は [`LocalizationResourceParityTests`](../../../tests/BeMusicSeeker.Core.Tests/Localization/LocalizationResourceParityTests.cs) に分担し、日英マニュアルの意味対応とリンク検証有効のHTML生成は文書検証で確認する。 |
| 後片付けの存在確認、保存失敗の主原因と対象・正確なDBパスの診断、NLogの故障の分離 | [`Backup`](../../../BeMusicSeeker/Models/LR2/Backup.cs) の `TryDeleteBackupDirectory` / `RebuildDatabase`、[`StartupLibraryConstructionOwner.PrepareBackupAsync`](../../../BeMusicSeeker/ViewModels/Startup/StartupLibraryConstructionOwner.cs) | 失敗結果から診断への受渡し、存在確認と削除の捕捉範囲、処理中DBパスの設定、ログ取得・出力の失敗後も本体結果を保持する制御を静的に確認する。最適化準備・途中列挙故障、全件実体化の先行、Saved判定後だけの準備、例外とfalseの警告合流、各ディレクトリの内容列挙前の属性確認、ログ故障の分離は静的確認へ分担し、自動故障注入は行わない。診断先やスコアDB列挙の故障は自動テストでは未確認。 |

## 関連資料

三表のSQLバックアップ・復元、値とSQLite型の往復は[プレイリスト保存](../playlist/storage-and-export.md#json出力sqlバックアップと復元)を参照します。

[起動](../runtime/startup.md)、[設定](../runtime/settings.md)を参照します。
