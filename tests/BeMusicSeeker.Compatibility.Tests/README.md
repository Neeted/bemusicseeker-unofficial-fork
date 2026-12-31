# 互換検査

固定参照との比較と実tool接続を、対象suiteを明示して実行します。固定入力はリポジトリ内の唯一の正本を読み、可変DB・報告・抽出先はケースのTestWorkspaceへ置きます。

| Suite属性の接尾辞 | ケース数 | 入力・準備 |
| --- | ---: | --- |
| chart-info-bms | 1 | BMS 1,000譜面と参照DB |
| chart-info-bmson | 1 | BMSON 1,034譜面と参照DB |
| chart-info-production | 1 | 既知の遅い4件を除いた755譜面 |
| chart-info-production-slow | 1 | 既知の遅い4譜面 |
| chart-info-production-latest | 1 | 最新参照7譜面 |
| chart-info-edge | 5 | 境界例10譜面 |
| chart-info-archive | 1 | 公式Export build出力、導入済み7-Zip、実native抽出 |
| chartstring-java | 1 | [固定参照と準備JSON](../../tools/chartstring-dump/README.md) |
| DriveRoot | 10 | 専有・非Z drive alias、必要caseの専有HKCU領域、実WPF、updater |
| DirectorySymbolicLink | 14 | 実directory symlinkとfile symlinkを作成できる権限 |
| CrossVolume | 4 | 異なる実volume上の既存入力rootを明示 |
| Junction | 31 | PowerShell 7と実junction作成能力 |
| install-acl | 6 | 専有ディレクトリとファイルのDACLを変更・復旧できるWindows環境 |
| audio-encoders | 1 | 明示opt-in、対象encoderと必要decoderの実exe |
| audio-encoder-child | 2 | BASS/BASSencとSystem32のcscript.exe、実exit 0/7 |
| table-gpu | 11 | WPFの描画の階層が1以上で、プロセスがソフトウェア描画でない実GPU環境 |

正式入口では一度に一suiteを指定します。入力・外部toolを準備してから実行します。Javaは参照手順で生成したJSONの絶対pathを `BMS_TEST_CHARTSTRING_REFERENCE_JSON` に指定します。

```powershell
dotnet run --project tools/BeMusicSeeker.Verify -- compatibility --suite chart-info-bms
dotnet run --project tools/BeMusicSeeker.Verify -- compatibility --suite chart-info-edge --filter "FullyQualifiedName~InitialBpm|FullyQualifiedName~Random"
```

ReleaseのCompatibility moduleを1worker・MethodLevelで実行します。登録名は表の16名に限り、大文字小文字を区別します。欠指定・未知名・`all` は準備開始前に不成功となります。filterはsuite条件とのANDで標準MTPへ渡され、別suiteへ広がりません。

DriveRootとDirectorySymbolicLinkは180秒、他suiteは60秒を、起動・前提検査・本体・通常回収・実exitで共有し、失敗回収10秒を一度だけ確定します。内側parser/toolの期限は外側を延長しません。この初期運用上限は全corpusの完了保証ではありません。[入口の説明](../../tools/BeMusicSeeker.Verify/README.md)に結果・証跡と共通期限の扱いを示します。

直接moduleも、準備・build後の局所入口として利用できます。

```powershell
dotnet run --project tests/BeMusicSeeker.Compatibility.Tests --no-build -- --filter "TestCategory=Suite.chart-info-bms" --minimum-expected-tests 1 --report-trx
```

suiteの選択が明示opt-inです。欠けた固定入力や外部toolをskipへ変えません。全件Passed、非空TRX、終了コード0と全所有process・pipeの終端を確認します。正式入口の成功を直接moduleの結果で代用せず、一suiteの成功を互換検査全体やFullの成功とは扱いません。

JavaとExport CLIは子孫を含む単一Jobで所有し、操作30秒、失敗回収5秒を使います。回収を確認できない場合はケースの媒体を保持して失敗します。parserの既存の個別期限と未指定の意味は維持します。固定corpusは計2,810解析です。

Compatibility全体は既存UiModuleLifetimeのsession lease・専有profile・日本語辞書を使用します。WPF hostは実際に必要なcaseで遅延生成します。正式runnerは単調時計の始点と期限を `BMS_TEST_SUITE_DEADLINE` で子だけへ渡し、lease待機・updater・probe・junctionの小上限を共有cutoffで制限します。他module・準備processには同変数を渡さず、親環境も変更しません。未指定の直接MTPだけ有限の局所既定を使い、明示空・不正・期限切れは失敗です。

CrossVolumeには `BMS_TEST_CROSS_VOLUME_SOURCE_ROOT` と `BMS_TEST_CROSS_VOLUME_DESTINATION_ROOT` に既存の絶対local drive配下を指定します。volume GUIDが異なることを実照会し、各基点の専有子だけを回収します。drive文字やaliasだけの違いでは代用できません。DirectorySymbolicLinkにはfile linkの条件も含みます。Junctionは作成process30秒・pipe5秒・失敗回収5秒を維持し、全終端後にリンクを解除します。未回収なら媒体を保持します。

