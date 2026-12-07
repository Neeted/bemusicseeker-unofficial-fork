# プレイヤー連携設定とBMZ Playerのスコア・プレイログ対応

## 目的と現状

ライブラリの構成とプレイヤー連携の設定を分け、LR2・beatoraja・BMZ Playerから一つの取得元を選んで、通常一覧、プレイリスト、プレイログ、ランプビューアに反映する。BMSとBMSONは共通のChartとしてスコアを照合する。

現在は「一般」にライブラリ構成とプレイヤー連携が並び、`UseBeatorajaScoreDb` のONでbeatoraja、OFFでLR2を選ぶ。通常一覧だけがBMSONを一律にスコアなしとしており、プレイリストでは同じ所持BMSONのbeatoraja成績を照合できる。[一般設定の画面定義](../../BeMusicSeeker/Views/Settings/Pages/GeneralSettingsPage.xaml)・[譜面モデル](../spec/library/chart-model.md)・[現行のプレイログ](../spec/playlist/play-history.md)

BMZ側の調査基準はv0.5.5直後の [`68320d6f`](https://github.com/hyrorre/bmz-player/tree/68320d6f1a215ccc964ea14b92de7ffe70330c43)。BeMusicSeekerがBMZのローカルデータを読み取り専用で参照する。対象は保存済み成績と履歴で、BMZの起動連携、外部IRとの通信、BMZへの書込みは範囲外とする。

## 設定画面と既存設定の移行

「一般」の次に「プレイヤー連携」を追加する。一般には、言語、動作モード、LR2ディレクトリとその詳細（`song.db`・設定XML）、BMSディレクトリを置く。移動の先頭は「LR2 song.db データを再同期」とする。

| 新画面の上からの順序 | 設定・操作 |
| --- | --- |
| スコア・プレイログの取得元 | LR2、beatoraja、BMZ Playerのラジオボタン。同じ選択を通常成績と履歴に使う。 |
| LR2 | `song.db` の手動再同期、プレイログ記録用スキーマの状態・導入・修復。利用可否はLR2連携環境で判定する。 |
| beatoraja | ルート、プレイヤー、派生パスの詳細、難易度表URLの取込、BMT出力関連を移す。従来のスコア読込チェックは先頭の選択へ統合する。 |
| BMZ Player | データフォルダとプロファイルを選び、詳細に解決したスコアDBの場所を表示する。 |

- 新しい取得元設定が未保存の既存環境は、旧設定のONをbeatoraja、OFFをLR2へ移す。新規環境の初期値もLR2とする。旧設定は移行時だけ読み、新しい選択を優先する。スタンドアロンでLR2を選んだ場合は従来どおり成績未設定で開始でき、LR2を利用できる動作モードを欄で案内する。
- 連携先の準備と使用する取得元の切替を別の操作にする。選択したbeatoraja・BMZの設定が成立した時に、取得元と必要な設定を一組で確定する。不成立の候補は該当欄で修正できるようにする。設定不備一覧からの移動先、キーボードのフォーカス、開始時の案内も新しい配置に合わせる。
- 切替後は既存のスコア再読込み経路で通常成績と履歴を取得し、一覧まで反映する。LR2のライブラリ設定や手動再同期、beatorajaの表取込・BMT出力はそれぞれ従来の操作で確定する。[設定の局所反映](../spec/runtime/settings.md#beatorajaの局所反映)・[設定の永続化](../spec/runtime/settings-persistence.md)

## Chartの照合とBMZの最新成績

1. 通常一覧のスコア解決で、BMSだけに索引を渡す分岐と、BMSONを即座に `NoScore` にする分岐を取り除く。全ChartをLR2はMD5、beatoraja・BMZはSHA-256で引く。LR2で一致する行がなければ自然に未プレイになる。通常一覧の表示、検索、整列、成績再読込み時の差分更新は同じ照合結果を使う。既存のプレイリストの所持・未所持照合とハッシュ索引を再利用する。[通常一覧の照合](../../BeMusicSeeker/Models/Library/BMSLibrary.cs)・[一覧の差分索引](../../BeMusicSeeker/ViewModels/ChartList/NormalLibrarySourceRows.cs)
2. BMZの入力はデータフォルダ直下の `library.db`、`profiles/<ID>/profile.toml` と `score.db`。インストーラー版の標準は `%APPDATA%\BMZ Player`、ポータブル版では実行ファイルの隣の `data` を選べる。フォルダ選択時は `config.toml` の `active_profile` を初期候補とし、以後は利用者が確定したプロファイルを使う。[BMZの保存先](https://github.com/hyrorre/bmz-player/blob/68320d6f1a215ccc964ea14b92de7ffe70330c43/docs/packaging.md#L98-L116)
3. BMZの通常選曲と同じく、`score_best` は譜面SHA-256、プロファイルの採点ルール、設定と譜面のLN構成から決まるLN区分、通常のDOUBLE区分（OFF・FLIP共通）で照合する。別ルールやBATTLEの最高値を合成しない。成績に取り込み元の制限は設けず、BMZが採用した移行済みのベストも表示する。最高ランプ・最高EX・最小BP・最大コンボはそれぞれ独立した値を使い、ランプだけの保存と正規のEX 0・BP 0を区別する。DJランク・達成率には `library.db` のLN区分別の採点ノーツ数を使う。譜面別回数を扱う箇所では、取り込み回数を反映した `chart_select_counts` を参照する。[BMZの選曲キー](https://github.com/hyrorre/bmz-player/blob/68320d6f1a215ccc964ea14b92de7ffe70330c43/crates/bmz-player/src/screens/select_model/enrichment.rs#L410-L421)・[ベストと回数の取得](https://github.com/hyrorre/bmz-player/blob/68320d6f1a215ccc964ea14b92de7ffe70330c43/crates/bmz-player/src/storage/score_db/database_query.rs#L245-L309)
4. 起動、設定確定、明示的な再読込みから同じ取得元選択を使う。一回の取得で元・パス・プロファイル・必要な区分を固定し、通常成績と履歴の成否を独立に扱う。DBの未設定、正常0件、読取失敗を区別し、失敗時に他のプレイヤーの成績を表示しない。一覧行ごとのDB照会は避ける。プレイリストの最新ランプと、リコメンド表の明示更新も同じ取得元・照合規則に接続し、後者はその操作に必要な通常成績だけを読む。LR2IRの順位はLR2選択時の独立した順位キャッシュの契約に従う。[成績の取得結果](../../BeMusicSeeker/Models/BmsLibraryInternal/Score/ScoreTableLoadResult.cs)・[リコメンド表](../spec/playlist/local-recommendations.md)・[LR2の順位](../spec/integration/lr2-ranking.md)

## BMZのプレイログと期間集計

プレイログ一覧は、指定プロファイルの `score_history` からBMZ由来と識別できる単曲プレイを表示する。ベスト未更新・FAILED・別ルール・BATTLEも含め、日時、譜面、ランプ、EX・BP・コンボ、判定とプレイ条件を共通の履歴行へ渡す。同じ秒の複数プレイは別の履歴IDとして扱う。未所持譜面もSHA-256で表示・検索できる。外部の集計行・更新差分を1プレイと数えず、コース内ステージは一覧の対象から外す。IRから復元された記録もあり、`Local` に当該PCで遊んだという意味は持たせない。[単曲履歴の書込み](https://github.com/hyrorre/bmz-player/blob/68320d6f1a215ccc964ea14b92de7ffe70330c43/crates/bmz-player/src/storage/score_db/write.rs#L90-L194)

判定数・プレイ回数・演奏時間のカードは、選択期間のプロファイル全体を表す。検索・表示対象による行の絞込みには連動させない。更新カードは履歴行に記録された改善に従う。日付はBeMusicSeekerのローカル暦日境界を使う。[既存の期間と集計](../spec/playlist/play-history.md#期間と集計)

| 項目 | すべて | 今日・昨日・最近7日／30日・過去の暦日など |
| --- | --- | --- |
| 判定数 | BMZ本体と同じ補正済み累計。PGREATから空POORまで6判定のFAST/SLOWを合計する。 | BMZの非オートのローカル履歴から同じ判定を合計し、期間に丸ごと入るbeatoraja系の取り込み日計を加える。 |
| プレイ回数 | 同じ補正済み累計を使う。個別履歴を持たないアシストも含む。 | 同じローカル履歴の件数と取り込み日計を使う。コース各曲は含め、コース総合を重ねて加えない。 |
| 演奏時間 | BMZ本体と同じ保存済み累計秒を使う。 | ローカル履歴について以下の方法で得た秒数に、同じ期間条件で `imported_daily_deltas.seconds` を加える。 |

全期間の回数・判定は、外部累計がある取得元の集計済み履歴分を引いてからLR2・beatoraja系の取り込み累計を足す。演奏時間は保存済みの秒数に両者の取り込み累計秒を足す。取り込み日計の最初の行は基準値で差分は0。日計で既に扱った外部の個別行を重ねて足さない。日付がない累計や、日時が最後の1回だけ残るアシストの全回数を過去日に配分しない。[BMZの累計・期間集計](https://github.com/hyrorre/bmz-player/blob/68320d6f1a215ccc964ea14b92de7ffe70330c43/crates/bmz-player/src/storage/score_db/database_stats.rs#L148-L286)・[取り込み日計の定義](https://github.com/hyrorre/bmz-player/blob/68320d6f1a215ccc964ea14b92de7ffe70330c43/crates/bmz-player/src/storage/migration/external_score_details.sql#L6-L28)

### 個別の演奏時間

- 自然完走は当時のプレイ譜面の長さを使い、取得できる情報がライブラリの曲長であればその長さで推定する。手動中断・早期退出は、`score_kaleid_plays.evidence_json` に残る終了位置を譜面末尾で上限にする。途中FAILEDは終了記録があればその位置から推定する。最後まで演奏してゲージが足りないFAILEDもあるので、ランプ値だけで中断とは判定しない。
- 当時の再生速度（FREQ）は該当プレイに紐付くリプレイの記録から取得できる。速度が分かれば実時間へ換算し、プレイごとに秒未満を切り捨てる。速度を得られない行は等速換算とする。現在のプロファイル設定を過去の速度として使わない。旧記録などで時間の根拠がない行は欠損として扱い、期間内の算出可能な時間は合計する。正常な0秒と、対象プレイの時間が全件欠損の場合を区別する。
- 画面は通常の演奏時間の書式と既存の欠損表示を使う。推定の条件や精度はマニュアルに記載する。精度を表す接頭辞、日時ごとの注記、復元件数の内訳は画面に追加しない。[BMZの終了位置と時間計算](https://github.com/hyrorre/bmz-player/blob/68320d6f1a215ccc964ea14b92de7ffe70330c43/crates/bmz-player/src/screens/play_finish.rs#L389-L402)・[中断・倍速時の具体例](https://github.com/hyrorre/bmz-player/blob/68320d6f1a215ccc964ea14b92de7ffe70330c43/notes/2026/2026-11-26-early-exit-playtime.md)

## ランプビューアの過去日

BMZでも初版からカレンダーで基準日を選べるようにする。「最新」はBMZの現在ベスト、過去日は同じ取得時に捕捉した記録のうち、選択日の翌日開始より前に到達を確認できるベストを使う。日付変更時は、その時点の表所属・所持状態と公開済みの成績・履歴の組を取り直し、メモリ上で再集計する。外部DBの読取りはスコアの取得操作で行う。[既存ビューアの基準日の扱い](../spec/playlist/lamp-viewer.md#基準日のスコア)

- 最新と同じ4項目で成績を識別し、通常ベストの対象となるプレイから最高ランプと最高EXを別々に求める。コース内ステージでも単曲ベストに算入された成績は含める。DJランクは最高EXと同じ区分の採点ノーツ数で算出する。
- BMZの実プレイで観測した直前ベストは、そのプレイの日までに到達していた値として使える。外部の個別記録や更新差分は日時・対象区分が分かる範囲だけを使う。後日挿入した外部行の `old_*` は挿入直前の値で、過去のプレイ日の値としては使えない。ランプだけの保存で残る最新日時も初達成日とは扱わない。[直前ベストの取得](https://github.com/hyrorre/bmz-player/blob/68320d6f1a215ccc964ea14b92de7ffe70330c43/crates/bmz-player/src/storage/score_db/write.rs#L60-L88)・[アシスト時の保存](https://github.com/hyrorre/bmz-player/blob/68320d6f1a215ccc964ea14b92de7ffe70330c43/crates/bmz-player/src/storage/score_db/database_import.rs#L150-L181)
- ランプとDJランクの片方だけを復元できた場合も、その指標は通常のカテゴリに数える。現在はプレイ済みでも基準日の値を判断できない指標は欠損として数え、未プレイのNPやランクFへ振り分けない。所属総数・割合の分母は維持し、平均EX率には算出できた項目を使う。過去日だけの精度ラベル・警告・注釈は設けず、計算範囲と記録が欠ける例はマニュアルで説明する。

## 実装順と完了条件

| 実装単位 | 確認する操作と期待結果 |
| --- | --- |
| 設定の分割と取得元の一本化 | 旧ON・OFFの設定を読み直し、LR2連携・スタンドアロンで従来と同じ成績を選ぶ。ページ移動や取得元の切替で別の連携設定を便乗保存しない。LR2パス不備は一般、プレイヤーの設定不備は新画面の対象欄へ移動する。 |
| Chart照合の修正とBMZの最新成績 | 最初に既存2プレイヤーでBMSON特例を外す。続いてBMZのフォルダ・プロファイル選択から最新成績までを接続し、三択を完成させる。通常一覧・検索・整列・プレイリストで同じSHA-256を照合し、LR2のMD5不一致、LN区分、異なるルール・BATTLE、ランプだけの保存と数値0を検証する。 |
| プレイログと期間集計 | 同秒の別プレイ、ベスト未更新、FAILED、コース内ステージ、取り込み集計を使い、一覧とカードそれぞれの対象を検証する。日付境界、日計の基準行、二重加算防止、全期間と日計の差、等速・倍速・途中中断・欠損が混在する期間の秒数を確認する。 |
| 過去日ランプとマニュアル | EASYからHARDへ更新した中間日、アシストだけの期間、別の日に達成した最高EX、日時や区分が不明な外部行を使い、最新・過去日・最新へ戻す操作を検証する。指標の欠損が他の譜面や既知の指標を消さず、画面は通常の書式で表示する。 |

既存の[設定移行](../../tests/BeMusicSeeker.Core.Tests/Settings/PortableSettingsMigrationTests.cs)、[成績の公開](../../tests/BeMusicSeeker.Windows.Tests/Catalog/ScoreSnapshotPublicationTests.cs)、[履歴の実操作](../../tests/BeMusicSeeker.Scenarios.Tests/PlayHistory/PlayHistoryScenarioTests.cs)、[過去日の集計](../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistLampHistoricalScoreSnapshotTests.cs)を起点とする。BMSONに一致するLR2のMD5を与えても空になるという旧期待は、形式共通の一致・不一致で置き換える。BMZの検証には上流の書込み形式を再現した小さなSQLiteデータを使い、読み取りによって外部DBを作成・更新しないことも確かめる。実プロファイルでの演奏時間の復元率は未確認であり、固定の精度目標にはしない。

各単位で仕様と回帰検証を揃え、アプリの変更は[テスト検証](../spec/development/testing.md)に従い局所検証とWindowsの `verify` を通す。画面の新規文言はリソースと6言語を揃える。[日本語マニュアル](../../docs/manual.ja.md)・[英語マニュアル](../../docs/manual.md)では設定場所、成績の対象、期間と全期間の違い、演奏時間の推定と過去日ランプの制約を対応する操作の近くに記載し、設定画面の画像と生成HTMLも更新する。実装完了時に契約を設定・譜面モデル・プレイログ・ランプビューアの各仕様へ移し、計画と目次の項目を削除する。
