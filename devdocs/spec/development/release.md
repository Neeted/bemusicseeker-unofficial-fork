# ブランチ運用・バージョン更新・リリース

## 目的と適用範囲

公開リポジトリ `Neeted/bemusicseeker-unofficial-fork` のブランチ運用、バージョン更新、配布物の生成・公開を定めます。バージョン更新、タグ作成、送信、Release公開は、作業指示で許可された範囲で行います。

## 用語

[共通用語集](../glossary.md)を参照します。「配布版」はスクリプトが生成する実行物一式、「公開メタデータ」は `update.json`、「リリース資産」は GitHub Release に添付するZIPです。

## 仕様

### ブランチと履歴

| 対象 | 契約 |
| --- | --- |
| `dev` | 次回正式版の開発の起点・統合先。通常の作業ブランチとPRはここを対象にする。 |
| `main` | 正式公開済みのコードと配信データ。アプリの変更は正式リリース時に反映する。 |
| 通常の作業ブランチ | `dev` から作り、検証後に原則 `git merge --ff-only` で `dev` へ統合する。回帰調査に意味のあるコミット単位を残す。 |
| 緊急修正 | 公開 `main` から分岐し、必要な修正だけを検証して正式版を公開する。その後 `main` を `dev` へマージする。 |
| TSV・文書の保守 | アプリの版を上げずに `main` へ反映できる。同じ変更を `dev` にもマージする。更新情報を未公開版へ変更しない。 |

`dev` と `main` は親子関係を保つマージで統合し、squashやrebaseは使いません。正式版の境界はマージコミットとタグで示し、公開後のタグ・Release・添付資産を保持します。

GitHubの既定ブランチと通常のPR先は `dev` です。閲覧・clone・外部参加の入口を開発の起点に揃え、正式版の配信は引き続き `main` を使います。保護設定で `main` と `dev` の削除・強制更新、リリースタグの削除・付け替えを禁止し、マージコミットと保守者による `dev` への直接送信・リリース時の `main` への直接送信を許可します。

