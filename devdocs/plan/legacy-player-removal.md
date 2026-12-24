# レガシープレイヤー連携の廃止

## 目的

uBMplay、BMIIDXView2015、LR2による一覧再生を v3.6.3.0 で廃止します。非推奨化と将来の削除の可能性は v3.6.0.0 のリリースノートで案内済みです。3方式のためだけにあるプロセス所有、ウィンドウの埋込み、設定ファイルの一時変更を取り除き、[既知の課題](release-follow-up-candidates.md)のうち3方式に固有の項目を解消します。

本書は未実装の計画です。現行の挙動は[再生パネル](../spec/ui/playback-panel.md)、[外部起動](../spec/ui/external-launch.md)、[設定](../spec/runtime/settings.md)を参照します。

## 確定した挙動

| 項目 | 廃止後の挙動 |
| --- | --- |
| 選べる再生方式 | 内蔵プレイヤー、mBMplay、任意の外部プレイヤー。この3方式の挙動は変えない。 |
| 3方式のどれかを選択中の既存設定 | 次の起動から内蔵プレイヤーを使う。mBMplayへは自動で移行しない。 |
| 3方式のパスが無効な既存設定 | 設定の不備として扱わず、利用開始を止めない。 |
| 利用者への通知 | リリースノートとマニュアルで案内する。起動時の通知は追加しない。 |
| 旧設定値 | 下記の8項目を設定ファイルから削除する。旧版へ戻した場合は再設定が必要になる。 |
| 任意の外部プレイヤーへの旧プレイヤーの登録 | 動作を確認していないため、代替手段として案内しない。 |

削除する設定は次の8項目です。`PortableSettingsProvider` の `ObsoleteSettingNames` へ加え、専用の移行処理は作りません。

- `uBMplayPath`、`UsePlayeruBMplay`
- `BMIIDXViewPath`、`UsePlayerBMIIDXView`
- `UsePlayerLR2body`、`LR2bodyResolution`、`LR2bodyWindowPlacement`、`IsSaveLR2bodyWindowPosition`

## 削除する範囲

| 領域 | 対象 |
| --- | --- |
| プレイヤー本体 | `uBMplay`、`BMIIDXView2015`、`LR2body`、`ExternalPlayerWaitPolicy`、`PlaybackExitEventArgs`。 |
| プロセスとウィンドウ | `ExternalPlayerProcessGateway.cs` の全型、`IExternalPlayerWindowHost` とその実装、`IExternalWindowPlayer`、`ExternalPlayerHwndHost`。 |
| 選択と生成 | `PlaybackPlayerKind` の3値、`PlaybackPlayerSelection` の旧フラグ、`StartupSettingsSnapshot` の3方式のパス、`ApplicationComposition` の生成分岐とプロセス窓口の注入。 |
| 起動時の接続 | `MainWindow` の親ホストの接続、`deferWindowHostAttachment`。`RequiredStartupUiApplying` は製品側の購読がなくなるため、イベントと起動時の呼出しも削除する。 |
| 再生パネル | 埋込み面、面の要求によるパネルの展開、HS UP／DOWN、Effect、1P/2Pの操作と `IBMSPlayer` の対応メンバー、`ExePath`。 |
| 設定画面 | 「プレイヤー (レガシー)」の節、参照操作、候補値、`SettingsDeficiencyField` の3値と検査。 |
| LR2設定XML | `Lr2ConfigOwner` の `PreviewScope` と一時値の重ね書き、`Lr2ConfigSnapshot` の窓・画面モード・音量の5値、`LR2Config` の対応する読み書き。 |
| 表示文言 | 3方式だけが使う文言を `Resources.resx`、`Resources.cs`、`lang/` の6言語から削除する。 |

## 残すもの

名前や配置から削除対象と誤りやすいものです。

| 対象 | 残す理由 |
| --- | --- |
| `Settings.uBMplayVolume` | 内蔵プレイヤーのマスター音量の保存先。改名は保存値の移行を伴うため、今回は行わない。 |
| `WindowPlacement`、`Win32WindowPlacementAdapter` | メイン画面とランプビューアも使う。`ExternalPlayerWindowHost.cs` から用途に合うファイルへ移す。 |
| `IsLR2PlayerRootPathValid`、`Error_InvalidLR2RootPath` | 一般ページのLR2ディレクトリの選択で使う。プレイヤー用と読める名前は用途に合わせて改める。 |
| `Lr2ConfigOwner` の保存・公開 | 検索ディレクトリの登録と、手動再読込み専用設定で使う。保存は常に正本の文書を書き出す形へ簡素化する。 |
| `LR2Config` の共通の整数読取り | `customfolder`、`titleflash`、`autoreload` で使う。 |
| 保存済みの `LR2RootPath` | LR2連携の環境設定。単独動作モードでも値を消さない。 |
| 一時停止、先頭戻し、早送り・巻戻し、Info | 内蔵プレイヤーで使う。 |
| 再生開始後の一覧へのフォーカス復帰 | 埋込み面とは別の契約として維持する。 |

