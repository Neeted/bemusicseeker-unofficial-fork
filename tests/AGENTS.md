# テストmoduleの作業指針

[ルート](../AGENTS.md)、[テスト設計](../devdocs/spec/development/test-authoring.md)、[検証](../devdocs/spec/development/testing.md)、[テストの実行基盤](../devdocs/spec/development/test-runtime.md)に従います。

6moduleはCore、Windows、Scenarios、Desktop.E2E、Compatibility、Performanceです。共通補助はTestSupportへ集約し、機能ごとのprojectや独自process hostを増やしません。Coreへ実Windowやprocess全体の設定変更を移しません。

各実行ケースはTestWorkspaceで可変ファイル領域を所有します。test/appの起動はOwnedProcessを使い、例外・取消を含めて全childと両pipeを回収します。Windowsはmodule全体のsession leaseを取得せず、実Activateを使うPlaylistLampViewerWindowManagerTestsが非UI側でケース前に取得し、Windowと開始済み処理の回収後に解放します。Scenarios・Desktop・Compatibility・Performanceは従来どおりmodule全体のsession leaseを維持します。

ケースの移動・置換ではCompile対象とprofileを一体で更新し、入力・期待結果・保証コメントを照合します。空moduleを成功dummyで埋めたり自動除外したりしません。標準入口の選択範囲と時間・結果の意味は[入口の説明](../tools/BeMusicSeeker.Verify/README.md)を参照します。

機能別ディレクトリへcaseと専用fixtureを置き、共通補助はTestSupportの既存境界を使います。追加・意味変更・置換は承認済みの独立判定基準で行い、元保証の後継を確認して不要な旧処理を除きます。ケースには条件・期待結果・検出する誤りが分かる日本語XMLコメントを付けます。

反復は対象moduleの直接MTP、通常コミット・dev統合はverify、公開候補はfullを使います。選択ゼロ・skip・回収失敗を成功にしません。Desktopの実入力はFullに含め、既存session leaseの下で単一workerが所有入力と資源の回収まで担当します。

テストを書く前に、操作の後に待つ対象と使う補助を[テストの完了条件と共通補助](../devdocs/spec/development/test-completion-points.md)で確認し、操作前の状態を[前提状態の確認](../devdocs/spec/development/test-authoring.md#前提状態の確認)に従って表明します。

UIスケジューラーの既定、ダイアログ窓口の注入、終端後の表示の表明は[画面テストの分離](../devdocs/spec/development/ui-test-isolation.md)の規則に従います。
