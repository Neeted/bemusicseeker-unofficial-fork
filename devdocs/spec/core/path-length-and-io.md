# 長いパスとファイル入出力

## 目的と適用範囲

譜面とリソースの読取り、内部のファイル変更、走査の完全性、長いパスと外部アプリとの互換性を定めます。DB行の文字列としての同一性は別の責務であり、[パスによる識別](path-identity.md)を参照します。

## 用語

[共通用語集](../glossary.md)の入力の完全性を使います。

| 用語 | 意味 |
| --- | --- |
| 拡張長形式 | Win32の長いパス用の `\\?\` 付きの表記。保存用の通常のパスとは分け、実際のI/Oの直前に変換する。 |
| 完全な走査 | 対象範囲を、成功かつ打切りなしで列挙できた結果。個別の譜面の詳細解析の成功とは別。 |
| 正規のI/O窓口 | 長いパスへの変換、再試行、診断を一か所で担う、下表の入口。 |

## 仕様

### 保存形式と実ファイルの操作

新しく生成する保存用のパスは通常の絶対パスとし、ドライブ・UNCの `\\?\` 接頭辞をDBやモデルへ保存しません。通常のパスに安全に戻せない `\\?\Volume{...}` や `\\?\GLOBALROOT` は、接頭辞を外しただけの別の場所へ変換しません。既存のDBキーの照合は、元の完全一致の文字列を維持します。

実ファイルのI/Oでは、正規のI/O窓口が必要に応じて拡張長形式へ変換します。内部で読める長いパスの譜面は通常どおり登録します。内部で読めることと、LR2などの外部アプリで使えることは、別に判定します。

LR2の従来のパス長を超えるBMSは、登録したうえで、LR2互換の警告を付けます。OpenLR2の挙動までは、同じ警告で断定しません。ルートの登録では、単体モードでも、CP932で `root + separator + "a.bms"` を符号化でき、その長さが `Lr2CompatibilityEvaluator.MaxLegacyPathBytes` 以下であることを確認します。

### 正規のI/O窓口

| 用途 | 入口 |
| --- | --- |
| 譜面の内容・ハッシュ・ファイル時刻 | `ChartFileContentReader.ReadBuffer` / `ReadSnapshot` / `CreateSnapshot`、`LongPathFileSystem.ReadAllBytes` / `OpenRead` / `GetLastWriteTimeUtc` |
| 存在確認・列挙 | `LongPathFileSystem.FileExists` / `DirectoryExists` / `EntryExists`、各 `Enumerate*`、直下を一回でファイルと子に分ける `ListDirectory` |
| 内部の直接のコピー・公開 | `LongPathFileSystem.CopyFile` / `CopyDirectory` / `PublishFile`、`AtomicFileWriter.Write` |
| 利用者の操作に伴う変更 | `IFileMutationService` のディレクトリ作成、ファイル・ディレクトリの移動、直接削除、時刻設定 |

パスを指定するBMS・BMSON・譜面情報の解析APIも、この窓口で読みます。

`IFileMutationService` は、読取り専用属性の補正、既存の短時間の再試行、診断、`FileMutationException` への集約を担当します。各利用側に、独自の再試行を重ねません。

`AtomicFileWriter` は書込みが完了した内容だけを公開します。LR2の `config.xml` とプレイリストのSQLバックアップも同じです。公開前に保存先を削除せず、所有していない一時ファイルをまとめて消しません。失敗は成功扱いにしません。

### 長いパスへの対応範囲

長いパスへの対応は、初期化の読取りだけに限定しません。次の処理は正規のI/O窓口を使います。変更操作は、さらに[ライブラリ変更](../library/mutations.md)の受付・通知・ロックの境界に従います。

- ルートの走査、譜面・音声リソースの読取り、譜面のテキスト、`folderinfo.txt`、`.lr2folder`。
- 導入・移動・削除・拡張子の変更・統合・上書き。
- beatoraja出力と管理ファイルの整理、LR2カスタムフォルダとバックアップ。

IRキャッシュ、設定、取込み・出力の補助、外部連携の一部、同梱メタデータ、テストデータ、ログ、配布スクリプトなどは、各機能が個別のI/O契約を持ちます。`System.IO` を直接使っていることだけで譜面管理の欠陥と断定せず、その対象パスと変更範囲で評価します。

### 完全な走査だけを反映する

ライブラリへ反映する走査は、`Success == true`、`IsComplete == true`、`ScanLimitExceeded == false` のすべてを満たす場合だけ、反映の根拠に使えます。Everythingを利用できず管理側で走査する場合も、条件は同じです。

ルートの不在、子ディレクトリの列挙失敗、メタデータの取得不能、上限超過などで対象を完全に列挙できなければ不完全とします。例外は[リンク切れの再解析ポイント](#リンク切れの再解析ポイント)だけです。

日時・サイズを使わない音声・画像・動画は、管理側の全件列挙でメタデータを取得しません。列挙できた時点の存在だけを根拠に、完全な結果へ含めます。譜面、TXT、ディレクトリと、日時・サイズを使う指定にも一致するファイルは、従来どおり取得し、取得できなければ不完全とします。

管理側でファイルの項目を集める探索は、ファイルの列挙と子フォルダの探索でフォルダを二度読まず、フォルダごとに直下を一回だけ列挙します。列挙に失敗したフォルダは、ファイルと子フォルダの両方を得られなかったものとして、失敗を一件だけ記録します。ディレクトリの項目も求める指定では、その収集が別に各フォルダの直下を列挙し、失敗も別に記録します。

`LibraryFileScanPipelineOwner.ApplyFileScanDiff()` と `BmsLibraryInitializationService.ApplyFileScanDiff()` は不完全な入力を拒否します。正常な空とは扱わず、追加・更新・削除・LR2同期・リソース索引の置換を行いません。既存のDB、スコア、保留パッケージの読込みは継続できます。

#### リンク切れの再解析ポイント

管理側の全件列挙（`FastRootFileEnumerator`）は、登録ルート配下の壊れたリンクだけで全走査が止まらないよう、次の規則を使います。`FastDirectoryFileScanner` など同じ列挙を使う経路に適用し、[推定用探索の上限](#推定用探索の上限)を設けた列挙には適用しません。

| 条件 | 結果 |
| --- | --- |
| 登録ルート自身の失敗 | リンク切れはルート不在とし、走査は不完全。別の登録ルートの配下に登録したルートも同じ。 |
| 登録ルートより下で列挙・メタデータ取得が不存在（ファイルまたはパスが見つからない）で失敗し、対象自身の属性が再解析ポイント（ジャンクション、シンボリックリンクなど）。メタデータを取得しないファイルは、この判定の対象にならない | その項目だけを飛ばし、走査は完全なまま続行する。リンク先が削除された場合とドライブが一時的に利用できない場合を区別しない。 |
| 再解析ポイント以外での失敗、対象自身の属性取得不能、または権限不足など不存在以外の失敗 | 走査は不完全。 |
| 正常なリンク | リンク先を辿る。 |

属性はリンク先がなくてもリンク自身から取得できます。正常な項目には追加の確認をしません。飛ばしたリンク自身と配下はファイル・ディレクトリの結果に含めず、既存の登録は通常の削除差分として反映します。パスと理由を同じ列挙の中で項目ごとに一行だけ `application.log` へ警告として記録します。

#### Everythingへの接続と応答の検査

接続先は、無名のインスタンス、1.5aのインスタンスの順に選び、それぞれ現在のセッションの番号が付いたパイプを、番号のない従来の名前より先に試します。次の候補へ進むのはパイプが存在しない場合だけです。アクセスの拒否などで開けない場合に別の索引へ進むと、異なる範囲の結果を採用し得るため、失敗とします。すべて存在しなければ100ミリ秒の間隔で最大20周試します。一回の走査の問い合わせは、追加の照会も含めて、最初に選んだ接続先へ送ります。接続後に失敗しても別の接続先へ送り直さず、選択は次の走査へ引き継ぎません。他のセッションの番号が付いたパイプの探索、固定のセッション番号の使用、別の端末への接続は行いません。

使用中のパイプは、空くまで一回の接続につき通算30秒まで待ちます。これは空きを待つ時間だけの上限で、検索全体と、接続後の送受信には時間制限を設けません。接続を保ったまま応答が止まれば、走査や探索も終わらずに待ち続けます。これは意図した非保証です。並列の問い合わせの一つが失敗した場合は、接続待ちと送受信中の他の問い合わせを取り消し、すべての終了と接続の破棄を待ってから全体を失敗とします。失敗が重なった場合は、内部の不具合・資源不足・この走査に由来しない取消を、発生の順によらず優先して伝えます。なければ最初の問い合わせの失敗を伝えます。

応答は最後の区切りまで受信し、件数・属性・項目の種類・文字列の符号化と、余剰がないことを確かめてから成功とします。途中の切断、件数の不一致、不正な文字列は問い合わせ全体の失敗です。失敗した項目を飛ばして部分集合を成功にせず、既存の管理側の代替走査と完全性の判定へ伝えます。両方が失敗した場合は、両方の原因を理由に残します。内部の不具合や資源不足など、問い合わせの失敗ではない例外は、代替走査へ切り替える理由にしません。対になっていないサロゲートを含む名前は、置換文字にせず元の16ビット値のまま復元します。

新しいパス長の上限や保存キーは設けません。

#### Everythingの索引の範囲

Everythingによる走査の事前確認は登録ルートの存在確認だけです。問い合わせに成功すれば、登録ルートを完全に走査したものとします。索引の範囲は設定と製品の挙動で決まり、未索引のドライブ・フォルダ、ネットワークドライブ、辿らないリンク先などの譜面は保証しません。採用理由と代替案は[Everythingの問い合わせと索引の範囲](../../decisions/everything-query-boundary.md#索引の範囲を完全な走査とみなす)を参照します。

| 条件 | 扱い |
| --- | --- |
| 一部のルート・範囲だけが索引外 | 他のEverything列挙も含め、欠落を検出しない。走査結果にない既存の登録は通常の削除差分となり、譜面行の保存値とLR2の `song.db` の行も削除して戻さない。 |
| 登録ルートまたは列挙するグループがない要求 | Everythingへ接続せず、空の完全な結果とする。 |
| ライブラリの走査全体が0件 | [空の走査の保護](../runtime/startup.md#差分0件と空の走査)を適用する。 |
| LR2の `folder` 行用の探索（`Lr2FolderDirectoryEnumerationService`、`Lr2FolderFileDiscoveryService`）が0件 | 初回起動時など `.lr2folder` がない場合も、成功なら完全な結果として採用し、管理側で再確認しない。ただし、全ルートのフォルダをまとめて一度だけ照会し、一つも索引に現れない場合は問い合わせ失敗とする。この照会の応答も最後まで検査し、不正なら問い合わせ失敗とする。一部のルートだけが現れないことは区別しない。 |
| Everythingの利用不能・問い合わせ失敗 | ライブラリの走査もLR2の探索も、この場合だけ管理側の列挙に切り替える。管理側はリンク先も辿るため、結果の集合が変わり得る。 |
| ライブラリの走査に伴うディレクトリの照会だけが失敗 | ディレクトリの列挙だけを管理側で一回行う。それも失敗すれば、Everythingによる走査全体を失敗とし、部分結果を使わない。 |

利用者には、索引に含まれない場所をBMSディレクトリへ登録する場合に、その場所を索引へ加えるか、Everythingを終了して管理側の走査を使うよう[マニュアル](../../../docs/manual.ja.md#everything-15-x64-の準備)で案内します。

#### 個別のファイルの失敗

完全な列挙の後に、個別のファイルで権限不足・消失・読取り不能などが起きた場合は、その対象の失敗を記録し、他の譜面の処理を続けます。

- 読めない譜面を、登録済み・成功として扱いません。
- 失敗は `ChartFileScanFailure` に、読取り（`read`）と解析（`parse`）の段階を区別してまとめ、一括して記録します。
- 個別のダイアログを大量に表示しません。

### 推定用探索の上限

導入先推定でディレクトリ型パッケージの入力元を探索する場合は、`BoundedSourceSurfaceEnumerator` を使い、一ルートにつき既定で50,000項目で打ち切ります。投入全体の合算の上限ではありません。上限を超えた場合は、部分的な候補を渡さず、`SourceSurfaceScanLimitExceeded` として警告します。この用途に、全件を具体化するEverythingの走査を流用しません。

上限付きの列挙の結果は次のとおりです。

| 状況 | 結果 |
| --- | --- |
| ルートの不在、通常の外部要因による失敗 | `Success=false`、`IsComplete=false`。失敗したパスと段階を診断する。 |
| 正規化できない項目、メタデータを取得できない項目 | その項目を飛ばす。 |
| 属性を取得できないディレクトリ | その下へは降下しない。 |
| 正常な再解析ポイントの除外 | 失敗にしない。 |
| 内部の不具合、資源不足 | 呼出元へ伝播する。 |

存在確認が `false` というだけでは、消失とアクセス不能を区別できないものとして扱います。

通常の不完全な結果を推定の入力として受け入れる方針と、消費側の診断は、[入力元に同梱されたリソース](../library/install-estimation.md#入力元に同梱されたリソース)に従います。これはライブラリへの反映の完全性の条件を緩めるものではありません。

単一ファイル型のBMS・BMSONパッケージと、所属のない譜面は、親ディレクトリを再帰的に列挙しません。親の `SourceDirectory` は識別情報として保持します。

### 移動・削除の失敗

`MoveDirectory(..., overwrite: true)` は、宛先を消して置き換えるのではなく、宛先にしかないファイルを残す統合移動です。衝突したファイルは移動元で上書きします。異なるボリュームへの移動は、長いパスに対応したコピーと削除で行います。コピー後に移動元の削除が失敗した場合は、両方が残り得る失敗として返します。

ごみ箱への送付でシェルAPIが失敗しても、永久削除へ切り替えません。永久削除でエラーだけを表示する経路は、長いパスに対応した直接削除を使います。

### 外部起動とExplorer

外部アプリへ渡す前に、存在確認と例外処理を行います。外部アプリが長いパスを受け取れないことを、内部のファイルの不在や成功に置き換えません。

Explorerを開く処理は `ExplorerOpenService` に集約します。

- 通常のパスと拡張長形式の候補を、副作用のないシェルAPIで事前に解決します。実際に開く副作用のあるAPIは、一操作につき一候補だけ呼びます。失敗コードが返ってもウィンドウが開く場合があるため、複数の候補を続けて開きません。
- ファイルはシェルAPIによる選択を試み、事前に解決できなければ、親フォルダを同じ方針で開きます。ファイルを選択できないことと、親フォルダも開けないことは区別します。
- `explorer.exe /select` の文字列引数を主経路にはしません。

### 実行環境の宣言

アプリのマニフェストは `longPathAware=true` を宣言します。.NET 10では、.NET Framework向けの `AppContextSwitchOverrides` に依存しません。宣言だけをI/Oの根拠にせず、ネイティブライブラリ、シェル、プレイヤー、ダイアログが持つ個別の制約を確認します。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 接続先の選択、不在と使用中の待機、同じ接続先の使用、時間制限の範囲、並列の問い合わせの失敗と終端、問い合わせの失敗ではない例外 | [`EverythingClient`](../../../BeMusicSeeker/Models/Utils/Scanning/EverythingClient.cs)、[`EverythingNamedPipeTransport`](../../../BeMusicSeeker/Models/Utils/Scanning/EverythingNamedPipeTransport.cs)、[`EverythingPipeStream`](../../../BeMusicSeeker/Models/Utils/Scanning/EverythingPipeStream.cs) | [`EverythingSessionTests`](../../../tests/BeMusicSeeker.Core.Tests/Scanning/EverythingSessionTests.cs) が、実時間で待たない接続で候補の順・待機の上限・失敗時の終端と、問い合わせの失敗ではない例外がそのまま伝わること、失敗が重なったときの優先順を確認する。[`EverythingPipeConnectionTests`](../../../tests/BeMusicSeeker.Windows.Tests/Scanning/EverythingPipeConnectionTests.cs) が、固有名の実パイプで不在・使用中・往復・取消・応答途中の切断を確認する。検索全体と送受信に時間制限がないことは静的に確認する。実際のEverythingとの通信は自動テストの対象外。 |
| 応答の完全な受信、属性と件数の検査、文字列の復元 | [`EverythingProtocol`](../../../BeMusicSeeker/Models/Utils/Scanning/EverythingProtocol.cs) | [`EverythingProtocolTests`](../../../tests/BeMusicSeeker.Core.Tests/Scanning/EverythingProtocolTests.cs) が、公開されている形式から書いた既知のバイト列で、分割・幅・不正な応答・サロゲート・日時の境界を確認する。 |
| Everythingの索引範囲の採用と、利用不能・問い合わせ失敗時だけの切替え | [`EverythingFileScanner`](../../../BeMusicSeeker/Models/Utils/Scanning/EverythingFileScanner.cs) のルートの事前確認、[`LibraryFileScanPipelineOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Scanning/LibraryFileScanPipelineOwner.cs) の `ExecuteChartScanWithManagedFallback` | 切り替えの条件は[`LibraryFileScanPipelineOwnerTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Scanning/LibraryFileScanPipelineOwnerTests.cs) の `ApplyActiveFileScan_EverythingUnavailableAppliesCompleteManagedFallback` が、ディレクトリの照会だけの失敗は[`EverythingFileScannerTests`](../../../tests/BeMusicSeeker.Core.Tests/Scanning/EverythingFileScannerTests.cs) の `Scan_DirectorySurfaceFallsBackOnce` が確認する。索引の範囲は外部製品の設定に依存し、保証しない範囲のため自動テストで固定しない。 |
| グループ列挙での正常な0件の採用、索引に見えないルートの0件の拒否、失敗時の一回だけの切替え | [`RootFileEnumerationService`](../../../BeMusicSeeker/Models/Utils/Scanning/RootFileEnumeration.cs) の `EnumerateFilesWithFallback`、`SelectFallbackResult`、[`EverythingRootFileEnumerator`](../../../BeMusicSeeker/Models/Utils/Scanning/EverythingRootFileEnumerator.cs) | [`RootFileEnumerationTests`](../../../tests/BeMusicSeeker.Core.Tests/Scanning/RootFileEnumerationTests.cs) の `SelectFallbackResult_AdoptsSuccessfulEverythingResultAndFallsBackOnceOnFailure` と `SelectFallbackResult_KeepsBothCausesWhenBothFail` が、採用する結果・管理側の列挙の実行回数・両方の原因を、`EverythingEnumerator_` で始まるケースが、グループ別の結果、部分結果の非公開、0件のときのルートの照会とその応答の検査、空の要求で接続しないことを確認する。LR2の探索が0件で分岐しないことは静的に確認する。LR2の同期のテストは列挙役を注入し、実行中のEverythingの索引の状態を合否条件にしない。 |
| 管理側の全件列挙で、登録ルートより下のリンク切れだけを警告して飛ばし、他の失敗は不完全とすること | [`FastRootFileEnumerator`](../../../BeMusicSeeker/Models/Utils/Scanning/FastRootFileEnumerator.cs) の `TrySkipBrokenLink` | 実リンクが必要なため、[`FastRootFileEnumeratorBrokenLinkTests`](../../../tests/BeMusicSeeker.Compatibility.Tests/Scanning/FastRootFileEnumeratorBrokenLinkTests.cs) を `EnvironmentIntegration` のJunctionのsuiteで明示実行する。配下のリンク切れのジャンクションで走査が完全なまま、リンク自身と配下が結果になく、通常のディレクトリと正常なジャンクションの先が残り、警告が記録されることと、登録ルート自身がリンク切れなら、入れ子に登録されたルートの場合も含めて不完全であることを確認する。通常の検証では、`RootFileEnumerationTests.FastEnumerator_DisappearingNonLinkRootRemainsIncomplete` が、リンクではないルートの消失が不完全のままであることを確認する。シンボリックリンク、権限不足などの不存在以外の失敗、リンクではない子ディレクトリの消失の扱いは静的に確認する。 |
| 管理側の全件列挙で、日時・サイズを使わない資源のメタデータを取得せず、譜面・TXT・ディレクトリの値を保つこと | [`FastRootFileEnumerator`](../../../BeMusicSeeker/Models/Utils/Scanning/FastRootFileEnumerator.cs)、[`ChartDirectoryScanBuilder`](../../../BeMusicSeeker/Models/Utils/Scanning/ChartDirectoryScanBuilder.cs) の列挙グループ | `ChartDirectoryScanBuilderTests.CreateEnumerationGroups_RequestsMetadataOnlyForChartsTextAndDirectories` が種類ごとの値の有無とパス・件数を、`RootFileEnumerationTests.FastEnumerator_FileAlsoMatchedByMetadataGroupKeepsMetadata` が両方の指定に一致するファイルの値を確認する。メタデータの取得失敗を不完全とする扱いは静的に確認する。 |
| 管理側でファイルの項目を集める探索が、フォルダごとに直下を一回だけ列挙し、列挙の失敗を一件だけ記録すること | `FastRootFileEnumerator`、[`LongPathFileSystem.ListDirectory`](../../../BeMusicSeeker/Models/Utils/FileOperations/LongPathFileSystem.cs) | 列挙の回数と記録の件数は、差分で静的に確認する。返す項目・除外・完全性は [`RootFileEnumerationTests`](../../../tests/BeMusicSeeker.Core.Tests/Scanning/RootFileEnumerationTests.cs) が確認する。 |
| 1024文字を超えるBMS・BMSONの登録と、同じ完全なパスの再走査での保持 | [`BmsLibraryInitializationService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Startup/BmsLibraryInitializationService.cs) | [`BmsLibraryInitializationFileScanTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Startup/BmsLibraryInitializationFileScanTests.cs) / [`BmsLibraryInitializationFileScanTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Startup/BmsLibraryInitializationFileScanTests.cs) の長いパスの2系列が、実際の解析・保存・再適用の後の保存行と保守行を確認する。BMSの利用者列、LR2の警告、文字コードの再読込みも確認する。不完全な走査の系列は、既存の長いパスが欠けた空でない部分結果から、追加・削除しないことを確認する。 |
| 完全な走査と不完全な入力の保護、個別の失敗での継続 | [`LibraryFileScanPipelineOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Scanning/LibraryFileScanPipelineOwner.cs)、[`BmsLibraryInitializationService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Startup/BmsLibraryInitializationService.cs) | [`RootFileEnumerationTests`](../../../tests/BeMusicSeeker.Core.Tests/Scanning/RootFileEnumerationTests.cs)、[`LibraryFileScanPipelineOwnerTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Scanning/LibraryFileScanPipelineOwnerTests.cs) / [`LibraryFileScanPipelineOwnerTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Scanning/LibraryFileScanPipelineOwnerTests.cs)、[`BmsLibraryInitializationFileScanTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Startup/BmsLibraryInitializationFileScanTests.cs) / [`BmsLibraryInitializationFileScanTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Startup/BmsLibraryInitializationFileScanTests.cs) |
| 上限付きの列挙の通常の失敗、独立したルートでの継続、狭い捕捉 | [`BoundedSourceSurfaceEnumerator`](../../../BeMusicSeeker/Models/Utils/Scanning/BoundedSourceSurfaceEnumerator.cs) | [`RootFileEnumerationTests`](../../../tests/BeMusicSeeker.Core.Tests/Scanning/RootFileEnumerationTests.cs) の `BoundedEnumerator_DisappearingRootPreservesIndependentPathsAndReportsIncomplete` が実ファイルの列挙と不完全な理由を、`OsEnumerator_MissingRootIsIncompleteAndNotSuccessful` が高速・上限付きの列挙での初期の欠落を確認する。属性・メタデータ・除外判定の捕捉と、内部例外の伝播は静的に確認する。推定用の受入と診断は[導入先推定](../library/install-estimation.md#実装とテストの対応)が分担する。 |
| 安全な単一ファイルの保存、書込み終了後の公開、一次失敗の保持 | [`AtomicFileWriter`](../../../BeMusicSeeker/Models/Utils/FileOperations/AtomicFileWriter.cs) | [`AtomicFileWriterTests`](../../../tests/BeMusicSeeker.Core.Tests/FileOperations/AtomicFileWriterTests.cs)、[`LR2ConfigTests`](../../../tests/BeMusicSeeker.Core.Tests/Lr2/LR2ConfigTests.cs)、[`PlaylistWorkspacePersistenceCommandTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs) / [`PlaylistWorkspacePersistenceCommandTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs) |
| Explorerの事前解決と、一回だけの副作用 | [`ExplorerOpenService`](../../../BeMusicSeeker/Models/Utils/Processes/ExplorerOpenService.cs) | [`ExplorerOpenServiceTests`](../../../tests/BeMusicSeeker.Core.Tests/Processes/ExplorerOpenServiceTests.cs) |
| 実際の譜面の移転とファイル操作の境界 | [`LibraryMutationOwner`](../../../BeMusicSeeker/Models/Library/BMSLibrary.LibraryMutationOwner.cs) | [`BmsLibraryCatalogRelocationTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Catalog/BmsLibraryCatalogRelocationTests.cs) / [`BmsLibraryCatalogRelocationTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Catalog/BmsLibraryCatalogRelocationTests.cs)、[`BmsLibraryLibraryFileOperationsServiceTests`](../../../tests/BeMusicSeeker.Core.Tests/FileOperations/BmsLibraryLibraryFileOperationsServiceTests.cs) |
| 別ボリュームへの物理移動 | `IFileMutationService` の実装 | `ResilientFileMutationServiceTests` のCrossVolumeの系列を `EnvironmentIntegration` で実行し、長い宛先、上書きを伴う統合、上書き禁止時の両側の保持を確認する。検証データの基点と実際のボリュームの確認は[専用環境の準備](../development/test-runtime.md#資源の分離と共有)に従う。索引の親子、旧スナップショット、参照、件数は、`BmsLibraryLibraryFileOperationsServiceTests.MoveFolderAndUpdateReferences_RewritesDirectoryIndexAndBuildFolderMoveFactsTracksReferences` と `UpdateMovedFolderReferences_RewritesMultipleMovedFoldersInOnePass` が通常の検証で確認する。 |
| LR2の従来の長さを超える改名と、警告の境界 | `LibraryMutationOwner`、`Lr2CompatibilityEvaluator` | `BmsLibraryFolderRenameRefreshTests.AutoRenameChartFolders_DoesNotFailWhenLongChartFileNameExceedsLr2LegacyPathLimit` が、所有する一時領域の中で、改名後のCP932で259バイトを超えるパスを構成し、実際の改名、元の消失、先の成立、同じ識別の現在のパスを確認する。改名前のパスが旧い制限内であることは前提にしない。259/260バイトの境界の警告判定は `Lr2CompatibilityGoldenTests.EvaluatorFlagsChartPathByteBoundary` が分担する。 |

## 関連資料

[パスによる識別](path-identity.md)、[譜面ファイルの読取り](../library/chart-file-reading.md)、[警告](../library/warnings.md)。
