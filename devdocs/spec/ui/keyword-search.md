# キーワード検索の入力支援

## 目的と適用範囲

検索欄の候補、履歴、お気に入り、キーボード操作と保存条件を定めます。検索式そのものの解析・一致判定は既存の検索処理を使い、入力支援の追加によって意味を変更しません。

## 用語

[共通用語集](../glossary.md)を参照します。コードの識別子は原表記を使います。

## 仕様

### 適用範囲と状態の所有

通常の譜面一覧、プレイリスト詳細、プレイ履歴は一つの保存範囲を共有します。プレイリスト一覧は独立した保存範囲を使います。候補は表示先の検索条件に適合するものだけを表示し、現在の画面では使えない保存済みの検索式を削除しません。

プレイリスト詳細の検索要求は、検索式の前後空白だけを除き、式の大小文字を保持して比較します。正規表現の `\d` / `\D`、`\s` / `\S`、`\w` / `\W` は別要求として扱い、初回表示と確定差分による局所更新で同じ意味の式を使います。通常語の大小文字無視、引用、否定、OR、無効式の診断は共通の検索処理が担当します。

`KeywordSearchAssistanceOwner` は、入力文字列、カーソル位置、表示先、変更不能な候補集合とその版、候補を閉じた条件を保持します。入力支援の計算は同期的に行い、キー入力のたびにDBを読んだり外部のロックを取得したりしません。通常の検索結果の更新に使う500ミリ秒の遅延は、候補の更新には適用しません。