依頼範囲内の通常のローカルコミットは、全体ルートと単位責任者が自分の管理する作業ワークツリーで、必要な検証と独立レビューの合格後に行えます。工程ごとの利用者の明示承認は要求しません。無関係な差分を除き、[実装単位ごと](agent-workflow.md#完了判定)の意味のある単位に分け、適切なプレフィックス、日本語の現在形の件名と箇条書き本文を使います。送信、タグ、署名、公開、バージョン更新は明示指示または合意済みの手順がある場合だけ行います。

保守者自身の変更は、Issue対応を含め自己PRを作らず、作業ブランチでの検証後にローカルで `dev` へ統合して送信します。外部変更はPRで受け付けます。参加・受入・Issueの完了に関する方針は [CONTRIBUTING.md](../../../CONTRIBUTING.md)を参照してください。

### 通常の作業ブランチの統合

`dev` から分岐した通常の作業ブランチは、個々のコミットを維持して1本の履歴へ統合します。原則として `git merge --ff-only` を使い、通常作業の統合だけを目的とするマージコミットは作りません。

並列開発中はメイン作業ツリーを `dev` の統合専用として原則クリーンに保ち、各作業ブランチの新しい実装・テスト・仕様・計画は作業ワークツリーで完結させます。全体ルートは依存関係・必要な検証・独立レビュー・ブランチ内コミットが揃った単位から `dev` への統合を一件ずつ管理し、依存のない単位を着手順に揃えるために保留しません。先の統合後の最新 `dev` に対して次のブランチを確認します。ワークツリーの所有と独立性、未完了差分の安全な移管は[並列作業](agent-workflow.md#並列作業)、重い検証の開始調整と同一版の結果再利用は[検証仕様](testing.md#複数ワークツリーの検証)に従います。

複数ワークツリーのstashは同じリポジトリで共有されます。追跡済みファイルだけを退避するときは、`git stash create` が直接返す不変のcommit IDを優先します。`push` が必要な場合は、一意のメッセージ・親コミット・自分の差分を照合して生成commitを特定し、一致しなければ適用しません。`push` と `refs/stash` の再取得は原子的ではないため、`stash@{0}` や `pop` で適用対象を選びません。回収も自分のIDを確認して行い、可変indexの確認から `drop` までの間に他担当の退避を削除するおそれが残る場合は、退避を保全して回収時点を担当間で調整します。専用のlockや台帳は追加しません。

単位責任者は次を簡潔に引き継ぎます。別の台帳は作りません。

- ブランチ、最終コミット、基準にした `dev` の版。
- 変更内容と、他の単位・共有契約への影響。
- 検証した版・範囲・結果と、その根拠。
- 独立レビューの対象版・範囲・結果。
- 未確認点と残る引継ぎ。
- 一時資料とワークツリー・ブランチの後片付け。

全体ルートは引継ぎと差分から、契約の整合、最新 `dev` との差、単位間の接続を確認します。確認済みの調査やログ解析を一から繰り返さず、新しい基底や共有依存が影響する範囲を確認します。

検証後に作業ツリーをクリーンにし、統合先の `dev` を最新にしてから全体ルートが統合します。各コマンドの成功を確認してから次へ進みます。

```powershell
git switch dev
git pull --ff-only
git merge --ff-only codex/変更内容
```

作業ブランチの統合がfast-forwardできない場合は停止し、自動的にマージコミットやsquashへ切り替えません。未公開で他者が依存していない作業ブランチは、そのブランチ上で `git rebase dev` により最新の `dev` へ更新します。競合があれば解消し、更新後の差分と基底の影響に応じて必要な[検証](testing.md)と[レビュー](agent-workflow.md#最終レビュー)を行ってから、`dev` 上で `git merge --ff-only` による統合を再実行します。

`dev`・`main` と公開済みの履歴はrebaseしません。公開・共有済みの作業ブランチなど、履歴を書き換えられない場合は更新方法を相談します。通常作業でマージコミットを残すのは、他者が依存する履歴の維持や分岐経緯の記録など、理由を明示して利用者または保守者と合意した場合に限ります。

統合後は全体ルートが必要資料と残る引継ぎを確認して、作業ワークツリーを再利用または回収します。再利用する場合は、次の単位と作業ワークツリーを割り当て、最新の `dev` から次の作業用ブランチを作って切り替え、完了したブランチを次の作業へ使い続けません。

```powershell
# 再利用する作業ワークツリーへ新しいブランチを割り当てる。
git -C '作業ワークツリーのパス' switch -c codex/次の変更 dev
# 完了したブランチがどのワークツリーでも使われていない状態で削除する。
git branch -d codex/完了した変更
```

回収する場合は、必要な未追跡・除外ファイルを保全してワークツリーを回収し、その後に完了したローカル作業ブランチを削除します。削除対象は `dev` へ統合済みの作業ブランチだけとし、`dev`・`main`・未統合ブランチを含めません。`git branch -d` が拒否した場合は理由を確認し、自動で強制削除へ切り替えません。他のチャットのワークツリーは、明示許可なく変更・回収しません。

正式リリースの `dev` から `main` への統合は、下記の手順どおり `--no-ff` を使います。緊急修正や公開後の `main` から `dev` への取り込みも親子関係を保つマージを使い、両ブランチ間の祖先関係を維持します。

### 維持する配信資源

| 資源 | 契約 |
| --- | --- |
| `main/bms-md5-url-map.tsv` | URL補完用のデータ。ルート直下の配置と配信URLを維持する。 |
| `main/version.txt` | v2.1.0.0より前のアプリへの更新通知用に `2.1.6.0` を固定配信する。バージョン更新・リリース時の生成や照合の対象には含めない。 |
| `main/update.json` | 正式公開されたZIPの版・URL・サイズ・SHA-256を配信する。実装の契約は[ポータブル更新](../integration/portable-update.md)に従う。 |
| `main/docs/` | GitHub Pagesの配信元。Markdownと画像に加え、生成HTMLと `.nojekyll` を管理する。生成HTMLは直接編集しない。 |

文書だけの更新で公開サイトを変更する場合は、次のコマンドでHTMLを再生成してから反映します。

```powershell
uv run scripts/build-doc-html.py --source-root . --output-root docs --site --site-url https://neeted.github.io/bemusicseeker-unofficial-fork
```

### バージョン更新

[ApplicationVersion.props](../../../ApplicationVersion.props) の `BeMusicSeekerAppVersion` を通常公開版の正本とし、appの `AssemblyInformationalVersion`、パッケージ名、正式タグ、公開メタデータへ同じ値を使います。InformationalVersionだけをbuild時に生成し、[AssemblyInfo.cs](../../../BeMusicSeeker/Properties/AssemblyInfo.cs) の `AssemblyVersion` とその他の属性は維持します。`AssemblyVersion` は互換性上の理由または明示指示がある場合だけ変更します。

バージョン更新は通常 `dev` を起点に行い、次を同じ変更で揃えます。

- `ApplicationVersion.props` の通常版。
- [ReleaseNotesWindow.xaml](../../../BeMusicSeeker/Views/Dialogs/ReleaseNotesWindow.xaml) の `Update_history`。
- `release notes/vX.X.X.X リリースノート.md`。GitHub Release本文として使える内容にする。

タグ作成・公開は、下記のリリース手順で行います。画面内の更新履歴は日本語で直接記述できます。その他の表示文言は[表示リソースの規則](../../../AGENTS.md#ログと表示文言)に従います。

### 配布物の生成と検証

公開候補は、公開するソースを確定したブランチ（正式版は `dev`、緊急修正は修正ブランチ）で `prepare-candidate` により先に生成し、その配布候補の目録を `full` へ渡します。候補の出力先は存在しない専有の絶対パスを指定します。変更をコミットしたクリーンな作業ツリーで生成します。

```powershell
$candidate = Join-Path (Get-Location) 'artifacts/candidates/release-1'
dotnet run --project tools/BeMusicSeeker.Verify -- prepare-candidate --output $candidate
# メタデータ同梱版も生成する場合
dotnet run --project tools/BeMusicSeeker.Verify -- prepare-candidate --output "$candidate-with-metadata" --include-metadata
```

候補には、HTML付きの通常版のCurrent ZIP、固定のLegacy、試験用のNextを含め、完成後だけ出力直下へ配布候補の目録（`catalog.json`）を保存します。`--include-metadata` は、Currentの同じpublish出力からメタデータ同梱版も生成し、追加したメタデータ以外の内容が通常版と同じことを確認します。元データの指定には `--metadata-source <path>` を使います。目録には、生成開始時の作業ツリーがクリーンな場合だけ、生成元のコミット（`SourceCommit`）を記録します。候補の構成・検査と `full` での利用は[配布物の受渡し](../../../tools/BeMusicSeeker.Verify/README.md#配布物の受渡し)に示します。

公開に使うのは正本の版を持つCurrentとその同梱版だけです。試験用のNextは、Currentの実バイナリの版から生成する更新検証用の版であり、公開対象にしません。`full` は指定した候補へCore・Windows・Scenarios・Desktopと既存データ起動・現行更新の実配布受入を接続し、製品のpublishやZIPの生成を繰り返しません。環境suiteはCompatibilityで別に明示実行します。

#### publish.ps1の単独利用

候補生成が内部で呼ぶ [publish.ps1](../../../scripts/publish.ps1) は単独でも利用できます。単独のpublishの成功は `full` の合格の代わりにはなりません。

- 既定では `dist/` へZIPだけを生成します。通常ZIPだけの生成が正常に完了した時点で、同じ版・標準名の `-with-metadata.zip` 一つを退役させます。他の版のZIPとメタデータの元データは保持します。
- `-IncludeMetadata` は、同じ実行の出力から両方のZIPを生成します。
- `-SkipBuild` を使う場合も、既存のアプリの実際の版とパッケージの版の一致を確認します。
- Native AOTのリンク準備が使う `vswhere.exe` がPATHから解決できず、Visual Studio Installerの標準の導入先にある場合だけ、その場所をこのpublishの実行中のPATH先頭へ加えて1行を出力し、終了時に元のPATHへ戻します。

更新検証用の実行限定版は、`-ApplicationVersion` に四成分の数値の版を渡して生成します。

- 専有の `-ArtifactRoot` を必須とし、`-SkipBuild` との併用は拒否します。
- アプリ・更新プログラムそれぞれの復元・ビルドの中間出力は、指定したルート内のproject別の `obj/`・`bin/` に分離し、配布出力は `app/`・`updater/`・`dist/` へ置きます。既存の通常の `obj/`・`bin/` をソースとして再び取り込みません。
- 版を変えるときは生成属性も更新し、正本の版の値や `AssemblyVersion` を書き換えません。

#### 依存のロックファイル

アプリの通常の復元は `BeMusicSeeker/packages.lock.json`、配布profileの復元・publishは `BeMusicSeeker/packages.publish.lock.json` を使います。後者はSingleFile解析のSDK依存を含み、通常版・実行限定版・メタデータ同梱版で共有します。依存を更新するときは、次のコマンドで配布用のロックファイルも明示的に更新し、解決した版の差分を確認します。

```powershell
dotnet restore BeMusicSeeker/BeMusicSeeker.csproj --runtime win-x64 --force-evaluate -p:Platform=x64 -p:Configuration=Release -p:PublishProfile=WinX64SelfContained
```

通常のpublish経路はロックファイルに従う復元を維持します。ロックファイルの欠落は出力を変更する前に拒否し、不一致のときに再生成へ切り替えません。

#### 公開候補の検証

正式リリース前は `full --distribution-catalog <absolute catalog>` で公開予定の候補を検証し、合格した同じZIPを公開します。`full` は `main` へのマージ前に実行し、失敗した場合は元のブランチで通常どおり修正して、候補の生成からやり直します。合格後の再ビルドやZIPの再生成を、同じ候補の検証済みとして扱いません。

`full` に合格した候補だけを公開することは、この手順で守ります。公開スクリプトは `full` の結果を読まず、合格の有無を判定しません。公開スクリプトが検査するのは、候補の取り違えや作り直し忘れなどの操作の誤りです。検査の内容は[下書きと公開](#下書きと公開)に示します。

候補を再利用できる条件と、通常開発のコミット・`dev` への統合で行う検証は[実行範囲の選択](testing.md#実行範囲の選択)に従います。

実機確認の推奨と未実施の扱いは[検証方針](testing.md#検証方針)に従います。実機確認の結果待ちをリリース完了の条件にはしません。`full` の必須の自動検証と、公開時のタグ・資産・リモートブランチの照合は維持します。

### 正式リリースの準備

作業ツリーをクリーンにした `dev` で候補を生成し、`full` に合格してから、最新の公開 `main` に対象の `dev` をローカルでマージします。各コマンドの成功を確認してから次へ進みます。

```powershell
git fetch origin --tags
git switch dev
git pull --ff-only
# ここで対象のdevのコミットを確定する
$candidate = Join-Path (Get-Location) 'artifacts/candidates/release-1'
dotnet run --project tools/BeMusicSeeker.Verify -- prepare-candidate --output $candidate
dotnet run --project tools/BeMusicSeeker.Verify -- full --distribution-catalog "$candidate/catalog.json"
# fullの合格を確認してからmainへマージする
git switch main
git pull --ff-only
git merge --no-ff dev
pwsh -NoProfile -File scripts/release.ps1 -CreateDraft -DistributionCatalog "$candidate/catalog.json"
```

`full` が失敗した場合や自動整形で差分が出た場合は、`main` へマージする前に `dev` で修正・コミットします。候補を再利用できるかは[実行範囲の選択](testing.md#実行範囲の選択)で判断し、作り直す場合は新しい出力先へ生成して `full` を再実行します。

公開 `main` が `dev` の祖先であれば、マージ後のツリーは候補を生成した `dev` と同じになります。`main` だけにある変更は、先に `dev` へマージしてから候補を生成します。

公開 `main` への反映はRelease公開後に行います。準備中のHEADは公開 `main` を祖先に持つことが必要です。緊急修正では、`main` から分岐した修正ブランチで候補の生成と `full` を行い、上記の `dev` の代わりにその修正ブランチをマージします。

### 下書きと公開

[release.ps1](../../../scripts/release.ps1) は、明示した配布候補の目録のCurrentと任意のメタデータ同梱版、版別のリリースノートを使います。すべてのモードで `-DistributionCatalog` に絶対パスが必要です。正式版の準備・公開は、作業ツリーがクリーンな `main` 上で実行します。

すべてのモードで、生成物の作成・タグ・Releaseの操作より前に候補を検査し、次のいずれかに当たる場合は停止します。

- 候補の版が正本の版と違う、ZIPが標準の名前でない、ZIPがない、ZIPのサイズ・SHA-256が目録と違う、配置が不正。
- 目録に生成元のコミットがない、またはそのコミットがローカルのリポジトリにない。クリーンでない作業ツリーから生成した候補が該当します。
- 生成元のコミットとHEADのツリーに差がある。`tests/` 配下と、公開時の生成物（`update.json`、`docs/` 直下のHTML、`docs/.nojekyll`）の差は対象にしません。停止時は差のあるパスを表示します。

ツリーの比較は、古い候補の取り違え、修正後の候補の作り直し忘れ、`dev` にない変更が `main` に混ざった状態での公開を検出します。コミットの一致や祖先関係ではなく内容で比べるため、マージコミットや公開時の生成物のコミットでHEADが進んでいても停止しません。

既定では通常版と、候補にある場合はメタデータ同梱版のアプリZIPを配信します。`-MetadataBundleOnly` を指定すると、`full` で検証した候補から同梱版だけを選びます。メタデータの更新で利用者の手元の再解析を減らしたい版などに使います。通常版は同梱版の内容一致を確かめる基準として候補に残ります。`update.json` には選んだアプリZIPを順に載せ、[v3.1.0.0以前のアプリとの互換](../integration/portable-update.md#v3100以前のアプリとの互換)のため並び順で `kind` を付けます。同じ版の `-CreateDraft` と `-PublishDraft` には同じ指定を使います。

FFmpegのDLLを含む各Releaseには、選んだアプリZIPと共に、対応するソース資産 `ffmpeg-9.1-source.zip` を1点添付します。メタデータ同梱版のみのReleaseとプレビュー版にも同じ条件を適用します。下書きの作成時は、リリースノートの先頭にそのタグのソース資産への案内段落を置きます。各アプリZIPにはDLL、ライセンス本文、権利表示、取得案内を収録します。

ソース資産は、目録とツリーの照合を終えた候補の生成元コミット（`SourceCommit`）から `git archive` で作成します。[署名を確認した上流の原本と再ビルド手順](../../../third_party/ffmpeg/README.md)、[映像ブリッジのソースとビルド手順](../../../native/VideoBridge)、プロジェクトのライセンス、LGPL本文、MinGW-w64の権利表示をリポジトリと同じ配置で収録します。リリース処理は、ソースZIP内の上流原本のSHA-256を既知の値と照合します。FFmpegの更新時は、対応する原本、ビルド条件、配布DLL、ハッシュ、資産名と取得案内を同じ変更で更新します。過去の版では各タグのReleaseから、その版に対応する資産を取得できます。[FFmpegの配布案内](https://ffmpeg.org/legal.html)、[LGPL 2.1第4条・第6条](../../../third_party/licenses/03-LGPL-2.1.txt)。

| 操作 | 処理と照合 |
| --- | --- |
| `-CreateDraft` | 配信するアプリZIPから公開メタデータとPages HTMLを生成し、生成物だけをコミットする。HEADへ正式タグを付け、タグだけを送信して下書きを作成し、アプリZIPとソース資産を照合する。 |
| `-PublishDraft` | HEADとローカル・リモートタグ、公開メタデータとローカルのアプリZIPの版・名前・サイズ・SHA-256を照合する。アプリZIPとソース資産の集合・名前・サイズ・SHA-256をGitHub上の資産に照合する。公開mainがHEADの祖先であることを確認し、Release公開、公開後の資産照合、mainへの通常送信、リモートブランチとの一致確認の順に進める。 |

本文の先頭は、次の1行を独立した段落にします。`{tag}` には、当該ReleaseのタグをURLのパス成分としてエンコードした値が入ります。

```markdown
[FFmpeg 9.1 対応ソース (LGPL-2.1-or-later)](https://github.com/Neeted/bemusicseeker-unofficial-fork/releases/download/{tag}/ffmpeg-9.1-source.zip)
```

案内だけの本文は行末の改行を省略できます。本文が続く場合は空行で区切ります。改行にはLFとCRLFを使えます。タイトルと案内段落の後の本文はGitHub上で編集できます。`-CreateDraft` の再実行は、先頭が正しい場合は元の本文をそのまま保ちます。案内の欠落や変更があれば、元の本文をすべて残して先頭に正しい案内段落を追加します。プレビューの作成・再同期でも同じ規則を適用します。

`-PublishDraft` は公開直前と公開直後、既公開の再実行で、そのタグの案内段落が先頭にあることを確認します。先頭の案内が異なる場合はその時点で停止し、公開前なら下書きを保持し、いずれの場合も `main` の送信を止めます。公開後は `main` を `dev` へマージして生成物・修正を引き継ぎます。

```powershell
pwsh -NoProfile -File scripts/release.ps1 -PublishDraft -DistributionCatalog "$candidate/catalog.json"
git switch dev
git merge main
git push origin dev
```

同名タグが別コミットを指す場合は停止します。下書き作成後にソースを修正する場合は、新しい版の候補として準備します。

Releaseの公開に失敗したらmainを送信しません。mainへの送信だけが失敗した場合は、同じRelease・タグ・資産を照合して `-PublishDraft` を再実行できます。公開mainが分岐している場合は停止します。

資産の照合には、`gh release view --json assets` で各資産のSHA-256（`digest`）を取得できるGitHub CLIを使います。下書きを再作成すると、不足または内容の異なる資産をアップロードし、余剰資産を除去します。公開済みのReleaseに対する再実行は資産を照合し、不一致の場合は停止します。

### プレビュー版

`dev` の確定したソースから候補を生成し、`full` に合格した後、`release.ps1 -CreatePrereleaseDraft -PreviewSuffix preview.1 -DistributionCatalog <absolute catalog>` を実行します。HEADにプレビュータグを付け、prereleaseの下書きを作成します。本文の編集後はプレビュータグに対応するソース資産と本文先頭の案内段落を確認し、GitHub上で公開します。追跡中の公開メタデータと公開mainは変更しません。

次の候補では `preview.2` など新しい接尾辞を使います。`-PublishDraft` は正式版専用です。

## 実装とテストの対応

| 仕様項目 | 実装箇所 | テスト・確認方法 |
| --- | --- | --- |
| ブランチと作業起点・コミット・統合方法 | [AGENTS.md](../../../AGENTS.md)、[CONTRIBUTING.md](../../../CONTRIBUTING.md)、[エージェント運用](agent-workflow.md)、[開発手順](../../setup.md)、GitHubのブランチ・タグ設定 | 文書と設定を照合する。統合手順は隔離したリポジトリの実Gitでfast-forward、分岐時の停止、作業ブランチのrebase、公開履歴のマージ、最新 `dev` からの次ブランチ作成と統合済み・全ワークツリー未使用の完了ブランチ削除を確認する。責任者による検証・独立レビュー後のローカルコミット、メイン作業ツリーの統合専用運用、準備済み単位からの統合、更新後の必要な検証・レビュー、統合引継ぎの版・根拠と全体ルートの確認は担当間の連絡と対象版を照合する。 |
| バージョンの正本・互換ファイル不変・公開順序 | [release.ps1](../../../scripts/release.ps1) | [ReleaseScriptVersionSourceTests](../../../tests/BeMusicSeeker.Core.Tests/Verification/ReleaseScriptVersionSourceTests.cs) をCoreの日常検証で実行する。実Gitと専有のローカルのリモートを使い、`gh` と文書生成だけを代替して実際の公開は行わず、本番スクリプトの入口から生成物・参照・失敗時の副作用を確認する。 |
| 正式リリース前の配布物生成と引渡し | [publish.ps1](../../../scripts/publish.ps1)、[検証入口](../../../tools/BeMusicSeeker.Verify/README.md) | `prepare-candidate` で生成・構成検査し、指定した同じ候補の `full` で既存データの利用、更新・起動を確認する。`full` の合格は手順で確認する。 |
| 公開時の候補と対応ソース、下書きの同期と公開 | [release.ps1](../../../scripts/release.ps1)、[DistributionPreparer](../../../tests/BeMusicSeeker.TestSupport/Verification/DistributionPreparer.cs) | [ReleaseScriptVersionSourceTests](../../../tests/BeMusicSeeker.Core.Tests/Verification/ReleaseScriptVersionSourceTests.cs) が候補の生成元コミットとHEADの照合、ソース資産の内容、更新情報に載るアプリZIP、正式版・プレビュー版の資産照合と不一致時の停止を確認する。生成元コミットの記録は [DistributionPreparerTests](../../../tests/BeMusicSeeker.Core.Tests/Verification/DistributionPreparerTests.cs) が確認する。 |
| 表示リソースの整合 | [Resources.resx](../../../BeMusicSeeker/Properties/Resources.resx)、[翻訳](../../../lang) | [LocalizationResourceParityTests](../../../tests/BeMusicSeeker.Core.Tests/Localization/LocalizationResourceParityTests.cs)。履歴内容は差分で確認する。 |
| 実公開 | [release.ps1](../../../scripts/release.ps1) | 自動テストでは実GitHubを変更しない。許可された公開でタグ・資産・リモートブランチの照合結果を確認する。 |

## 関連資料

[ポータブル更新](../integration/portable-update.md)、[検証](testing.md)、[アーキテクチャ](../core/architecture.md)、[開発環境の構築](../../setup.md)。