DriveRootのCLI入力は `BMS_SCD_UPDATER_PUBLISH_ROOT` の明示指定、または未指定時の通常build出力です。明示した入力が欠ければ失敗します。再起動失敗callbackは別のmanaged fixtureを使います。実Everything service/indexのSC-07は、これらのsuiteでは検証しません。

## 一覧のGPU合成

`table-gpu` は、一覧の表示面のGPU合成（Direct3D 11の共有テクスチャ、Direct3D 9Ex、`D3DImage`）を実GPUで確認します。[`CustomTableGpuCompositionTests`](CustomTable/CustomTableGpuCompositionTests.cs) の11行が、GPU経路で描かれること、GPU経路とCPU経路の画素の同等性、描画先の作り直しの要求とデバイスの消失からの復旧、復旧に失敗したときのCPU経路への切替え、共有のデバイスの下での二つの表の独立（片方の解放の影響を受けず、片方の消失にもう片方が追従する）、描画の完了を上限まで確認できなかったときの扱い（GPU経路のまま反映し、再描画せず、警告は表の解放まで一度）を確認します。WPFが合成した画像の画素を読み、窓のない表だけを使い、失敗は表示面の故障注入で再現します。各ケースの冒頭で、`RenderCapability.Tier` が1以上でプロセスがソフトウェア描画でないことを表明し、満たさなければskipせず失敗にします。日常の `verify` には含めず、次のとおり明示実行します。

```powershell
dotnet run --project tools/BeMusicSeeker.Verify -- compatibility --suite table-gpu
```

日常のWindows moduleは、GPUの有無によらず、製品が選ぶ経路で一覧の画素を確認します。この環境の保証との分担は[一覧の実装とテストの対応](../../devdocs/spec/ui/table-view.md#実装とテストの対応)に従います。

## ACL・外部音声

旧 `PackageInstallPendingNormalizationWorkflowTests.cs` は [Installの同名ファイル](Install/PackageInstallPendingNormalizationWorkflowTests.cs)、旧 `ExternalAudioEncoderSmokeTests.cs` は [Playbackの同名ファイル](Playback/ExternalAudioEncoderSmokeTests.cs) に所属します。FQNと入力・期待を維持し、音声は方法別の二suiteで選択します。

`install-acl` は専有ディレクトリのListDirectoryと、その直下の対象のReadAttributesを非継承Denyにし、実属性拒否を確認します。保留の重複整理では対象をディレクトリとし、サブフォルダ譜面の整理では対象を音源ファイルとして、現位置・作品直下での確認不能と代替拡張子の実在を検証します。音源ファイルのReadAttributesだけを拒否したケースでは、親の列挙を許可した状態で実在が判明し、通常の健康度と整理の両方で充足となることを確認します。フォルダの一覧を共有する評価も、列挙を拒否された場合を含めて一件ずつの確認と同じ件数になることを確認します。実操作の終端後に変更したDACLの復旧・属性取得・列挙・元bytesを確認してからworkspaceを回収します。専有root外のACLは変更せず、権限不足や拒否未再現をskip・成功にしません。

```powershell
dotnet run --project tools/BeMusicSeeker.Verify -- compatibility --suite install-acl
dotnet run --project tools/BeMusicSeeker.Verify -- compatibility --suite audio-encoder-child
```

`audio-encoders` は `BMS_TEST_AUDIO_ENCODERS=1` が必須です。`BMS_TEST_AUDIO_ENCODER_DIR` は優先検索先、`BMS_TEST_AUDIO_ENCODER_TYPES` は `MP3_LAME,AAC_NERO,OPUS,FLAC,OGG_VORBIS` の部分集合です。types未指定・空文字・全空白は発見した種類だけを検査し、0種類なら失敗します。明示subsetの未知名・カンマリスト内の空要素・重複・指定exe不足も失敗です。5種類のencoderとOpus検査用opusdecの計6exeは利用者が準備し、自動取得や代替実行をしません。`audio-encoder-child` の2行は、16byteのPCMを実WSH子へ送り同期EncodeStop後の複製handleからexit 0/7を確認する別保証であり、実外部encoderの1行の代わりにはなりません。

3suiteと `table-gpu` はいずれも起動・前提検査・本体・通常回収・実exitを共有する60秒、失敗回収は共通10秒の初期上限です。全入力・全形式の実測完走保証ではありません。decoderの旧30秒上限は同じsuite残時間との早い方を使い、後続decoderでsuite予算を更新しません。decoderはOwnedProcessでroot・両pipe・Jobを回収し、未回収なら媒体を保全します。encoder未解放時はsource/sessionを解放せず所有を保持し、主失敗と後片付け失敗を残します。