`KeywordSearchSavedQueryOwner` は、保存用の接続先を明示的に受け取り、確定した順序と候補を更新します。確定と永続化の時機は[履歴とお気に入りの保存](#履歴とお気に入りの保存)に従います。

`KeywordSearchEditor` は、候補の表示、候補間の選択、区画ごとの仮想スクロール、IME、フォーカス、行内操作を担当します。画面の親が各入力欄を構成し、エディターがポップアップの開閉を管理します。

### 統合候補一覧

[統合候補一覧](../library/duplicate-files.md#統合候補一覧)の検索欄と除外欄は、共通の入力支援を個別に使います。空欄では `path:`、`folder:`、`title:`、`artist:`、`status:` を候補に出します。`status:` の値には、表示言語の「未確認」「安全」「要注意」「統合不可」をこの順で先頭に並べ、すべての理由名、段階によらない補助情報の語（「.bmx/.txtの衝突」「WAV/OGG同等」「代表TITLE不一致」「代表ARTIST不一致」）を続けます。スペースを含む値を選ぶと引用符を補います。候補は現在の行集合に関係なく選択できます。

候補の表示・適用、IME、キーボード、警告とクリアは共通の操作に従います。各欄が自分の構文警告とクリアを持ち、言語の変更は候補・警告の文言へ反映します。入力・カーソル位置・現在の行集合は保ちます。履歴とお気に入りの参照・書き込みは行わず、フィルターとヘルプは置きません。入力は各一覧で個別に保持し、一覧の更新には300ミリ秒の入力遅延を使います。

### 正規表現の表示候補

通常一覧、プレイリスト詳細、プレイリスト一覧、プレイ履歴の正規表現は、対象項目から列挙された検索候補値へ適用します。フィールド指定のない検索も同じ規則です。表示上の空文字とnullは空欄として評価し、`^$` は空欄、`.*` は空欄を含むすべての候補、`.+` は空白文字を含む一文字以上の候補に一致します。有効な否定条件はその一致を反転します。

対象項目自体がない場合と、参照先のプレイリスト名など複数値の項目に候補がない場合は、空文字の候補を追加しません。未対応項目は否定でも不一致です。通常の部分一致、空の検索語、数値の`defined` / `undefined`、無効な正規表現とタイムアウトの扱いは変えません。

正規表現の条件（`re:...`、`field:re:...`、否定形）は、`|` で選択肢へ分割せず、本体全体を一つの正規表現として評価します。正規表現かどうかと本体の範囲は、検索式の解析・保存式の比較・候補の構造判定が共有する構文識別で決め、通常値のOR（`title:alpha|beta`）とORの途中の `re:`（`title:abc|re:x` は通常値）は変えません。本体の引用は、既存の引用解除を本体全体へ一回だけ適用します。空白を含む式は `title:re:"^a b|c$"` のように本体全体を引用し、`re:"a"|"b"` のように選択肢ごとの引用は特別扱いしません。本体全体が無効な正規表現なら、条件は無効で不一致（否定でも全行不一致）となり、無効な正規表現の診断を本体全体の文字列で一件だけ出します。`title:re:a|` のように空の選択肢を含む式は、正規表現の意味どおりの一つの式として扱います。空の本体（`title:re:`、`re:""`）の扱いは変えません。プレイ履歴の `date:re:` も同じ規則に従います。

`date` / `year` / `month` は、プレイ履歴ではDATE、プレイリスト詳細ではADD DATE、プレイリスト一覧ではLAST UPDATEの日時を検索します。日付・日時・範囲・年・月の書式、不正な値の扱い、`date:re:` の候補は3画面で共通で、[プレイ履歴の検索と整列](../playlist/play-history.md#検索と整列)に従います。検索語の書式は検索式の構築時に一度だけ解析し、行との照合では解析済みの条件を使います。

フィールド指定のない検索語（正規表現を含む）が日付を対象にするのは、プレイ履歴だけです。プレイリスト詳細と一覧では、URLや数字を探す検索に追加日時・更新日時だけが一致した行を混ぜないため、対象にしません。通常一覧、統合候補一覧、整理候補一覧では3項目とも未対応です。

通常一覧とプレイリスト詳細の `RATE` は表示では百分率、検索では0～1の数値です。数値条件 `rate:>=0.8` は80%以上に一致し、正規表現 `rate:re:^0[.]8$` は80%の小数表記に一致します。正規表現の候補は、現在の文化圏によらない小数点の数値文字列です。プレイ履歴のRATE検索は未対応です。

通常一覧とプレイリスト詳細の `WAV`・`BGA`・`MOVIE` は、`wav` / `bga` / `movie` で検索します。検索上の値は、列に表示する整数の百分率を100で割った0～1の数値で、`wav:1` は100%、`wav:<1` は不足のある譜面に一致します。列が「-」の行は未定義で、`undefined` に一致し、数値条件には一致しません。未定義には、その種類のリソースを使わない譜面と未検査の譜面の両方を含み、区別しません。正規表現は文化圏によらない小数点の数値文字列へ適用し、未定義の行は空欄として評価します。項目指定のない検索語は、これらの値を対象にしません。プレイ履歴、プレイリスト一覧、統合候補一覧では未対応項目です。

プレイリスト詳細の `base` は、未所持行の本体候補の有無を真偽値で検索します。一致の条件、所持行と否定の扱い、正規表現の候補値は[未所持行の本体候補](../playlist/base-candidates.md#検索)に従います。通常の譜面一覧、プレイ履歴、プレイリスト一覧、統合候補一覧では未対応項目です。

### 候補の内容

入力欄にフォーカスを当てたとき、文字列、カーソル位置、表示先、候補集合の版が変わったときに候補を再計算します。

| 入力の状態 | 表示する区画 |
| --- | --- |
| 空 | 空でない「お気に入り」「現在の画面で使える履歴」「検索項目」をこの順に表示する |
| 検索項目の名前を入力中 | 一致する検索項目を表示する |
| 候補値を持つ項目の値を入力中 | 定義済みの値、または現在のプレイリスト等から受け取った値を表示する |
| 任意文字列、正規表現、候補に一致しない入力 | ポップアップを閉じる |

プレイリスト一覧専用の項目には `output:` を含みます。通常一覧の項目を無条件に共用しません。お気に入りに追加した検索式は履歴の保存値から消さず、表示上の重複を抑えます。お気に入りから外すと、現在の画面に適合する履歴として再び表示できます。

### 候補値

| 検索項目 | 挿入する値 |
| --- | --- |
| 通常一覧のクリア状況 | `nosong NP F AE LAE EC NC HC EXH FC PF MAX`。`defined` / `undefined` は出さない |
| 履歴の `clear` / `oldclear` / `newclear` | 上記と `defined undefined` |
| 通常一覧とプレイリスト詳細の `rank` / `djlevel` / `dj` | `F E D C B A AA AAA MAX NP defined undefined` |
| 難易度 | `beginner normal hyper another insane defined undefined` |
| 判定 | `veryhard hard normal easy veryeasy defined undefined` |
| `judge%` / `judgepct` | `defined undefined` |
| 譜面の特徴 | `ln mine random lnmode cn hcn stop scroll defined undefined` |
| レベル、BPM、長さ、ノート数、ロングノート数、スクラッチ数、TOTAL、T/N、密度、最大密度、終盤密度、変速回数 | `defined undefined` |
| 未定義を許す率・得点・コンボ・BP | `defined undefined` |
| `wav` / `bga` / `movie` | `defined undefined` |
| 履歴の確定状態 | `true false` |
| プレイリスト詳細の `base` | `true false` |
| 履歴とプレイリスト詳細の `month` | `1` ～ `12` |
| 履歴の `type` / `kind` | `score bp clear combo play` |

`playlist` / `ref` / `table` の値は、変更不能なプレイリスト候補集合から得ます。大小文字を区別せず前方一致で絞り、重複を除いて並べます。必要な引用符とエスケープを挿入します。`re:` で始まる名前も大小文字を問わず引用し、正規表現の指定ではなく名前全体を通常の検索値として適用します。解析側の別名 `undef` / `null` が使えても、候補からの挿入は `undefined` に統一します。未所持は `nosong` を挿入します。

通常一覧とプレイリスト詳細で、`rank:NP` とその項目別名は現在の成績で未プレイの譜面に一致します。大小文字を区別しません。プレイ済みの譜面では、保存クリアがNPでも、ランクが不明でも一致しません。`rank:F` は記録上のランクがFの場合に一致し、`defined` / `undefined` はランク値の有無を判定します。`clear:NP` はクリア状況のNPを検索します。

### 候補の適用と古い候補の拒否

検索項目の適用は、カーソルを含む項目名全体と既存のコロン一つを `field:` の形へ置換します。項目名の先頭・途中・コロン直前、コロン未入力でも、先頭の否定記号・値・前後の条件を残し、末尾の空白は追加しません。

値の適用は引用の有無によらず現在の値全体を置換します。ORではカーソルを含む選択肢全体だけを置換し、他の選択肢と前後の条件を維持します。引用開始直前も同じ範囲を使い、必要な引用符とエスケープを挿入します。後ろにOR選択肢が続く場合は空白を足さず、置換値末尾へカーソルを移します。通常値または最後のOR選択肢では、直後の区切りを一つのASCII空白へ整えて、その後ろへカーソルを移します。`playlist:aXYZ` の `a` 直後で `Alpha` を選ぶと `XYZ` は残さず、`clear:EXH` の `E` 直後で `EC` を選ぶと値全体を `EC` にします。

構造の判断には検索式の解析・保存式と共通のトークン全体の走査を使い、カーソル左側は候補の前方一致に使います。正規表現の値は先頭や `re:` の途中でも通常候補を出しません。正規表現を持つ項目名の補完と、引用された通常値 `"re:mix"` の補完は利用できます。履歴・お気に入りの適用は検索欄全体を置換し、その検索式を履歴へ保存します。

候補は、文字列、カーソル位置、表示先、候補集合の版、置換範囲に対応します。適用時にいずれかが異なる場合は適用を拒否して再計算します。古い置換範囲を新しい文字列へ使いません。

選択を維持する行本人の識別は、適用可否に使う入力状態の識別と分けます。お気に入り・履歴は種別と保存式本文、項目・値は種別と挿入内容で照合します。同じ行が残る再表示では選択を維持し、選択行が消えた場合は未選択にします。同値再計算や言語変更の後も、行内操作の対象は行本人の識別で表示中の行へ解決します。保存IDや保存形式は追加しません。

### 閉じる操作とフォーカス

フォーカスを失うか、ウィンドウが非アクティブになると候補を閉じます。Escで閉じた場合は、同じ文字列・位置・表示先・候補集合の版に限り再表示を抑制します。いずれかが変われば抑制を解除し、Ctrl+Spaceでは明示的に再計算して開きます。

候補を選ぶときと適用するときは入力欄にキーボードフォーカスを残します。スクロールで行を再利用・新規表示したときも、各区画の強調行と適用対象を一致させます。

| キーと条件 | 結果 |
| --- | --- |
| ↑・↓ | 区画をまたいで候補を選び、先頭と末尾で折り返す。 |
| → | 通常のカーソル移動。 |
| Enter・Tab（↑・↓またはCtrl+Spaceで選択表示中） | 選択した候補を適用する。 |
| Enter（未選択） | 候補を適用せず、入力のまま履歴へ確定。Escと同じ条件で閉じ、処理済みにする。 |
| Tab（未選択・修飾なし）で、項目名または値の候補を表示中、接頭辞が1文字以上 | 先頭候補を適用して処理済みにする。置換範囲・カーソル位置・古い候補の拒否は選択時と同じ。 |
| Tab（未選択）で、空欄・空白のみ、接頭辞なし、候補なし | 文字列を変えず通常のフォーカス移動に任せる。離脱時に履歴を一度確定する。 |

IMEの変換確定に使ったEnterでは候補を適用しません。Tabの方向は入力時の修飾キーに従い、補完したTabでは履歴を確定しません。接頭辞は候補の前方一致に使った文字列で判定し、画面で再解析しません。値ではカーソルを含むOR選択肢の引用符を除き、正規化したものを使います。`clear:`、`title:x `、`clear:"` の直後は0文字です。空欄などでお気に入り・履歴・全項目が出ていても、Escや未選択Enterで閉じた後も補完しません。

ウィンドウ内で入力欄とそのポップアップ以外をクリックすると、ポップアップが既に閉じていてもキーボードフォーカスを解除します。入力欄・所有Popup・その行内ボタンの内部移動では候補を保ちます。行内ボタンから一覧や別の検索欄へ移る場合も、元の検索部品だけが履歴確定とBlurを一回行います。入力欄とPopupの `LostKeyboardFocus`、外側クリックは同じ離脱処理へ接続します。

同値の表示通知では候補の行を再生成しません。言語・テーマなど表示だけの変更では候補・選択・区画のスクロール位置を維持し、再利用した行内ボタンのツールチップとアクセシビリティ名も現行言語へ更新します。管理主体と候補集合の版は現在値へ更新します。ウィンドウの非アクティブ化・管理主体の交換・`Unloaded` は表示とフォーカスの終端として扱い、古い候補、保留中のフォーカス移動と行内ボタンの論理フォーカスを失効させ、履歴の確定は追加しません。履歴の確定を伴う通常のフォーカスの離脱とは区別します。`Unloaded` を機能の管理主体の最終終了とはせず、再び読み込まれたときに購読を戻します。

通常検索（譜面一覧・プレイリスト詳細・プレイ履歴）とプレイリスト一覧の外側の警告ツールチップ・開いているヘルプも、同じ入力・文脈のまま言語変更へ追従します。各機能の管理主体が既存の警告の整形とヘルプの通知を行い、検索の再実行・サマリー再取得・入力や文脈の再代入は行いません。入力文字列・カーソル位置・候補集合の版・候補選択・履歴・お気に入り・保存値を維持します。`MainWindow` の既存の表示接続・切離しで両方の管理主体のリソースの購読を接続・解除し、重複購読を防ぎます。切離し・閉鎖後は表示通知を送らず、再接続時は現在の資源へ同期します。

検索欄のクリア操作は、入力イベントの受付時に対応する検索文字列を同期的に空にし、フォーカスを維持・復帰させ、空入力の候補を直ちに表示します。検索結果の更新には各欄の入力遅延を適用します。

### 履歴とお気に入りの保存

お気に入りの件数に上限はなく、最後に追加したものを先頭に置きます。履歴は新しい順に20件まで保存します。履歴・お気に入りの追加、削除、復元と表示上の重複抑制には同じ保存式の比較規則を使います。保存前の整形はCRとLFをそれぞれ一文字の空白へ置換し、前後の空白を除く処理だけとします。通常部分は `OrdinalIgnoreCase`、構文上の正規表現本体は `Ordinal` で比較し、`re:` や項目名の大小文字は区別しません。正規表現が不正でも本体の原文を区別します。内部の空白・タブ、引用・エスケープ、式の順序、項目の別名、意味的に同値な正規表現を新たに正規化しません。引用された `re:`、ORの途中にある `re:`、Windowsドライブ名は検索パーサーと同じ構文識別に従います。保存形式は一行ごとのBase64で、不正な行を許容する既存の読込み規則を維持します。削除は現在の保存範囲で一致する正規化済みの検索式だけを対象にします。

履歴への追加は即時に候補へ反映し、終了時に保存します。明示的な一件の削除は、対象を除いた保存の成功後に確定します。失敗時は削除前の候補を表示し続けます。成功した削除は終了時の保存でも維持します。お気に入りの追加・削除は即時に採用し、[通常項目として非同期で保存](../runtime/settings-persistence.md#通常項目の非同期保存)します。

お気に入りの行には削除、履歴の行にはお気に入りへの追加と削除のボタンを持たせます。これらの操作は検索式を適用せず、検索条件も変えません。マウス操作で入力欄から不要にフォーカスを奪いません。

### 行内ボタンと表示

お気に入り・履歴は各区画で最大5行、検索項目・値は各区画で最大10行を表示し、超過分は区画ごとに仮想スクロールします。全区画を包む共通スクロールは置きません。

入力欄からShift+Tabを押すと、選択中の保存済み検索式の最初の行内ボタンへ移ります。対象がなければ表示中の最初の操作可能な行を使います。お気に入りは削除、履歴は追加、削除の順です。Tab / Shift+Tabでボタンと入力欄の間を移動しても候補を閉じません。ボタンはEnter / Spaceで操作でき、操作後は入力欄へフォーカスを戻します。Escで入力欄へ戻った場合は候補の再表示を抑制します。

候補は入力欄の下辺から所定の間隔を空けて配置し、開く前に入力欄の実際の幅を取得します。ポップアップの外側の内容幅を丸め誤差の範囲で入力欄へ揃え、固定幅にしません。長い検索式は一行の省略表示にしますが、保存値や適用文字列を切り詰めません。

行にマウスを重ねたときは、行内ボタンも含めた一行として強調します。アイコンの意味と読みやすさは明暗両テーマで維持します。保存済み検索式の本文に付けるツールチップは現在の検索式全文、適用操作のアクセシビリティ名は現在の表示文字列です。行の再利用後も古い内容を残しません。検索項目・値には検索式全文のツールチップを付けず、各ボタン固有の名前・説明を優先します。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 通常一覧とプレイリスト詳細のDJレベルNP、F・定義済み・クリアNPとの区別 | [検索式](../../../BeMusicSeeker/ViewModels/Search/GridKeywordSearchQuery.cs)、[補完値](../../../BeMusicSeeker/ViewModels/Search/KeywordSearchCatalog.cs) | [検索式テスト](../../../tests/BeMusicSeeker.Core.Tests/Search/GridKeywordSearchQueryTests.cs)の `MatchesScore_RankNpUsesPlayStateAndPreservesManualRankAndClearTerms` と `KsaCatalog_ExactAuthoritySetsCoverEveryFieldAliasAndContext`。 |
| 表示先ごとの候補、入力と適用、古い候補の拒否 | [`KeywordSearchAssistanceOwner`](../../../BeMusicSeeker/ViewModels/Search/KeywordSearchAssistance.cs) | [`KeywordSearchPresentationTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Search/KeywordSearchPresentationTests.cs) / [`KeywordSearchPresentationTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Search/KeywordSearchPresentationTests.cs)、[`GridKeywordSearchQueryTests`](../../../tests/BeMusicSeeker.Core.Tests/Search/GridKeywordSearchQueryTests.cs)、[`ChartListFilterViewModelTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/ChartList/ChartListFilterViewModelTests.cs)、[`ChartListFilterViewModelTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/ChartList/ChartListFilterViewModelTests.cs)、[`PlaylistWorkspacePresentationStateTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspacePresentationStateTests.cs) / [`PlaylistWorkspacePresentationStateTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistWorkspacePresentationStateTests.cs) |
| 値全体とOR選択肢の置換、特殊文字の引用・エスケープ・前後句・caret | 同上 | `GridKeywordSearchQueryTests.KeywordSearchAssistance_ReservedPrefixCandidatesRemainLiteralThroughParser` が実候補の適用結果をparserへ渡し、通常名としての一致と予約prefixを除いた名前への不一致、後続条件と保持したOR選択肢を確認する。`KeywordSearchAssistance_CompletionSurvivesSavedQueryRoundTripAndReediting` は補完から実検索・保存・空入力・再適用・再編集まで原文と結果集合を確認する。 |
| 正規表現の意味を保持した詳細要求、初回と局所更新の一致 | [`PlaylistRequestFactory`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistRequestFactory.cs)、[`PlaylistDetailVirtualView`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistDetailVirtualView.cs) | `GridKeywordSearchQueryTests.MatchesChartList_RegexCharacterClassCasePreservesMeaning` は通常一覧の表示行とsource行で単一バックスラッシュの6式を評価する。`PlaylistViewPipelineTests.PlaylistRegexRequest_CharacterClassSwitchBuildsDistinctInitialViews` は実factoryから要求合流と初回表示を確認し、実DBへのMEMO保存・譜面TITLE確定後の集合は `PlaylistCatalogViewChangeTests.TitleRegex_EntryMemoCommitsPreserveMembershipAndMetadataChangesReevaluate` が分担する。 |
| RATEの数値・正規表現検索 | [`GridKeywordSearchQuery`](../../../BeMusicSeeker/ViewModels/Search/GridKeywordSearchQuery.cs) | `GridKeywordSearchQueryTests.RateSearch_NumericAndRegexUseInvariantFractionAcrossRowSources` が、通常一覧の二入口と表詳細をen-US/de-DEで確認する。表示の百分率は `CustomTableColumnFactoryTests` と履歴表示テストが分担する。 |
| WAV・BGA・MOVIEの数値・未定義・正規表現検索、未対応画面の診断、候補 | [`GridKeywordSearchQuery`](../../../BeMusicSeeker/ViewModels/Search/GridKeywordSearchQuery.cs)、[`KeywordSearchCatalog`](../../../BeMusicSeeker/ViewModels/Search/KeywordSearchCatalog.cs) | `GridKeywordSearchQueryTests.ResourceHealthSearch_FractionDefinedRegexAndFieldIndependenceAcrossRowSources` が、通常一覧の二入口と表詳細をen-US/de-DEで、0～1の数値条件、未定義、正規表現、3項目の独立、項目指定のない語への非混入を確認する。`ResourceHealthFields_UnsupportedContextsMismatchAndReportUnknownField` がプレイ履歴・プレイリスト一覧・統合候補一覧での不一致と未知の項目の診断を、`KsaCatalog_ExactAuthoritySetsCoverEveryFieldAliasAndContext` が値の候補の集合を、`KeywordSearchPresentationTests.KsaResourceHealthFields_CandidatesOnlyInChartListAndPlaylistDetail` と `BuildKeywordSearchHelpText_ContainsContextFields` が画面ごとの候補とヘルプの項目を確認する。表示の百分率と「-」は `CustomTableColumnFactoryTests` が分担する。検査結果が変わったときの行の出入りは、通常一覧の確定差分に検索と同じ判定を適用する既存の経路に従う。ヘルプの項目一覧を6言語で揃えることは静的レビューで確認する。 |
| プレイリスト詳細の `base`（真偽の語、否定、OR、正規表現、項目指定のない語、未対応画面の診断、候補、ヘルプ） | [`GridKeywordSearchQuery`](../../../BeMusicSeeker/ViewModels/Search/GridKeywordSearchQuery.cs)、[`KeywordSearchCatalog`](../../../BeMusicSeeker/ViewModels/Search/KeywordSearchCatalog.cs)、検索ヘルプのリソース | `GridKeywordSearchQueryTests` の `BaseSearch_TrueFalseNegationRegexAndUnqualifiedTerms`（A・N・Oの3値の行に対する一致、大文字小文字、`finalized` などの非受理）、`BaseField_UnsupportedContextsMismatchAndReportUnknownField`、`KsaCatalog_ExactAuthoritySetsCoverEveryFieldAliasAndContext`（値の候補）と、`KeywordSearchPresentationTests` の `KsaBaseField_CandidatesOnlyInPlaylistDetail`、`BuildKeywordSearchHelpText_ContainsContextFields` |
| プレイリスト詳細の追加日時と一覧の更新日時の `date` / `year` / `month`（書式、範囲、否定、OR、正規表現、不正値、項目指定のない語、未対応画面、候補、ヘルプ） | [`GridKeywordSearchQuery`](../../../BeMusicSeeker/ViewModels/Search/GridKeywordSearchQuery.cs)、[`DateSearchTerm`](../../../BeMusicSeeker/ViewModels/Search/DateSearchTerm.cs)、[`KeywordSearchCatalog`](../../../BeMusicSeeker/ViewModels/Search/KeywordSearchCatalog.cs)、検索ヘルプのリソース | `GridKeywordSearchQueryTests` の `DateSearch_PlaylistDetailAndSummaryFollowPlayHistorySemantics`（四つの日時に対する一致行）、`DateSearch_InvalidTermsMismatchAndWarnInPlaylistContexts`（不一致と日付の警告）、`DateFields_UnsupportedContextsMismatchAndReportUnknownField`（未対応画面の診断）。`KeywordSearchPresentationTests` の `KsaDateFields_CandidatesFollowContext` と `BuildKeywordSearchHelpText_ContainsContextFields` が項目・月の候補とヘルプを確認する。書式と不正値の網羅は `GridKeywordSearchQueryTests.MatchesPlayHistoryRow_` の日付の検証が受け持つ。 |
| 空欄と候補不存在の正規表現、表示日時、BP投影 | [`GridKeywordSearchQuery`](../../../BeMusicSeeker/ViewModels/Search/GridKeywordSearchQuery.cs)、[`DateTimeDisplayFormatter`](../../../BeMusicSeeker/ViewModels/DateTimeDisplayFormatter.cs)、`CustomTableColumnFactory` | `GridKeywordSearchQueryTests.MatchesRegex_DisplayBlankCandidatesAreEvaluated` と `MatchesRegex_BlankCandidateDiffersFromAbsentCandidates` が各入口の空欄・空白・非空と0候補を区別する。`MatchesPlayHistoryRow_DateRegexIncludesDisplayedTimestamp` はLR2/beatorajaの実投影とDATE列の秒表示、旧日付候補を確認する。`MatchesScore_MinBpProjectionPreservesMissingAndRecordedValues` は共通投影のBP欠損・0・正数から3入口の検索を確認し、取得元の欠損変換はスコア取得側へ分担する。`PlaylistCatalogViewChangeTests.MemoBlankRegex_InitialAndCommittedUpdatesUseSamePredicate` は実MEMO保存による同じ一覧への離脱・再加入とDB確定を確認する。 |
| 履歴の削除の保存成功後の確定と失敗時の不変性、お気に入りの即時採用と再試行 | [`KeywordSearchSavedQueryOwner`](../../../BeMusicSeeker/ViewModels/Search/KeywordSearchSavedQuery.cs) | [`KeywordSearchSavedQueryStoreTests`](../../../tests/BeMusicSeeker.Core.Tests/Search/KeywordSearchSavedQueryStoreTests.cs)、[`ApplicationCompositionTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/ApplicationCompositionTests.cs) / [`ApplicationCompositionTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ApplicationCompositionTests.cs) |
| 保存式の文法に沿う同一性、regex原文、旧Base64形式と上限 | [`GridKeywordSearchSyntax`](../../../BeMusicSeeker/ViewModels/Search/GridKeywordSearchSyntax.cs)、[`KeywordSearchSavedQueryComparer`](../../../BeMusicSeeker/ViewModels/Search/KeywordSearchSavedQueryComparer.cs)、履歴・お気に入りstore | `KeywordSearchSavedQueryStoreTests.KsaHistory_AddEntryUsesSyntaxIdentityAndPreservesOtherOrder` が構文条件と順序、`KsaStores_LegacyRowsPreserveRegexIdentityAndLineNormalization` が独立Base64行の復元と両serializer出力、`KsaFavorites_RegexIdentitySurvivesPinUnpinDeleteAndReconstructionInBothScopes` が両保存範囲のpin・解除・削除・再構築を確認する。`KeywordSearchPresentationTests.KsaSavedRowApply_ReplacesWholeQueryAndCommitsHistory` は原文適用と反対文字クラス履歴の保持を分担する。比較が検索条件全体の解析・Regex生成を呼ばないことは静的レビューで確認する。 |
| 正規表現本体の縦線、無効式の診断 | [`GridKeywordSearchQuery`](../../../BeMusicSeeker/ViewModels/Search/GridKeywordSearchQuery.cs) | `GridKeywordSearchQueryTests.MatchesRegex_PipeInsideBodyIsOneExpression` が本体全体の一式評価と引用・否定・通常ORの不変を、`GetDiagnostics_InvalidRegexBodyInvalidatesWholeConditionWithOneDiagnostic` が無効式の全行不一致と診断一件（値は本体全体）を、`MatchesPlayHistoryRow_DateRegexIncludesDisplayedTimestamp` が履歴DATEを確認する。 |
| 現在modifier・IME判定、仮想化後の選択・強調・適用、区画横断と折返し、言語変更での行再利用 | [`KeywordSearchEditor`](../../../BeMusicSeeker/Views/Search/KeywordSearchEditor.xaml.cs) | [`MainWindowChartPresentationWpfTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowChartPresentationWpfTests.cs)の `SearchEditor_LargeFavoritesVirtualizeOffViewportRows` は言語往復後も同じ行内ボタンの説明を更新して選択・入力・各scrollを保持することを含む。`SearchEditor_NavigationAndImeKeepInputLifecycleOwnedByEditor`、`SearchEditor_ActiveImeCompositionRoutedEventsDoNotApplyOrCommitHistory` と共に共通入力境界と実WPFの接続・生成を確認する。`SearchEditor_UnselectedEnterKeepsInputAndTabCompletesTypedPrefixWhileSelectedCandidateApplies` は両検索欄の未選択Enter、未選択Tab（1文字以上の項目名・値での先頭候補の補完、空欄・0文字・Esc後の不変、補完時の履歴非確定と離脱時の一回確定）、選択済み候補（先頭以外）の適用を確認する。補完可否の文字数判定は `KeywordSearchPresentationTests.KsaPresentation_UnselectedTabCompletionRequiresTypedPrefix`（Core）が候補を作る側の接頭辞と一致させて確認する。 |
| 保存行本人の選択維持、所有Popupからの離脱、保留focusの寿命 | 同上 | `SearchEditor_SavedRowSelectionSurvivesActionRoundTripAndClearsOnRemoval` はCtrl+Spaceの同値再計算後も選択した保存行のボタンへ移動できること、`SearchEditor_LargeFavoritesVirtualizeOffViewportRows` は言語往復後のボタン往復と同候補適用を含む。`SearchEditor_OwnedPopupFocusTransitionsEndOnlyTheDepartedEditor`、`SearchEditor_PendingActionFocusIsInvalidatedAtEachLifetimeBoundary` と共に実部品の入力・focusイベント接続と保存状態・閉鎖通知を確認する。古い入力の拒否と同値通知・Blur冪等は `KeywordSearchPresentationTests.KsaRevisionCandidate_*` / `KsaLifecycle_*` が分担する。OSの物理フォーカス・IME・キー操作は[利用者に推奨する実機確認](../development/testing.md#利用者に推奨する実機確認)へ分ける。 |
| 外側の警告・ヘルプの言語更新と購読寿命 | [`ChartListFilterViewModel`](../../../BeMusicSeeker/ViewModels/ChartList/ChartListFilterViewModel.cs)、[`PlaylistWorkspaceViewModel.KeywordSearch`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.KeywordSearch.cs)、MainWindowの表示接続・切離し | `ChartListFilterViewModelTests.KeywordSearchLanguage_RefreshesOnlyAttachedPresentation` が通常・詳細・履歴の各文脈と警告あり／なし、`PlaylistWorkspacePresentationStateTests.PlaylistSummaryKeywordSearchLanguage_RefreshesOnlyAttachedPresentation` が表示中サマリーの行・世代保持を確認する。両ownerで二重接続・切離し中の無通知・再接続同期と、検索／再取得なし・入力支援／保存値保持を分担する。`MainWindowChartPresentationWpfTests.SearchLanguage_UpdatesOuterBindingsAndDetachesBothOwnersAfterClose` が両入口の実Tooltip・開いたhelp本文へのBinding、入力・caret・候補選択保持、実Close完了後の両ownerの通知停止を確認する。 |
| 表示文字列の言語間整合 | 表示リソースと各言語の辞書 | [`LocalizationResourceParityTests`](../../../tests/BeMusicSeeker.Core.Tests/Localization/LocalizationResourceParityTests.cs) |
| 統合候補一覧の補完、警告とクリア、保存範囲の分離 | `KeywordSearchEditor`、`DuplicateMergeCandidateListOwner`、[`DuplicateMergeVerificationPresentation`](../../../BeMusicSeeker/ViewModels/Maintenance/DuplicateMergeVerificationPresentation.cs) | `KeywordSearchPresentationTests.CandidateListAssistance_` は項目・段階・理由・段階によらない補助情報の語の候補と構文診断を確認する。[`MainWindowDuplicateCandidateListWpfTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowDuplicateCandidateListWpfTests.cs) の `CandidateList_SearchEditorsKeepCompletionAndDiagnosticsIndependent` は両欄の候補・適用・0件・表示言語・警告とクリア・保存式への非影響を確認する。検索と除外の行・グループ単位の採否は[統合候補一覧のテスト](../library/duplicate-files.md#実装とテストの対応)が分担する。 |

## 関連資料

[一覧表示](table-view.md)、[外観](appearance.md)、[プレイ履歴](../playlist/play-history.md)、[WPFの検証方法](../development/ui-test-isolation.md)。
