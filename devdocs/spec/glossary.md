# 共通用語集

共通用語の意味とコード上の表記を示します。型名・列名・設定値は原表記を使い、各操作の保証はリンク先の仕様に従います。

## アプリケーションと譜面

| 用語 | 意味 | 対応する表記・コード |
| --- | --- | --- |
| BMS | テキスト形式の譜面と、その形式固有の処理。BME・BML・PMSを含む範囲は各仕様で示す。 | BMS、`ChartFileKind.Bms`、再生解析用 `Ribbit.BMS.BMSFile` |
| BMSON | JSON形式の譜面。BMSの保存行とは区別する。 | BMSON、`bmson_song` |
| 共通現在値 | 保存形式の違いを越えて参照・表示・操作に使う、譜面の不変な現在値。保存行へ戻る参照を持たず、所持カタログやパッケージ内の項目が保持する。 | `ChartFile` |
| 保存モデル | DB入出力の境界で既存列を表現するDTO。アプリの現在値と解析結果は保持しない。その一行を保存行と呼ぶ。 | `LR2SongDB.song`、`bmson_song` |
| 読取りモデル | 表示や判定に必要な値を、書込み用の内部状態から分けて提供するモデル。 | read model、projection |
| 投影 | 元データから、特定の用途に必要な値を取り出した表現。 | projection、`ChartFileProjection` |
| カタログ | 管理対象の譜面とフォルダの正本。ファイルの実在確認やリソース逆引きとは別の役割。 | catalog、`OwnedChartCollectionState` |
| 所持譜面 | カタログ上で管理される譜面。未実行の導入対象や推定先だけでは所持としない。 | owned chart |
| 実効LR2ルート | 実行時に使うLR2ルート。保存値を優先し、空ならLR2連携時に `song.db` と設定XMLが同じ標準配置にある場合だけ推測する。推測できなければ空。推測値は保存しない（[設定仕様](runtime/settings.md#実効lr2ルート)）。 | `Lr2EffectiveRoot`、入力スナップショットの `LR2RootPath` |
| パッケージ | 導入・保留・移動などで扱う譜面と関連ファイルのまとまり。 | package、`ChartPackage` |
| リコメンド | 同梱Walkureモデルと選択中のローカルスコアから、ランプを更新できそうな譜面を提示する機能。一般的な「おすすめ」と区別する。 | Recommend、リコメンド、`PlaylistRecommendedTableOwner` |
| 保留 | 導入先未確定などの理由で、通常の所持譜面として導入していない状態。 | pending |
| 確定DST | 保留項目の導入先のうち、利用者の指定または推定の自動設定で確定した値。推定候補とは区別し、ライブラリ変更による失効の対象外として、明示的なクリアまたは規定の解除まで保持する。 | `INSTL DST` |
| 現役の項目 | 保留一覧・導入済み一覧が参照しているパッケージ内の項目。DB確定後に成功分の現在値を反映する。 | live `PackageChartEntry` |
| 切り離した項目 | DB確定前の準備に使う、パッケージ内の項目の複製。画面や所持集合からは参照されない。 | detached `PackageChartEntry` |
| リソース | 譜面が参照する音声・画像などのファイル。WPFリソースや翻訳リソースとは区別する。 | WAV、BMP、BGA、resource |
| 構成ファイル | BMS 譜面と同じ導入単位で扱う音声・画像などの関連ファイル。アプリケーションの設定ファイルとは区別する。 | component file、関連ファイル |
| 譜面情報 | 解析で得たノート数・長さ・密度など。所持行やスコアとは別に管理する。 | chart info、`chart_info` |
| スコア | 譜面のプレイ結果に由来する値・状態・記録の総称。文脈によりクリア状況、EXスコア、またはそれらを含むDBの記録を指し、一般的な成績全般とは区別する。 | score、LR2 `score`、`score.db` |
| クリア状況 | スコアのうち、譜面をどの条件でクリアしたかを表す状態。FAILED・EASY・NORMAL・HARD・FULLCOMBOなどを含む。 | clear status、clear |
| クリアランプ | クリア状況をランプの区分として表示・集計する表現。 | clear lamp |
| DJレベル | スコアを `AAA`、`AA`、`A`～`F`、`NP` などへ分類する区分。DBやコードの `rank` / `RankType` がこの区分を表す場合も、利用者向け表示と仕様ではDJレベルと呼ぶ。 | LR2 DJ level、`RankType`、`rank` |
| 所持項目の識別 | 現在の所持項目と捕捉値を結ぶ識別子。内容・パス・順序・保存行とは独立し、内容やパスが同じ別項目も区別する。退役した識別は引き継がない。 | `OwnedChartToken`、所持token |

関連仕様: [譜面モデル](library/chart-model.md)、[データと索引](core/data-and-indexes.md)。

### 表示文言の翻訳用語

`lang/*.json` では日本語の語義を正本とし、同じ概念を示す場合は次の表記を基準とします。文脈上の文法変化は許容しますが、別概念に読み替えません。

日本語の文字列は `BeMusicSeeker/Properties/Resources.resx` と `lang/ja-JP.json` の値を一致させます。日本語が仕様・実装と食い違う場合は、日本語も訂正して各言語へ反映します。画面名・設定名・操作名を説明内で参照するときは、対応する表示名に揃えます。

| 日本語概念 | en-US | fr-FR | ko-KR | zh-CN | zh-TW |
| --- | --- | --- | --- | --- | --- |
| 譜面 | chart | chart | 채보 | 谱面 | 譜面 |
| 所持譜面 | owned chart | chart possédé | 보유 채보 | 已持有谱面 | 已持有譜面 |
| アーティスト | artist | artiste | 아티스트 | 艺术家 | 演出者 |
| プレイリスト | playlist | playlist | 플레이리스트 | 播放列表 | 播放清單 |
| パッケージ（譜面） | package | paquet | 패키지 | 包 | 套件 |
| 難易度表 | difficulty table | table de difficulté | 난이도표 | 难度表 | 難度表 |
| 構成ファイル | component file | fichier associé | 구성 파일 | 组成文件 | 組成檔案 |
| 本体URL | Main URL | URL principale | 메인 URL | 主 URL | 主要 URL |
| 差分URL | Diff URL | URL différentielle | 차분 URL | 差分 URL | 差分 URL |
| リコメンド | Recommend | Recommend | 리코멘드 | Recommend | Recommend |
| スコア | score | score | 스코어 | 成绩 | 成績 |
| スコアDB | score DB | base de scores | 스코어 DB | 成绩数据库 | 成績資料庫 |
| EXスコア | EX score | score EX | EX 스코어 | EX 分数 | EX 分數 |
| クリア状況 | clear status | statut de clear | 클리어 상황 | 通关状态 | 通關狀態 |
| クリアランプ | clear lamp | lampe de clear | 클리어 램프 | 通关灯位 | 通關燈位 |
| ランプビューア | lamp viewer | visualiseur de lampes | 램프 뷰어 | 灯位查看器 | 燈位檢視器 |
| ディレクトリ | directory | répertoire | 디렉터리 | 目录 | 目錄 |
| フォルダ | folder | dossier | 폴더 | 文件夹 | 資料夾 |
| ライブラリ | library | bibliothèque | 라이브러리 | 曲库 | 曲庫 |
| カタログ（管理対象の正本） | catalog | catalogue | 카탈로그 | 曲库登记数据 | 曲庫登錄資料 |
| カスタムフォルダ | custom folder | dossier personnalisé | 사용자 지정 폴더 | 自定义文件夹 | 自訂資料夾 |
| 保留 | pending | en attente | 보류 | 已保留 | 已保留 |
| インストール先（譜面パッケージの導入先） | install destination | destination d’installation | 설치 대상 | 安装目标 | 安裝目標 |
| サウンドセットディレクトリ | Sound set directories | Répertoires de banques de sons | 사운드 세트 디렉터리 | 音源集目录 | 音源集目錄 |
| 出力先 | output destination | destination de sortie | 출력 대상 | 输出目标 | 輸出目標 |
| 通常出力先 | normal output destination | destination de sortie normale | 일반 출력 대상 | 常规输出目标 | 一般輸出目標 |
| 追加出力先 | additional output destination | destination de sortie supplémentaire | 추가 출력 대상 | 追加输出目标 | 追加輸出目標 |
| パス | path | chemin | 경로 | 路径 | 路徑 |
| マージ元 | merge source | source de fusion | 병합 원본 | 合并源 | 合併來源 |
| マージ先 | merge destination | destination de fusion | 병합 대상 | 合并目标 | 合併目標 |
| サンプルレート | sample rate | fréquence d’échantillonnage | 샘플 레이트 | 采样率 | 取樣率 |
| パネル画像 | panel image | image du panneau | 패널 이미지 | 面板图片 | 面板圖片 |
| ハッシュ | hash | hachage | 해시 | 哈希 | 雜湊 |
| データ取込み（操作） | import | importer | 가져오기 | 导入 | 匯入 |
| スキーマ（DBの構造） | schema | schéma | 스키마 | 架构 | 結構描述 |
| テーブル（DB） | table | table | 테이블 | 表 | 資料表 |
| トリガー（DB） | trigger | déclencheur | 트리거 | 触发器 | 觸發程序 |
| プレイ回数 | play count | nombre de parties | 플레이 횟수 | 游玩次数 | 遊玩次數 |
| 最終プレイ | last play | dernière partie | 마지막 플레이 | 最后游玩 | 最後遊玩 |
| プレイログ | play log | journal de jeu | 플레이 로그 | 游玩日志 | 遊玩紀錄 |
| プレイヤー（ユーザー／プロファイル） | player | profil du joueur | 플레이어 | 玩家配置 | 玩家設定檔 |
| プリセット | preset | préréglage | 프리셋 | 预设 | 預設 |
| 置換記号 | placeholder | marqueur de remplacement | 치환 기호 | 替换标记 | 取代標記 |

外部形式・コードの識別子（`score.db`、テーブル名 `score` / `player`、列名 `FOLDER` / `OUTPUT`、置換記号 `%ARTIST%` など）は原表記を保ちます。「スキーマ」「テーブル」「トリガー」などの説明語は翻訳します。

| 文脈 | 訳し分ける意味 |
| --- | --- |
| クリア・削除 | 一覧の消去・初期化は譜面のクリア状況とは別の操作として訳す。一覧から外す操作、実体の削除、LR2データベースからのBeMusicSeeker関連データ削除、アプリのアンインストールを区別する。 |
| 保留 | 導入前の状態であり、自動インストール予定ではない。中国語の画面では「已保留」を使い、推定の適用済み件数と区別する。 |
| パッケージの導入 | 日本語UIでは「インストール」「インストール先」。仕様の「導入先」に対応し、URL・プレイリストの取込みやプレイログ用スキーマの「導入」とは区別する。 |
| マージ | 確認・エラーでも元と先を明示する。重複による移動除外や設定次第の上書きを、全ファイルの移動・無条件の上書きと説明しない。 |
| 再生 | 再生ソフトとユーザープロファイル、サンプルレートと再生速度を区別する。 |
| パネル画像 | 再生パネルの画像。外観設定で差し替える「既定のパネル画像」と譜面の `STAGEFILE` を区別する。設定名 `StagefilePath` と既存リソースキーは変えない。 |
| 中国語のカタログ | カタログのデータと物理ディレクトリは上表のとおり訳し分け、個々の登録項目には「曲库登记项」/「曲庫登錄項目」を使う。 |

フランス語では次の点にも注意します。

- `chart` と `URI` は男性名詞として冠詞・形容詞・分詞を一致させます。ゲームのプレイは `partie`（短い件数見出しでは `Parties` も可）、音声再生は `lecture` です。
- ファイル走査は `scan`、再スキャンは `scanner à nouveau` / `nouveau scan`、譜面解析は `analyse` とし、更新は略さず `mise à jour` を基準にします。
- 大文字でもアクセントを保ち、通常の文ではコロン・セミコロン・疑問符・感嘆符の前に空白を入れます。URI・ファイル名・検索構文などの機械可読な表記や貢献者名などの固有名は校正で書き換えません。

## データの識別と索引

| 用語 | 意味 | 対応する表記・コード |
| --- | --- | --- |
| 正本 | 他の値を導く基準となるデータまたは文書。キャッシュや表示値では代替しない。 | canonical、source of truth |
| 識別条件 | 同じ対象と判断するための値と比較規則。パス・ハッシュを用途なく混同しない。 | identity |
| 完全一致 | 規定の比較で値全体が一致すること。DBのパスは原則として大文字小文字を区別する。 | exact match、ordinal |
| 正規化 | 決められた規則で表記を揃えること。用途ごとに規則を限定する。 | normalization |
| MD5・SHA-256 | 譜面等の内容から求めるハッシュ。所持識別、候補探索、外部照会で使い方が異なる。 | `md5`、`sha256` |
| 索引 | 特定のキーから必要な対象へアクセスするための構造。 | index |
| 逆引き | リソース等のキーから、それを含むフォルダや参照元を求める索引。 | reverse lookup |
| 世代番号 | 特定の状態の更新を識別する番号。用途と更新主体を定め、完了の証明には流用しない。 | version、generation、revision |
| スナップショット | ある時点で捕捉した値の集合。変更不能であることは、全件複製を意味しない。 | snapshot |
| 差分 | 操作で追加・削除・移動・変更された対象集合。全カタログと区別する。 | delta |
| キャッシュの失効 | キャッシュを再利用できなくすること。必要な入力と影響範囲に限定する。 | invalidation |
| 先行読込み | 後の処理に備え、必要な情報を事前に取得・計算すること。必須完了とは区別する。 | prewarm、prefetch |
| 遅延読込み | 必要になるまでデータ取得・計算を行わないこと。未計算と計算済みの空集合は別状態。 | lazy load |
| DB行 | DBテーブルに保存された一行。譜面数・ファイル数・逆引きキー数とは同じでない。 | row |
| 分割問い合わせ | SQLのパラメーター数などの制限に合わせ、対象集合を分けて取得・更新すること。 | chunk query、chunking |
| 入力の完全性 | 取得した集合で、対象範囲の有無を確定できること。部分結果を全件取得と見なさない。 | completeness、complete scan |

関連仕様: [パスの識別](core/path-identity.md)、[ワークフローと並行性](core/workflow-concurrency.md)。

## 責務と処理の境界

| 用語 | 意味 | 対応する表記・コード |
| --- | --- | --- |
| 管理主体 | 状態とその変更手順、結果の整合に責任を持つ型・処理。 | owner |
| DB窓口 | DBへの問い合わせ・書込みを担当する境界。 | gateway |
| 画面の枠組み | 画面全体の構成と機能の接続。個別機能の判断・保存は抱え込まない。 | shell、composition |
| 操作の入口 | 利用者要求や外部入力を受け付け、前提と対象を確定する境界。 | ingress、entry point |
| 処理経路 | 入口から管理主体、結果の反映・表示までの呼出しのつながり。 | route |
| 操作の受付 | 実行を引き受けたかを決めること。処理成功や将来の対象発見とは別。 | admission、acceptance |
| 競合拒否 | 競合する未受理要求を待ち行列へ入れずに拒否すること。 | `Busy` |
| 排他権 | 特定の変更範囲を一つの操作が使う権利。物理ロックの長時間保持とは別。 | lease、gate |
| 操作権限 | 既に取得した排他権に基づき、許可された変更を行うための証票。 | capability |
| 変更セッション | 一回の利用者操作で成功した変更を集め、正本・派生状態・通知へ反映する単位。 | mutation session、`LibraryMutationSession` |
| 確定事実 | 実際に確認した変更前後の値や成功対象。予約・推測と区別する。 | facts、confirmed change |
| 操作内の成功差分 | 後続対象の判定に先行成功を反映する一時的な情報。正本の確定の代用ではない。 | operation-local overlay |
| 永続確定 | 対象のDBやファイルへの保存が確定した段階。操作全体の成功とは限らない。 | durable commit、durable point |
| 反映 | 確定した変更を、対象のDB・メモリ状態・索引などへ適用すること。 | apply |
| 結果記録 | 確定した変更、失敗、後処理の結果を返す値。 | receipt |
| 必須反映 | 正常完了に必要な内部状態更新や処理。失敗を任意通知の失敗へ格下げしない。 | required apply、required finalization |
| 公開 | 確定状態を読取り側や通知先から参照可能にすること。 | publication |
| 任意通知 | 失敗しても既に確定した本体結果を取り消さない通知。失敗自体は観測可能にする。 | optional notification |
| 終端 | 成功・取消・失敗が決まり、必要な後片付けまで完了した地点。 | terminal |
| 補償 | 既に行った物理変更の影響を、規定の範囲で戻す処理。完全な原子性を意味しない。 | compensation |
| 一時退避 | 元ファイルや上書き先を、操作が必要とする間だけ保全すること。 | staging、backup |
| 後片付け | 一時領域・予約・資源などを解放する処理。元の失敗原因と区別する。 | cleanup |
| 段階 | 起動や操作内の意味を持つ処理区間。計画の実装順番号とは区別する。 | phase |

関連仕様: [ライブラリ変更](library/mutations.md)、[ファイルとDBの整合性](library/file-db-consistency.md)。

## 並行性と画面

| 用語 | 意味 | 対応する表記・コード |
| --- | --- | --- |
| UIスレッド | WPFの画面オブジェクトを操作するスレッド。 | UI thread、Dispatcher |
| スレッド制約 | 特定の処理・オブジェクトを指定スレッドで使う制約。 | thread affinity |
| 応答性 | 画面操作・取消等に応答できる性質。変更要求の同時実行を許可する意味ではない。 | responsiveness |
| 並行性 | 複数の処理が進行し得ること。 | concurrency |
| 並列処理 | 独立した計算等を同時に実行すること。操作の受付規則とは別。 | parallelism |
| 通知の集約 | 同じ変更で重複する通知・再計算をまとめること。受理済み作業の破棄ではない。 | coalescing、batching |
| 操作可能 | 規定の操作に必要な準備が整った状態。全起動処理の完了とは区別する。 | operable、readiness |
| ヒット判定 | 座標・入力から対象の行や画面要素を求める処理。 | hit-test |
| データ連結 | 表示とモデルの値を結び付けるWPFの仕組み。 | binding |
| 画面固有処理 | フォーカス・スクロール・選択など、View側で完結する処理。 | terminal UI behavior |

関連仕様: [起動](runtime/startup.md)、[画面](ui/README.md)。

## 解析・検証・計測

| 用語 | 意味 | 対応する表記・コード |
| --- | --- | --- |
| 解析器 | 譜面を読み、ノートやメタデータへ変換する処理。 | parser |
| 補完解析 | 不足・古い譜面情報を対象に行う解析。 | backfill |
| スコアの読込み | DB等から確定データを読取りモデルへ反映すること。譜面情報の読込みも用途を明記する。 | hydration |
| 診断 | 利用者への表示や原因調査に使う観測情報。処理結果の代用にはしない。 | diagnostic |
| テスト設計書 | 実装から独立した根拠、期待結果、許容範囲、誤実装との区別を定める作業資料。 | Test Contract Packet |
| 判定基準 | テストで結果の正否を判断する根拠。現在の実装出力だけから作らない。 | test oracle |
| テスト群 | 同じ対象・準備・資源を共有するテストのまとまり。 | fixture |
| 共通補助処理 | テスト間で共有する準備・待機・解放などの仕組み。 | helper、infrastructure |
| 検証区分 | 目的・規模・共有資源による実行の切り分け。 | profile、suite、`TestCategory` |
| 失敗再現 | 修正前の対象経路が、仕様に反する結果になることの確認。 | red evidence |
| 識別力の確認 | 意図した誤実装をテストが見逃さないことの確認。 | negative control、targeted mutant |
| 一時的な誤実装 | テストの識別力を確認するために入れ、必ず取り除く誤り。 | mutant |
| 実時間 | 定義した開始から完了までの経過時間。CPU時間や最初の表示時間と区別する。 | wall-clock time、elapsed |
| 処理量 | 一定時間に正しく完了した仕事の量。 | throughput |
| 計測点 | 名前付きの性能記録。記録範囲と完了条件を明示する。 | marker |
| 制限時間 | 実行や失敗後の後片付けに認める上限。正常完了の待ち方とは分ける。 | deadline、timeout、budget |

関連仕様: [テスト作成](development/test-authoring.md)、[検証](development/testing.md)、[性能](core/performance-and-scale.md)。

## 開発作業の分担

| 用語 | 意味 | 対応する表記・コード |
| --- | --- | --- |
| 全体ルート | 依頼全体に責任を持つエージェント。利用者への質問、単位間の調整、`dev` への統合を担う。 | root |
| 実装単位 | 独立して実装・検証・レビュー・コミットできる変更のまとまり。 | unit |
| 単位責任者 | 一つの実装単位の作業を範囲内で完結させるエージェント。複数の実装単位を並行開発する場合だけ全体ルートと分ける。 | unit owner |
| 責任者 | 担当が判断を返す先。並列開発では単位責任者、それ以外では全体ルート。 | `NEEDS_ROOT_INPUT`・`NEEDS_ROOT_DECISION` の返却先 |
| 担当 | 責任者が範囲を指定して呼ぶ専門エージェント。 | `.claude/agents`、`.codex/agents` |
| 凍結 | レビュー中の領域と判断に使う共有依存の版を固定し、読取りが終わるまで誰も変更しない状態。差分全体を一括してレビューする場合は全体が凍結範囲。読取り・検索・`git diff --check` など非変更の確認は違反にならない。 | freeze |
| 予備レビュー | 凍結範囲を、呼出しごとに新しい担当が新規コンテキストで点検する最終レビュー前の工程。 | `preflight-static-review` |
| 最終レビュー | 通常 / 重大の区分に応じた担当が独立して行う静的レビュー。 | `repo-static-review`、`critical-static-review` |

関連仕様: [エージェントによる開発作業](development/agent-workflow.md)。

## 外部形式と実行基盤の略語

| 用語 | この資料での意味 |
| --- | --- |
| DB・SQL・SQLite | DBは保存用のデータベース、SQLはその問合せ・更新言語。SQLiteは本アプリが利用するDBエンジン。 |
| JSON・XML・TSV | 設定・外部表等に使うデータ表現。TSVはタブ区切りのテキスト。許容する形と値は各機能の仕様に従う。 |
| URI・URL・HTTP(S) | URIは資源の識別表記、URLはアクセス先の表記。HTTP(S)はWeb通信。ローカルパスやファイルURIの許可範囲と混同しない。 |
| CRC32 | LR2のフォルダ識別等に使う32ビットの検査値。計算対象の文字列・文字コードはLR2連携仕様に従う。 |
| UTF-8・Shift_JIS・CP932 | 文字とバイト列の対応方式。CP932はWindowsの日本語コードページ。コード上の選択・エラー処理は譜面読取りとパス仕様を正本とする。 |
| UI・WPF・Dispatcher | UIは利用者との入出力、WPFはWindows用の画面基盤、Dispatcherは画面スレッドへ処理を渡す実行機構。 |
| HWND・DPI・IME | HWNDはWindowsのウィンドウ識別子、DPIは表示倍率の基礎となる密度、IMEは日本語等の文字入力を仲介する機能。 |
| Task・DTO・API | Taskは非同期処理の完了と結果を表す値、DTOは受渡し用のデータ、APIは呼出し側へ公開する操作の契約。 |
| DLL・ABI・SDK | DLLは動的に読み込むライブラリ、ABIはバイナリ間の呼出し規約、SDKは外部機能を利用する開発用の部品と定義。 |
| x64・AMD64・PE | この配布の64ビット実行対象と、Windowsの実行ファイル形式。ネイティブDLLの配置・形式検査に使う。 |
| TRX・FQN | TRXはテスト結果ファイル、FQNは名前空間・クラス・メソッドまで含むテストの完全修飾名。 |
| WASAPI・ASIO・DirectSound | 音声出力の接続方式。選択・初期化・共有資源の扱いは音声仕様で定める。 |
