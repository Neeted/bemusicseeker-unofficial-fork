# テスト基盤の残課題

検証区分・期限・所有と回収・結果判定は[テスト検証](../spec/development/testing.md)、module選択と配布物の受渡しは[標準入口](../../tools/BeMusicSeeker.Verify/README.md)を正本とする。

## 追加速度目標

同じWindows環境で標準の `verify` を180秒以内、`full` を600秒以内にする。目標の対象は `summary.json` の `executionMs` とする。最初のテストプロセスの起動から、全プロセスの回収と結果の判定が終わるまでを測る。準備・ビルドを含む `totalMs` も併記する。

各profileで既存の保証、失敗条件、期限、必須シナリオを維持する。変更前後のTRXでケース名と実行回数を照合する。ケースを統合・移動する場合は、従来検出していた誤りをどのテストで検出するかを確認する。比較条件と報告方法は[テスト時間の短縮](../spec/development/test-runtime.md#テスト時間の短縮)に従う。

## 未実施条件

権限不足のシンボリックリンク11条件（重複フォルダの統合のリンク拒否の3条件と、統合候補一覧の安全性確認の2条件を含む）と入力不足の外部encoder 1条件は、合意どおり未実行・未成功として残す。必要な権限・入力が揃った時点で再開し、移行対応済みであることと実行成功を区別する。

## テスト側の改善候補

いずれも現行の検証を止めていない。着手時に現行ソースで到達を確認し、未確認の事象は仮説として扱う。

| 対象 | 内容 |
| --- | --- |
| [ApplicationScenarioControl](../../BeMusicSeeker/Runtime/ApplicationScenarioControl.cs) の `WaitForStartupAdditionalCompletionAsync` | 表示トークンだけを待つため、追跡対象外の起動後処理（遅延ランキング更新など）が実行中でも戻りうる。現状の呼出しでの到達は未確認である。採用時は、起動後処理の全体idleのTaskとの論理積で終端を判定する。 |
| 初期化完了直後に明示的なライブラリ操作へ進むWPF fixture | 実画面のfixtureは起動後処理の終端を待ってから操作へ進む。`SettingsWindowPresentationTests` の初期化完了直後に設定適用のスキャンへ進む経路は、同じ受付の競合で失敗する候補として未確認である。 |
| `UpdateMarkerReaderSharingTests` の更新ツール解決 | 更新ツールのDLLを `WindowsProcessProbe` のビルド出力内の固定パスから読む。更新ツールの解決をTestSupportへ集約する際に置き換える。 |
| Scenarios/Update の `UpdaterPackageSyncTests.WindowsGatewayCancelsAndPreparesNextUpdate` の間欠失敗 | 13回の実行で1回だけ失敗し、その後のFullでは再発していない。失敗時の症状は記録していない。再発時は期限延長や再試行ではなく原因を特定する。 |
