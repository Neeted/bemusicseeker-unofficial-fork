# LR2IR成績連携をローカルの順位表示に絞る

## 目的と表示の方針

LR2の個人成績は、選択したローカルのスコアDBから表示する。LR2IRから利用する情報は、譜面別のランキングキャッシュXMLから集計した本人順位・参加人数・更新日時に絞る。現在は本人IRの応答と順位XMLのどちらからも個人成績を書き換えている。[現行のLR2IR仕様](../spec/integration/lr2-ranking.md)

| 情報 | 実装後の表示 |
| --- | --- |
| CLEAR、DJ LEVEL、SCORE、RATE、BP、COMBO、クリア達成時のオプション | 通常一覧、プレイリスト詳細、成績検索、ランプ集計でローカル成績を使う。所持譜面にローカル成績がなければ `NO PLAY` で個人成績は空欄。実際に記録された0点は0点と表示する。 |
| `RANKING` | 順位XMLに本人がいれば「本人順位／参加人数」を表示する。ローカル成績がない場合も、ローカルで自己ベストを更新した場合も同じ順位を表示する。本人がいなければ空欄にする。 |
| `RANK UPDATE` | その譜面の順位データの更新日を表示する。本人が載っていないXMLでも、集計できた参加人数と更新日時は保持する。 |

対象は成績と順位の連携である。譜面の配布URLを探す「LR2IR Archive」、ブラウザでIRサイトを開く操作、Walkureの難度推定・リコメンド、LR2とbeatorajaのローカル成績・プレイ履歴は、それぞれの用途で引き続き使う。

## 保存済み順位の引継ぎ