## テストの扱い

| 保証 | 扱い |
| --- | --- |
| 3方式のプロセス、INI、XML、埋込み | 対象の機能とともに削除する。`ExternalPlayerProcessGatewayTests`（Core・Windows）、`Lr2PreviewOwnerTests`、`UbmplaySettingsTests`、`WindowsProcessProbe` の専用部分、専用の代替実装が該当する。 |
| 再生パネル共通の開始・停止・世代・終了通知 | 維持する。3方式や親ホストを準備に使うテストは、`IBMSPlayer` の代替か内蔵プレイヤーへ書き換える。 |
| ウィンドウ配置の変換 | `SavedWindowPlacementRestoreNormalizesFlagsAndSize` の保証を確認し、メイン画面に必要な部分を配置の変換側へ移す。 |
| LR2設定の正本の保存・公開 | 維持する。試聴の重ね書きを前提にする検証だけを削除する。 |
| 旧設定の削除 | `PortableSettingsMigrationTests` で8項目の削除と、`uBMplayVolume`・未知の項目の保持を確認する。 |
| 旧選択からの起動 | 3方式を選択した旧設定ファイルから、不備なしで内蔵プレイヤーが選ばれることを確認する。 |
| 必須起動処理の失敗 | `RequiredStartupUiApplying` で故障を注入するテストは、残る必須処理の境界へ移す。保証が既存テストと重なる場合だけ削除する。 |

最後の3行と、共通テストの置換は判定に関わるため、実装前に `test-contract-designer` へ設計を依頼します。

## 進め方

永続化した設定の削除、終了・解放の順序、保証を支えるテストの置換を含むため、重大変更として扱います。最終レビューは `critical-static-review` です。

全体を一つの実装単位とし、一つの作業ブランチで次の順に進めます。途中の段階で `dev` へ統合しません。各段階はビルドと対象moduleの局所実行を通してから次へ進めます。

1. 選択肢、設定、生成分岐、設定画面、表示文言を削除し、旧設定の扱いを確定する。
2. プレイヤー本体、プロセスとウィンドウの所有、起動時の接続を削除する。
3. `IBMSPlayer`、再生パネル、LR2設定の試聴用の処理を簡素化する。
4. 仕様、マニュアル、更新履歴、本計画と既知の課題を更新する。

統合前に `verify`、公開候補には `full` を実行します。

## 文書の更新

- 仕様: `playback-panel.md`、`external-launch.md`、`settings.md`、`file-dialogs.md`、`dialogs.md`、`audio.md`、`startup.md`、`shutdown.md`、`architecture.md`、`operation-concurrency-policy.md`、`lr2-song-db.md`、`test-runtime.md` の該当箇所と対応表。
- 利用者向け: マニュアル（日本語・英語）、v3.6.3.0 のリリースノート（日本語・英語）、画面内の更新履歴。選択中の利用者は内蔵プレイヤーに切り替わることと、別ウィンドウで再生する場合はmBMplayなどを選べることを記載する。
- マニュアル画像: `tools/BeMusicSeeker.ManualImages` の旧設定への代入を削除し、「再生」ページの画像があれば更新する。

[既知の課題](release-follow-up-candidates.md)からは、次を削除します。

- 「外部プレイヤー固有の試聴・再生」の節と、冒頭の「扱い」にある外部プレイヤーの記述。
- 「早送り・巻戻しの終端」。内蔵の終了操作は方向の状態を解除するだけで、重複しても再生状態を変えない。
- 「古い外部プレイヤー終了通知の所有者照合」。

## 完了条件

- 3方式を選ぶ入口、起動する経路、専用の設定・文言・テスト補助が残っていない。
- 旧設定ファイルから不備なしで起動し、内蔵プレイヤーを使う。マスター音量、mBMplayと任意の外部プレイヤーの設定、LR2連携の設定は変わらない。
- 内蔵、mBMplay、任意の外部プレイヤーの既存の再生契約と、LR2設定XMLの通常の保存が維持される。
- 静的レビューと `verify` の両方に合格する。
- 必要な契約を仕様へ反映し、本計画と[計画の一覧](README.md)の行を削除する。