1. 順位の保存先には、既存の `song.db` の `ir_data` を使う。現行版が保存する `rank` は、XML内の本人の最高EXスコアより高い有効行の件数に1を足した値で、同点は同順位になる。オフライン推定値は画面用の成績にしか書かれていない。そのため、プレイヤーID（`lr2id`）と譜面MD5（`hash`）で既存行を選び、`rank`、`players_num`、`lastupdate` をそのまま使える。本人不在を表す `rank = -1` も引き継ぐ。[順位の解析](../../BeMusicSeeker/Models/Ir/Lr2IrRankingCacheParser.cs)・[保存と表示への適用](../../BeMusicSeeker/Models/BmsLibraryInternal/Ir/BmsLibraryIrService.cs)
2. 「起動時にLR2IRランキングキャッシュを更新する」の設定と既定値OFFを維持する。ONで `Ir` フォルダがあれば保存済み行を読み、既存の更新判定に従い、新規・更新分のXMLだけを集計する。`lastcacheupdate` はこの判定に使う。個別XMLが消えた場合や更新XMLの解析に失敗した場合は、その譜面の保存済み行を利用する。新規DBでは手元のXMLから初回の順位を作る。OFFまたはフォルダ自体がない場合は、現行どおりその起動で順位を読み込まない。旧DBの一括変換や全XMLの読み直しは不要である。
3. 本人の照合には、選択したスコアDBの `player.irid` を使う。DBを正常に読めたときは、`score` が0件でも取得したIDを採用する。IDが0・未設定の場合は本人順位の処理を見送り、DB読取り失敗は既存の失敗として扱う。前回のプレイヤーIDを流用しない。[スコアDB読取り](../../BeMusicSeeker/Models/BmsLibraryInternal/BmsLibraryDbGateway.cs)・[起動時の採用](../../BeMusicSeeker/Models/Library/BMSLibrary.cs)
4. ローカル成績と順位は譜面ごとに個別に照合し、画面に表示する段階で組み合わせる。順位しかない譜面に `BMSScore` を作ると個人成績まで0点・DJ LEVEL Fになり、ランプ集計にも混ざる。順位だけが増減した場合も、通常一覧とプレイリスト詳細の該当行を更新する。XMLの有効行の判定、対象ID別の一括保存、DB読取り失敗の報告を維持する。保存・反映の前には、準備時と同じスコアDB・プレイヤーの要求が有効で、モデルが終了中でないことを既存の手順で確かめる。[共通の成績表示](../../BeMusicSeeker/Models/Chart/ChartScoreSnapshot.cs)・[順位更新の仕様](../spec/integration/lr2-ranking.md#予約と要求の鮮度)

## 生成済みの UNSENT SONGS の扱い

LR2の補助フォルダから `UNSENT SONGS` の定義を外し、`MY BEST`、`NEW SONGS`、`REMOVED SONGS` を出力する。生成済みの定義の撤去は、既存の「LR2カスタムフォルダの出力修復」に任せる。[補助フォルダの仕様](../spec/playlist/lr2-custom-folders.md#出力除外と種類)・[修復と一括反映](../spec/playlist/lr2-custom-folders.md#修復と一括反映)

前回の出力状態は、表ごとに `playlist_custom_folder_output_status.enable_unsent` に記録されている。利用者向けの未送信検出設定を廃止した後もこの列を使い、新版が期待する値と正常出力後に保存する値をともに0とする。前回の保存値が1（ON）の表は、次の通常修復で出力内容の変更が検出される。前回の保存値が0（OFF）の表は、この項目が一致するため、ほかの出力条件だけで修復の要否が決まる。[出力状態の比較と保存](../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistCustomFolderOutputStatusOwner.cs)

## 実装順と検証

### 1. 未送信フォルダの出力を終了する

`UNSENT SONGS` 用の生成SQLと予定ファイル数への加算を外す。表の再読込みから通常修復を実行し、次の2点を確認する。[通常修復の既存テスト](../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistPersistenceLifecycleTests.cs)

1. **前回ONの表**では、定義ファイル（`.lr2folder`）の本文と `song.db` の `folder` 行が、新しい補助フォルダの定義に揃う。旧 `UNSENT SONGS` と同じ連番に繰り上がった `REMOVED SONGS` は、そのファイルを開いてタイトルと検索SQLも確認する。
2. **前回OFFの表**では、ほかの出力条件に変更がなければファイルを書き直さない。修復前後で定義ファイルの更新時刻が変わらないことを確認する。

### 2. 本人IRの取得と未送信表示を廃止する

`getplayerxml.cgi` への通信、応答解析、ダイジェスト比較、個人成績への合成、未送信判定と状態アイコン・説明・設定を外す。新規DBでは `ir_score` と `ir_score_refresh_metadata` の作成をやめる。既存DBの旧2表は利用を終了し、削除は従来のアンインストールに任せる。本人IR応答の形式に依存したテストも廃止する。

旧設定がONの環境でも、本人IRへの通信・保存が発生せず、順位キャッシュ更新が単独で動くことを確認する。旧2表のない新規DBでも起動から補助フォルダ生成までを通す。[起動時の更新条件](../../BeMusicSeeker/Models/BmsLibraryInternal/Startup/StartupRankingRefreshPolicy.cs)

### 3. 個人成績と順位の表示を分ける

順位XMLからの個人成績の生成・上書きを撤去し、保存済み順位を引き継ぐ。オフライン推定、そのためのXML先読みと設定、平均・標準偏差の計算を外す。`T-SCORE` と `ΔMAX` は列、表示切替、並べ替えとその先読みをまとめて廃止する。他の列の幅・位置・表示設定は引き継ぐ。

- ローカルHARD・1000点の譜面は、XMLにEASY・1800点があってもHARD・1000点と表示する。逆にローカル得点がXMLより高い場合も、保存済みの本人順位を表示する。
- 順位XMLに他者100点・本人0点の2人がいれば `2/2` と表示する。ローカル成績がない所持譜面は、本人がXMLにいてもいなくても個人成績は空欄で、実際に記録された0点とは検索・集計でも区別できる。

順位の検証には[サービス試験](../../tests/BeMusicSeeker.Core.Tests/Ir/BmsLibraryIrServiceTests.cs)と[Windowsの起動試験](../../tests/BeMusicSeeker.Windows.Tests/Startup/BmsLibraryIrStartupTests.cs)を使う。既存の「IRの点でDJ LEVEL・検索・ランプ集計が変わる」という期待をローカル成績に合わせて置き換える。個別XMLのない旧DB、新規DBと新しいXML、同じ譜面を持つ別プレイヤー、空の `score` と有効なIDの組を通す。未更新XMLの再解析・再保存が増えないこと、読めないDBを正常な空一覧として扱わないことも確認する。

保存済みデータの読取りと生成済みファイルの置換を扱うため、製品実装は[重大変更の手順](../spec/development/agent-workflow.md#重大変更の判定)に従う。各実装単位で対象テストとWindowsの `verify` を通し、実装に合わせて[順位仕様](../spec/integration/lr2-ranking.md)、[LR2フォルダ出力仕様](../spec/playlist/lr2-custom-folders.md)、一覧・設定の仕様、日英マニュアルと表示リソースを更新する。

## 実装後に候補文書から外す項目

[既知の課題・未採用の任意改善](release-follow-up-candidates.md)には、実装と検証が済むまで現象を残す。各項目を外せる条件は次のとおり。

| 候補文書の項目 | 外せる条件 |
| --- | --- |
| プレイヤーを戻したときのキャッシュ（A→B→A） | 共用の本人成績表を参照する表示と未送信判定を撤去し、Aの順位をAのIDで読み出す。 |
| 高得点の本人IRによるクリア降格 | 本人IRと順位XMLのどちらからもローカルのクリア・達成時オプション・得点を上書きしない。 |
| ランキング情報だけがある未プレイ曲の個人成績 | 順位だけを持つ譜面に個人成績が作られず、得点未記録の検索に一致する。 |
| 本人の0点成績に対する同点順位の採用 | XMLに本人が載っていれば、0点でもローカル得点と比較せずに順位を表示する。 |
| 正常に空のLR2スコアとプレイヤーID | ローカル成績0件でも、読み取った本人のIR IDで保存済み順位・更新XMLを適用できる。 |
| オフライン順位推定のXML先読み範囲 | オフライン順位推定と専用の先読みを撤去する。 |
| 標準偏差0のランキングのT-SCOREを算出不可として扱う | `T-SCORE` の計算と表示を撤去する。 |

全項目の完了時には、候補文書の該当見出し・案内、[計画一覧](README.md)の掲載、本計画を削除する。共有URLのBMT、LR2同期状態表の整理、LR2・beatorajaの履歴はそれぞれの候補として残す。
