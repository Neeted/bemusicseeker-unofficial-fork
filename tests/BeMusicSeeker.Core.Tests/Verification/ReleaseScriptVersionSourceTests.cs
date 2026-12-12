using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Processes;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("ProcessIntegration")]
public sealed class ReleaseScriptVersionSourceTests
{
    private const string Version = "9.9.9.9";
    private const string Tag = "v9.9.9.9";
    private const string SourceZipName = "ffmpeg-9.1-source.zip";
    private const string SourceTarPath = "third_party/ffmpeg/ffmpeg-9.1.tar.xz";
    private const string OriginalTarSha256 = "1A4D394AE63D190A526CD052EB4415C156B5C5E2DF37EFAB41A7DE0B8FDE2433";
    private static readonly string[] SourceFilePaths =
    [
        "LICENSE",
        "native/VideoBridge/README.md",
        "native/VideoBridge/bms_video.c",
        "native/VideoBridge/bms_video.h",
        "native/VideoBridge/build-x64.cmd",
        "third_party/ffmpeg/README.md",
        "third_party/ffmpeg/build-sdk.sh",
        SourceTarPath,
        "third_party/licenses/03-LGPL-2.1.txt",
        "third_party/licenses/26-MinGW-w64-runtime.txt"
    ];

    /// <summary>MSTestが各ケースへ渡す取消と診断の文脈です。</summary>
    public required TestContext TestContext { get; set; }

    /// <summary>
    /// mainより複数commit先でも正式draftと更新manifestを作り、候補のSourceCommitから対応ソースを添付する。
    /// 本文先頭の案内と元ノートを確認し、別commitの出力、原本や補助ソースの欠落、更新manifestへの混入、生成物以外のcommit、remote mainの先行更新を検出する。
    /// </summary>
    /// <remarks>一時領域の実git履歴とremoteを実スクリプトへ渡す。gh/文書生成は局所fixtureに差し替える。</remarks>
    [TestMethod]
    public async Task CreateDraftUsesCanonicalVersionAndCommitsOnlyGeneratedFilesWithMultipleAheadCommits()
    {
        await RunCaseAsync(true, RepositoryStart.Clean, async fixture =>
        {
            await fixture.AddCommitAsync("source-a.txt", "first ahead commit");
            await fixture.AddCommitAsync("source-b.txt", "second ahead commit");
            string aheadHeadBefore = await fixture.HeadCommitAsync();
            string candidateCommit = await fixture.CreateSameTreeRootCommitAsync();
            Assert.AreNotEqual(aheadHeadBefore, candidateCommit);
            fixture.WriteCatalog(candidateCommit);
            fixture.CaptureSourceZip = true;
            string remoteMainBefore = await fixture.RemoteMainCommitAsync();

            ProcessResult result = await fixture.RunReleaseAsync("-CreateDraft");

            AssertSuccess(result);
            Assert.AreEqual(remoteMainBefore, await fixture.RemoteMainCommitAsync(), result.CombinedOutput);
            Assert.AreEqual(await fixture.HeadCommitAsync(), await fixture.LocalTagCommitAsync(Tag));

            string[] generatedDiff = await fixture.DiffNamesAsync(aheadHeadBefore);
            CollectionAssert.AreEquivalent(
                new[] { "docs/index.html", "docs/index.ja.html", "update.json" },
                generatedDiff,
                result.CombinedOutput);
            Assert.AreEqual(0, Directory.GetFiles(fixture.DistRoot, "update-v*.json").Length);
            Assert.IsFalse(File.Exists(Path.Combine(fixture.Root, "version.txt")));

            using var manifest = JsonDocument.Parse(File.ReadAllText(fixture.UpdateManifestPath));
            Assert.AreEqual(Version, manifest.RootElement.GetProperty("version").GetString());
            Assert.AreEqual(Tag, manifest.RootElement.GetProperty("releaseTag").GetString());
            JsonElement assets = manifest.RootElement.GetProperty("assets");
            Assert.AreEqual(2, assets.GetArrayLength());

            AssertManifestAsset(assets[0], fixture.NormalPackagePath, "app", false);
            AssertManifestAsset(assets[1], fixture.MetadataPackagePath, "app-with-metadata", true);
            AssertReleaseAssetNames(fixture, Tag, fixture.NormalPackagePath, fixture.MetadataPackagePath);
            AssertSourceNotes(fixture, Tag, fixture.ReadOriginalNotes());
            AssertSourceZip(fixture, candidateCommit);
        });
    }

    /// <summary>
    /// 同梱版のみの指定ではReleaseに同梱版と対応ソース、manifestに同梱版を載せ、旧版が要求するkind=appを同梱版へ付ける。
    /// 空のノートへの案内追加、日時だけの手書き本文の原文保持を確認し、通常版の誤配信、旧版が拒否するmanifest、同じ指定のない公開で配信集合の不一致を見逃す誤りを検出する。
    /// </summary>
    /// <remarks>一時領域の実git履歴とremoteを実スクリプトで操作する。gh/文書生成だけを局所fixtureへ差し替え、外部公開せずtag・commit・配信順の保証を保つ。</remarks>
    [TestMethod]
    public async Task MetadataBundleOnlyPublishesBundleAndSourceWithBundleAsLegacyAppAsset()
    {
        await RunCaseAsync(true, RepositoryStart.Clean, async fixture =>
        {
            string metadataName = Path.GetFileName(fixture.MetadataPackagePath);
            string normalName = Path.GetFileName(fixture.NormalPackagePath);
            await fixture.AddCommitAsync($"release notes/{Tag} リリースノート.md", string.Empty);
            await fixture.WriteCatalogForHeadAsync();
            ProcessResult created = await fixture.RunReleaseAsync("-CreateDraft", "-MetadataBundleOnly");

            AssertSuccess(created);
            using (var manifest = JsonDocument.Parse(File.ReadAllText(fixture.UpdateManifestPath)))
            {
                // v3.1.0.0以前のアプリが必須とする項目を、現行アプリが要求しなくなっても出力し続けることを確かめます。
                JsonElement root = manifest.RootElement;
                Assert.AreEqual(1, root.GetProperty("schemaVersion").GetInt32());
                Assert.AreEqual(Tag, root.GetProperty("releaseTag").GetString());
                Assert.AreEqual(1, root.GetProperty("packageFormatVersion").GetInt32());
                Assert.AreEqual("1", root.GetProperty("minimumUpdaterVersion").GetString());
                JsonElement assets = root.GetProperty("assets");
                Assert.AreEqual(1, assets.GetArrayLength());
                AssertManifestAsset(assets[0], fixture.MetadataPackagePath, "app", true);
                Assert.IsFalse(string.IsNullOrWhiteSpace(assets[0].GetProperty("label").GetString()));
            }
            string createCommand = fixture.GhLogLines().Single(line => line.StartsWith("release create ", StringComparison.Ordinal));
            StringAssert.Contains(createCommand, metadataName);
            Assert.IsFalse(createCommand.Contains(normalName, StringComparison.Ordinal), createCommand);

            AssertReleaseAssetNames(fixture, Tag, fixture.MetadataPackagePath);
            AssertSourceNotes(fixture, Tag, string.Empty);

            const string manualNotes = "2026-12-09T01:00:00+09:00";
            fixture.ModifyRemoteRelease(Tag, release => release["body"] = manualNotes);
            AssertSuccess(await fixture.RunReleaseAsync("-CreateDraft", "-MetadataBundleOnly"));
            AssertSourceNotes(fixture, Tag, manualNotes);

            ProcessResult withoutOption = await fixture.RunReleaseAsync("-PublishDraft");

            AssertFailure(withoutOption);
            Assert.IsFalse(fixture.GhLogLines().Any(line => line.Contains("--draft=false", StringComparison.Ordinal)));

            ProcessResult published = await fixture.RunReleaseAsync("-PublishDraft", "-MetadataBundleOnly");

            AssertSuccess(published);
            Assert.AreEqual(await fixture.HeadCommitAsync(), await fixture.RemoteMainCommitAsync());
            AssertReleaseAssetNames(fixture, Tag, fixture.MetadataPackagePath);
        });
    }

    /// <summary>
    /// 同梱版のみの指定で候補に同梱版がない入力はdraft生成を拒否し、通常版の公開へ黙って切り替える誤りを検出する。
    /// </summary>
    /// <remarks>一時領域の実git履歴とremoteを実スクリプトへ渡す。gh/文書生成は局所fixtureに差し替える。</remarks>
    [TestMethod]
    public async Task MetadataBundleOnlyRequiresMetadataCandidate()
    {
        await RunCaseAsync(false, RepositoryStart.Clean, async fixture =>
        {
            ProcessResult result = await fixture.RunReleaseAsync("-CreateDraft", "-MetadataBundleOnly");

            AssertFailure(result);
            Assert.IsNull(await fixture.LocalTagCommitAsync(Tag));
            Assert.AreEqual(fixture.InitialHead, await fixture.HeadCommitAsync());
            Assert.AreEqual(0, fixture.GhLogLines().Count(line => line.StartsWith("release ", StringComparison.Ordinal)), result.CombinedOutput);
        });
    }

    /// <summary>
    /// 既存manifestが同じreleaseなら公開時刻を保持し、別releaseなら更新することで、再実行による時刻の改変と別版の時刻流用を検出する。
    /// </summary>
    /// <remarks>一時領域の実git履歴とremoteを実スクリプトで操作する。gh/文書生成だけを局所fixtureへ差し替え、外部公開せずtag・commit・配信順の保証を保つ。</remarks>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CreateDraftPublishedAtIsReusedOnlyForTheSameRelease(bool sameRelease)
    {
        await RunCaseAsync(false, RepositoryStart.Clean, async fixture =>
        {
            const string previousPublishedAt = "2000-01-02T03:04:05Z";
            await fixture.SeedExistingManifestAsync(
                sameRelease ? Version : "1.0.0.0",
                sameRelease ? Tag : "v1.0.0.0",
                previousPublishedAt);

            ProcessResult result = await fixture.RunReleaseAsync("-CreateDraft");

            AssertSuccess(result);
            using var manifest = JsonDocument.Parse(File.ReadAllText(fixture.UpdateManifestPath));
            string? publishedAt = manifest.RootElement.GetProperty("publishedAt").GetString();
            if (sameRelease)
            {
                Assert.AreEqual(previousPublishedAt, publishedAt);
            }
            else
            {
                Assert.AreNotEqual(previousPublishedAt, publishedAt);
            }
        });
    }

    /// <summary>
    /// 目録が記録するZIPの内容・サイズ・版・標準名・存在のどれか一つが実体や正本と一致しない入力を、生成物・タグ・gh のRelease操作より前に拒否する。
    /// 実体が変わったZIPやサイズ違い、別の版、標準名でないZIP、欠落したZIPを公開候補として受理する誤りを検出する。
    /// </summary>
    /// <remarks>一時領域の実git履歴とremoteを実スクリプトへ渡す。各行は一つの検査だけが失敗する入力で、gh/文書生成は局所fixtureに差し替える。</remarks>
    [TestMethod]
    [DataRow("hash")]
    [DataRow("size")]
    [DataRow("version")]
    [DataRow("name")]
    [DataRow("missing-zip")]
    public async Task ReleaseRejectsCatalogThatDoesNotMatchThePackagesBeforeSideEffects(string mismatch)
    {
        await RunCaseAsync(true, RepositoryStart.Clean, async fixture =>
        {
            switch (mismatch)
            {
                case "hash":
                    // サイズと名前は目録のままで、内容だけが違うZIPにする。
                    fixture.RewriteNormalPackageContent();
                    break;
                case "size":
                    fixture.ModifyCatalog(catalog => catalog["Current"]!["sizeBytes"] = new FileInfo(fixture.NormalPackagePath).Length + 1);
                    break;
                case "version":
                    fixture.ModifyCatalog(catalog => catalog["Current"]!["version"] = "1.0.0.0");
                    break;
                case "name":
                    // サイズとSHA-256は一致するが、標準のZIP名ではない。
                    string renamed = Path.Combine(fixture.DistRoot, "nonstandard.zip");
                    File.Copy(fixture.NormalPackagePath, renamed);
                    fixture.ModifyCatalog(catalog => catalog["Current"]!["packagePath"] = renamed);
                    break;
                case "missing-zip":
                    File.Delete(fixture.NormalPackagePath);
                    break;
                default:
                    Assert.Fail("Unknown mismatch: " + mismatch);
                    break;
            }
            Func<ProcessResult, Task> assertUnchanged = await CaptureUnchangedStateAsync(fixture);

            ProcessResult result = await fixture.RunReleaseAsync("-CreateDraft");

            await assertUnchanged(result);
            Assert.AreEqual(0, fixture.GhLogLines().Count, result.CombinedOutput);
        });
    }

    /// <summary>
    /// -CreateDraftで、目録のSourceCommitが無い・空・nullの入力と、ローカルのリポジトリに存在しないコミットIDの入力を、
    /// 生成物・タグ・gh のRelease操作より前に拒否する。クリーンな作業ツリーで作られていない候補や別のリポジトリの候補を受理する誤りを検出する。
    /// </summary>
    /// <remarks>この検査が無ければ成功する入力(ZIPと目録は正しく、HEADは生成元のまま)から、SourceCommitだけを壊す。</remarks>
    [TestMethod]
    [DataRow("absent")]
    [DataRow("empty")]
    [DataRow("null")]
    [DataRow("missing-local")]
    public async Task CreateDraftRequiresARecordedSourceCommitThatExistsLocally(string form)
    {
        await RunCaseAsync(true, RepositoryStart.Clean, async fixture =>
        {
            switch (form)
            {
                case "absent": fixture.WriteCatalog(null, omitSourceCommit: true); break;
                case "empty": fixture.WriteCatalog(""); break;
                case "null": fixture.WriteCatalog(null); break;
                case "missing-local": fixture.WriteCatalog(new string('a', 40)); break;
                default: Assert.Fail("Unknown form: " + form); break;
            }
            Func<ProcessResult, Task> assertUnchanged = await CaptureUnchangedStateAsync(fixture);

            ProcessResult result = await fixture.RunReleaseAsync("-CreateDraft");

            await assertUnchanged(result);
            StringAssert.Contains(result.CombinedOutput, "SourceCommit");
        });
    }

    /// <summary>
    /// -CreatePrereleaseDraftで、目録の生成元からdevのソースが変わっている入力を拒否し、preview tagをローカルにもremoteにも作らない。
    /// 正式版以外のモードでだけ生成元の一致を省く誤りを検出する。
    /// </summary>
    /// <remarks>この検査が無ければ成功する入力(devへ移りソースを変更するコミットを積み、目録は古い生成元のまま)にする。</remarks>
    [TestMethod]
    public async Task PrereleaseDraftRejectsSourceChangedSinceTheCandidateWasPrepared()
    {
        await RunCaseAsync(true, RepositoryStart.Clean, async fixture =>
        {
            await fixture.CheckoutDevelopmentBranchAsync();
            await fixture.AddCommitAsync("src.txt", "changed after the candidate was prepared");
            Func<ProcessResult, Task> assertUnchanged = await CaptureUnchangedStateAsync(fixture);

            ProcessResult result = await fixture.RunReleaseAsync("-CreatePrereleaseDraft");

            await assertUnchanged(result);
            StringAssert.Contains(result.CombinedOutput, "src.txt");
        });
    }

    /// <summary>
    /// -PublishDraftで、draft作成後に目録の生成元とHEADのソースが食い違う入力を拒否し、Releaseの公開(--draft=false)もremote mainの更新も行わない。
    /// 作成時だけ生成元を確かめ、公開時に別のソースの候補で公開する誤りを検出する。
    /// </summary>
    /// <remarks>この検査が無ければ成功する入力(HEAD・タグ・追跡中のupdate.json・Release資産が整合している)から、目録のSourceCommitだけを古いコミットへ戻す。</remarks>
    [TestMethod]
    public async Task PublishDraftRejectsACatalogPreparedFromDifferentSource()
    {
        await RunCaseAsync(true, RepositoryStart.Clean, async fixture =>
        {
            await fixture.AddCommitAsync("src.txt", "source change");
            await fixture.WriteCatalogForHeadAsync();
            AssertSuccess(await fixture.RunReleaseAsync("-CreateDraft"));
            string remoteMainBefore = await fixture.RemoteMainCommitAsync();
            fixture.WriteCatalog(fixture.InitialHead);

            ProcessResult result = await fixture.RunReleaseAsync("-PublishDraft");

            AssertFailure(result);
            StringAssert.Contains(result.CombinedOutput, "src.txt");
            Assert.IsFalse(fixture.GhLogLines().Any(line => line.Contains("--draft=false", StringComparison.Ordinal)));
            Assert.AreEqual(remoteMainBefore, await fixture.RemoteMainCommitAsync());
        });
    }

    /// <summary>
    /// 目録の生成元とHEADのツリーに、tests/配下・ルートのupdate.json・docs/直下の*.html・docs/.nojekyll以外の差がある入力を拒否し、差のあるパスを表示する。
    /// 名前が似ているだけのパス(tests-data/、src/tests/、nested/update.json、docs/の下位のhtml、docs/のmd)を除外する誤りと、
    /// リネームで除外対象へ移した元パスの削除を見落とす誤りを検出する。
    /// </summary>
    /// <remarks>この検査が無ければ成功する入力から、生成元からのコミット一つだけを足す。除外対象と対象外が混在する行は、対象外のパスだけを表示する。</remarks>
    [TestMethod]
    [DataRow("src.txt")]
    [DataRow("docs/guide.md")]
    [DataRow("docs/sub/page.html")]
    [DataRow("tests-data/x.txt")]
    [DataRow("src/tests/x.txt")]
    [DataRow("nested/update.json")]
    [DataRow("rename")]
    [DataRow("mixed")]
    public async Task CreateDraftRejectsSourceDifferencesOutsideTheExcludedPaths(string change)
    {
        await RunCaseAsync(false, RepositoryStart.Clean, async fixture =>
        {
            string[] offending;
            string[] allowed = [];
            switch (change)
            {
                case "rename":
                    await fixture.AddCommitAsync("source.txt", "content");
                    await fixture.WriteCatalogForHeadAsync();
                    await fixture.RenameCommitAsync("source.txt", "tests/source.txt");
                    offending = ["source.txt"];
                    allowed = ["tests/source.txt"];
                    break;
                case "mixed":
                    await fixture.AddFilesCommitAsync(("tests/a.txt", "a"), ("docs/page.html", "page"), ("src.txt", "source"));
                    offending = ["src.txt"];
                    allowed = ["tests/a.txt", "docs/page.html"];
                    break;
                default:
                    await fixture.AddCommitAsync(change, "changed");
                    offending = [change];
                    break;
            }
            Func<ProcessResult, Task> assertUnchanged = await CaptureUnchangedStateAsync(fixture);

            ProcessResult result = await fixture.RunReleaseAsync("-CreateDraft");

            await assertUnchanged(result);
            // PowerShellのエラー表示は色指定を含み、メッセージの最初の改行以降を装飾付きの行へ折り返すため、装飾を除いて行末のパスを照合する。
            string[] lines = System.Text.RegularExpressions.Regex.Replace(result.CombinedOutput, "\u001B\\[[0-9;]*m", "")
                .Split('\n').Select(line => line.Trim()).ToArray();
            bool Listed(string path) => lines.Any(line => line == path || line.EndsWith(" " + path, StringComparison.Ordinal));
            foreach (string path in offending) { Assert.IsTrue(Listed(path), result.CombinedOutput); }
            foreach (string path in allowed) { Assert.IsFalse(Listed(path), result.CombinedOutput); }
        });
    }

    /// <summary>
    /// 目録の生成元からの差が除外対象(tests/配下の追加、update.jsonの変更、docs/直下のhtmlの追加と変更、docs/.nojekyllの変更)だけなら、
    /// また目録の生成元が祖先ではなくても同じツリーのコミットなら受理し、draft作成まで進む。コミットIDの一致や祖先関係で判定して、
    /// 同じソースの候補を拒否する誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow("excluded-paths")]
    [DataRow("same-tree-non-ancestor")]
    public async Task CreateDraftAcceptsExcludedPathsAndANonAncestorCommitWithTheSameTree(string kind)
    {
        await RunCaseAsync(false, RepositoryStart.Clean, async fixture =>
        {
            if (kind == "excluded-paths")
            {
                await fixture.AddFilesCommitAsync(
                    ("tests/new.txt", "new"),
                    ("tests/deep/x.txt", "deep"),
                    ("update.json", "{\"unchanged\":false}\n"),
                    ("docs/index.html", "edited"),
                    ("docs/extra.html", "added"),
                    ("docs/.nojekyll", "marker"));
            }
            else
            {
                fixture.WriteCatalog(await fixture.CreateSameTreeRootCommitAsync());
            }

            ProcessResult result = await fixture.RunReleaseAsync("-CreateDraft");

            AssertSuccess(result);
            Assert.AreEqual(await fixture.HeadCommitAsync(), await fixture.LocalTagCommitAsync(Tag));
        });
    }

    /// <summary>
    /// -CreateDraftの再実行(HEADが生成物のコミットだけ進んだ状態)も成功し、新しいコミットを作らず、タグも同じHEADを指したままにする。
    /// 生成物だけが異なる候補の拒否、余分なcommit、案内が先頭にある本文の改行・手書きHTML・題名を再編集する誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task CreateDraftCanBeRunTwiceWithoutCreatingAnotherCommit()
    {
        await RunCaseAsync(true, RepositoryStart.Clean, async fixture =>
        {
            AssertSuccess(await fixture.RunReleaseAsync("-CreateDraft"));
            string releaseHead = await fixture.HeadCommitAsync();
            Assert.AreNotEqual(fixture.InitialHead, releaseHead);
            const string humanTitle = "Hand-edited title";
            string humanBody = $"{SourceParagraph(Tag)}\r\n\r\nRebuild FFmpeg<br>\r\n\r\n<a href='{SourceAssetUrl(Tag)}'>Download here</a>";
            fixture.ModifyRemoteRelease(Tag, release =>
            {
                release["title"] = humanTitle;
                release["body"] = humanBody;
            });

            ProcessResult second = await fixture.RunReleaseAsync("-CreateDraft");

            AssertSuccess(second);
            Assert.AreEqual(releaseHead, await fixture.HeadCommitAsync(), second.CombinedOutput);
            Assert.AreEqual(releaseHead, await fixture.LocalTagCommitAsync(Tag));
            Assert.IsFalse(fixture.GhLogLines().Any(line =>
                line.StartsWith("release upload ", StringComparison.Ordinal) || line.StartsWith("release edit ", StringComparison.Ordinal)));
            JsonObject after = fixture.ReadRemoteRelease(Tag);
            Assert.AreEqual(humanTitle, after["title"]?.GetValue<string>());
            Assert.AreEqual(humanBody, after["body"]?.GetValue<string>());
        });
    }

    /// <summary>
    /// 生成元とHEADのツリーが一致しても必須ソースの欠落・公式原本の改変は拒否し、生成物、タグ、Releaseを操作せず一時ファイルを回収する。
    /// </summary>
    [TestMethod]
    [DataRow("missing")]
    [DataRow("modified-original")]
    public async Task CreateDraftRejectsMissingOrModifiedCorrespondingSource(string change)
    {
        await RunCaseAsync(false, RepositoryStart.Clean, async fixture =>
        {
            if (change == "missing")
            {
                await fixture.RemoveTrackedSourceFileAsync("native/VideoBridge/bms_video.h");
            }
            else
            {
                await fixture.AlterSourceTarAsync();
            }
            await fixture.WriteCatalogForHeadAsync();
            Func<ProcessResult, Task> assertUnchanged = await CaptureUnchangedStateAsync(fixture);

            ProcessResult result = await fixture.RunReleaseAsync("-CreateDraft");

            await assertUnchanged(result);
            StringAssert.Contains(result.CombinedOutput, change == "missing" ? "git archive" : "SHA-256");
            StringAssert.Contains(result.CombinedOutput, change == "missing" ? "native/VideoBridge/bms_video.h" : SourceTarPath);
            Assert.IsEmpty(Directory.GetFileSystemEntries(fixture.ReleaseTempRoot));
        });
    }

    /// <summary>
    /// 目録のハッシュとサイズが一致していても対応ソースを管理対象とするアプリZIPを拒否し、更新でソースを配布する誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow(SourceZipName)]
    [DataRow(SourceTarPath)]
    public async Task CreateDraftRejectsCorrespondingSourceInManagedAppZip(string path)
    {
        await RunCaseAsync(false, RepositoryStart.Clean, async fixture =>
        {
            fixture.AddManagedPackageEntry(path);
            await fixture.WriteCatalogForHeadAsync();
            Func<ProcessResult, Task> assertUnchanged = await CaptureUnchangedStateAsync(fixture);

            ProcessResult result = await fixture.RunReleaseAsync("-CreateDraft");

            await assertUnchanged(result);
            string forbiddenPath = path == SourceZipName ? SourceZipName : "third_party/ffmpeg";
            StringAssert.Contains(result.CombinedOutput, "release asset");
            StringAssert.Contains(result.CombinedOutput, $"{Path.GetFileName(fixture.NormalPackagePath)}: {forbiddenPath}");
        });
    }

    /// <summary>
    /// 正式/プレビューの再実行で欠落・余剰・同名同サイズで改変された資産を修復する。別タグの案内や手書きリンク、未閉じのマークアップを含む本文を保って先頭に案内を追加し、題名と他のタグも保つ。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DraftRerunRepairsOnlyTheTargetReleaseAssetsAndPrependsSourceParagraph(bool preview)
    {
        await RunCaseAsync(true, RepositoryStart.Clean, async fixture =>
        {
            if (preview) { await fixture.CheckoutDevelopmentBranchAsync(); }
            string tag = preview ? Tag + "-preview.1" : Tag;
            string mode = preview ? "-CreatePrereleaseDraft" : "-CreateDraft";
            string otherTag = preview ? Tag : Tag + "-preview.1";
            const string humanTitle = "Hand-edited draft title";
            string unclosedMarkup = preview ? "<!--" : "~~~";
            string humanBody = $"{SourceParagraph(otherTag)}\r\n\r\n[My source link]({SourceAssetUrl(tag)})\r\n\r\n{unclosedMarkup}\r\nUnclosed section";
            const string surplus = "old-source.zip";
            string normalName = Path.GetFileName(fixture.NormalPackagePath);
            string metadataName = Path.GetFileName(fixture.MetadataPackagePath);
            AssertSuccess(await fixture.RunReleaseAsync(mode));

            JsonObject before = fixture.ReadRemoteRelease(tag);
            fixture.WriteRemoteRelease(otherTag, before);
            fixture.ModifyRemoteRelease(tag, release =>
            {
                JsonArray assets = GetRemoteAssets(release);
                JsonNode normal = FindRemoteAsset(release, normalName);
                normal["digest"] = "sha256:" + new string('0', 64);
                assets.Remove(FindRemoteAsset(release, SourceZipName));
                assets.Add(new JsonObject { ["name"] = surplus, ["size"] = 1 });
                release["title"] = humanTitle;
                release["body"] = humanBody;
            });
            int logStart = fixture.GhLogLines().Count;

            AssertSuccess(await fixture.RunReleaseAsync(mode));

            AssertReleaseAssetNames(fixture, tag, fixture.NormalPackagePath, fixture.MetadataPackagePath);
            AssertSourceNotes(fixture, tag, humanBody);
            JsonObject after = fixture.ReadRemoteRelease(tag);
            Assert.AreEqual(humanTitle, after["title"]?.GetValue<string>());
            Assert.AreEqual(true, after["isDraft"]?.GetValue<bool>());
            Assert.AreEqual(preview, after["isPrerelease"]?.GetValue<bool>());
            foreach (string name in new[] { normalName, SourceZipName, metadataName })
            {
                Assert.IsTrue(JsonNode.DeepEquals(FindRemoteAsset(before, name), FindRemoteAsset(after, name)), name);
            }
            Assert.IsTrue(JsonNode.DeepEquals(before, fixture.ReadRemoteRelease(otherTag)));
            string[] commands = fixture.GhLogLines().Skip(logStart).ToArray();
            CollectionAssert.Contains(commands, $"release delete-asset {tag} {surplus} --yes");
            string upload = commands.Single(line => line.StartsWith($"release upload {tag} ", StringComparison.Ordinal));
            StringAssert.Contains(upload, normalName);
            StringAssert.Contains(upload, SourceZipName);
            Assert.IsFalse(upload.Contains(metadataName, StringComparison.Ordinal));
            Assert.IsEmpty(Directory.GetFileSystemEntries(fixture.ReleaseTempRoot));
        });
    }

    /// <summary>
    /// 新規の正式下書きと再同期したプレビューで、取得した本文の案内が先頭からずれていれば失敗し、公開mainを保持する。
    /// ghへ本文を渡したことだけを根拠に成功を返す誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DraftChecksRemoteNotesAfterCreatingOrRepairingSourceParagraph(bool resumePreview)
    {
        await RunCaseAsync(true, RepositoryStart.Clean, async fixture =>
        {
            string tag = resumePreview ? Tag + "-preview.7" : Tag;
            string[] arguments = resumePreview
                ? ["-CreatePrereleaseDraft", "-PreviewSuffix", "preview.7"]
                : ["-CreateDraft"];
            if (resumePreview)
            {
                await fixture.CheckoutDevelopmentBranchAsync();
                AssertSuccess(await fixture.RunReleaseAsync(arguments));
                fixture.ModifyRemoteRelease(tag, release => release["body"] = "Manually edited notes.");
            }
            string remoteMainBefore = await fixture.RemoteMainCommitAsync();
            fixture.PrependRemoteDraftText = true;

            ProcessResult result = await fixture.RunReleaseAsync(arguments);

            AssertFailure(result);
            StringAssert.Contains(result.CombinedOutput, SourceAssetUrl(tag));
            Assert.AreEqual(remoteMainBefore, await fixture.RemoteMainCommitAsync());
            Assert.AreEqual(true, fixture.ReadRemoteRelease(tag)["isDraft"]?.GetValue<bool>());
            Assert.IsEmpty(Directory.GetFileSystemEntries(fixture.ReleaseTempRoot));
        });
    }

    /// <summary>失敗した公開操作が残していないことを後から確かめる、操作前の状態の確認を捕捉します。</summary>
    /// <remarks>
    /// 戻り値の検査は、失敗、HEAD・remote main・update.json・docs/index.htmlの不変、正式タグとpreview tagの不在(ローカルとremote)、
    /// ghのRelease操作が0件であることを確認します。
    /// </remarks>
    private static async Task<Func<ProcessResult, Task>> CaptureUnchangedStateAsync(ReleaseFixture fixture)
    {
        string head = await fixture.HeadCommitAsync();
        string remoteMain = await fixture.RemoteMainCommitAsync();
        byte[] manifest = File.ReadAllBytes(fixture.UpdateManifestPath);
        byte[] docs = File.ReadAllBytes(Path.Combine(fixture.Root, "docs", "index.html"));
        return async result =>
        {
            AssertFailure(result);
            await fixture.AssertRefsAfterRejectionAsync(head, remoteMain, result.CombinedOutput);
            CollectionAssert.AreEqual(manifest, File.ReadAllBytes(fixture.UpdateManifestPath));
            CollectionAssert.AreEqual(docs, File.ReadAllBytes(Path.Combine(fixture.Root, "docs", "index.html")));
            Assert.AreEqual(0, fixture.GhLogLines().Count(line => line.StartsWith("release ", StringComparison.Ordinal)), result.CombinedOutput);
        };
    }

    /// <summary>
    /// 先頭の案内が空行で手書き本文と区切られる場合と段落末尾で本文が終わる場合に、公開状態・remote mainのHEAD一致と編集引数を確認し、本文や題名を再指定する誤りを検出する。
    /// </summary>
    /// <remarks>一時領域の実git履歴とremoteを実スクリプトへ渡す。gh/文書生成は局所fixtureに差し替える。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PublishDraftPublishesReleaseUpdatesRemoteMainAndUsesOnlyDraftEditArgument(bool paragraphOnly)
    {
        await RunCaseAsync(true, RepositoryStart.PreparedDraft, async fixture =>
        {
            string releaseHead = await fixture.HeadCommitAsync();
            string remoteMainBefore = await fixture.RemoteMainCommitAsync();

            const string humanTitle = "Title as approved for publication";
            string humanBody = paragraphOnly
                ? SourceParagraph(Tag)
                : $"{SourceParagraph(Tag)}\n\nBody as approved for publication<br>";
            fixture.ModifyRemoteRelease(Tag, release =>
            {
                release["title"] = humanTitle;
                release["body"] = humanBody;
            });
            int publishLogStart = fixture.GhLogLines().Count;
            ProcessResult result = await fixture.RunReleaseAsync("-PublishDraft");

            AssertSuccess(result);
            string remoteMainAfter = await fixture.RemoteMainCommitAsync();
            Assert.AreNotEqual(remoteMainBefore, remoteMainAfter);
            Assert.AreEqual(releaseHead, remoteMainAfter);
            JsonObject published = fixture.ReadRemoteRelease(Tag);
            Assert.AreEqual(false, published["isDraft"]?.GetValue<bool>());
            Assert.AreEqual(humanTitle, published["title"]?.GetValue<string>());
            Assert.AreEqual(humanBody, published["body"]?.GetValue<string>());
            string[] releaseEdits = fixture.GhLogLines().Skip(publishLogStart)
                .Where(line => line.StartsWith("release edit ", StringComparison.Ordinal))
                .ToArray();
            CollectionAssert.AreEqual(new[] { $"release edit {Tag} --draft=false" }, releaseEdits);
            Assert.IsFalse(releaseEdits[0].Contains("--notes-file", StringComparison.Ordinal));
            Assert.IsFalse(releaseEdits[0].Contains("--notes", StringComparison.Ordinal));
            Assert.IsFalse(releaseEdits[0].Contains("--title", StringComparison.Ordinal));
        });
    }

    /// <summary>
    /// 本文先頭の案内が欠落、別タグ・資産、または後続本文と同じ段落なら公開とmain送信を止める。
    /// 既公開の再実行を含め、後方の正しい案内で検査を通過する誤りや手書き本文の書き換えを検出する。
    /// </summary>
    [TestMethod]
    [DataRow("missing")]
    [DataRow("another-tag")]
    [DataRow("another-asset")]
    [DataRow("no-blank-line")]
    [DataRow("already-published")]
    public async Task PublishDraftRejectsInvalidSourceParagraphWithoutEditingOrPushingMain(string mismatch)
    {
        await RunCaseAsync(true, RepositoryStart.PreparedDraft, async fixture =>
        {
            string remoteMainBefore = await fixture.RemoteMainCommitAsync();
            fixture.ModifyRemoteRelease(Tag, release =>
            {
                release["body"] = mismatch switch
                {
                    "missing" => "Hand-edited notes without a source link.",
                    "another-tag" => $"{SourceParagraph(Tag + "-preview.1")}\n\n{SourceParagraph(Tag)}",
                    "another-asset" => $"{SourceParagraph(Tag).Replace(SourceZipName, "app.zip", StringComparison.Ordinal)}\n\n{SourceParagraph(Tag)}",
                    "no-blank-line" => $"{SourceParagraph(Tag)}\r\nHand-edited notes.",
                    "already-published" => $"Hand-edited notes.\n\n{SourceParagraph(Tag)}",
                    _ => throw new ArgumentOutOfRangeException(nameof(mismatch))
                };
                if (mismatch == "already-published") { release["isDraft"] = false; }
            });
            JsonObject releaseBefore = fixture.ReadRemoteRelease(Tag);
            int logStart = fixture.GhLogLines().Count;

            ProcessResult result = await fixture.RunReleaseAsync("-PublishDraft");

            AssertFailure(result);
            StringAssert.Contains(result.CombinedOutput, SourceAssetUrl(Tag));
            Assert.AreEqual(remoteMainBefore, await fixture.RemoteMainCommitAsync());
            Assert.IsTrue(JsonNode.DeepEquals(releaseBefore, fixture.ReadRemoteRelease(Tag)));
            Assert.IsFalse(fixture.GhLogLines().Skip(logStart)
                .Any(line => line.StartsWith("release edit ", StringComparison.Ordinal)));
        });
    }

    /// <summary>
    /// tag・HEAD・ZIPの内容・manifest・remote資産が一致しない各入力で公開とmain更新を止め、未確認資産を正式配信へ進める誤りを検出する。
    /// </summary>
    /// <remarks>一時領域の実git履歴とremoteを実スクリプトで操作する。gh/文書生成だけを局所fixtureへ差し替え、外部公開せずtag・commit・配信順の保証を保つ。</remarks>
    [TestMethod]
    [DataRow("head")]
    [DataRow("remote-tag")]
    [DataRow("zip")]
    [DataRow("asset-size")]
    [DataRow("asset-set")]
    [DataRow("asset-duplicate")]
    [DataRow("asset-digest-missing")]
    [DataRow("asset-digest-mismatch")]
    public async Task PublishDraftRejectsTagHeadZipManifestOrRemoteAssetMismatchWithoutPushingMain(string mismatch)
    {
        await RunCaseAsync(true, RepositoryStart.PreparedDraft, async fixture =>
        {
            string remoteMainBefore = await fixture.RemoteMainCommitAsync();

            switch (mismatch)
            {
                case "head":
                    // 生成元との差が除外対象(tests/配下)だけなので生成元の検査は通り、タグとHEADの不一致で止まる。
                    await fixture.AddCommitAsync("tests/after-release.txt", "head moved");
                    break;
                case "remote-tag":
                    await fixture.SetRemoteTagCommitAsync(fixture.InitialHead);
                    break;
                case "zip":
                    long packageLength = new FileInfo(fixture.NormalPackagePath).Length;
                    string[] packageEntries = fixture.ZipEntryNames(fixture.NormalPackagePath);
                    string packageHash = Convert.ToHexString(
                        SHA256.HashData(File.ReadAllBytes(fixture.NormalPackagePath)));
                    fixture.RewriteNormalPackageContent();
                    // 内容が整合した新しい目録でも追跡中のmanifestと異なれば公開できないことを分けて確認します。
                    fixture.WriteCatalog(fixture.InitialHead);
                    Assert.AreEqual(packageLength, new FileInfo(fixture.NormalPackagePath).Length);
                    CollectionAssert.AreEqual(packageEntries, fixture.ZipEntryNames(fixture.NormalPackagePath));
                    Assert.AreNotEqual(
                        packageHash,
                        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fixture.NormalPackagePath))));
                    break;
                case "asset-size":
                    fixture.ModifyRemoteAsset(Tag, SourceZipName,
                        asset => asset["size"] = (asset["size"]?.GetValue<long>() ?? throw new InvalidDataException("size")) + 1);
                    break;
                case "asset-set":
                    fixture.ModifyRemoteRelease(Tag, release => release["assets"] = new JsonArray());
                    break;
                case "asset-duplicate":
                    fixture.ModifyRemoteRelease(Tag, release =>
                    {
                        JsonArray assets = GetRemoteAssets(release);
                        assets[0] = FindRemoteAsset(release, SourceZipName).DeepClone();
                    });
                    break;
                case "asset-digest-missing":
                    fixture.ModifyRemoteAsset(Tag, SourceZipName, asset => asset.Remove("digest"));
                    break;
                case "asset-digest-mismatch":
                    fixture.ModifyRemoteAsset(Tag, SourceZipName, asset => asset["digest"] = "sha256:" + new string('0', 64));
                    break;
                default:
                    Assert.Fail("Unknown mismatch: " + mismatch);
                    break;
            }

            ProcessResult result = await fixture.RunReleaseAsync("-PublishDraft");

            Assert.AreNotEqual(0, result.ExitCode, result.CombinedOutput);
            Assert.AreEqual(remoteMainBefore, await fixture.RemoteMainCommitAsync(), result.CombinedOutput);
            Assert.IsFalse(fixture.GhLogLines().Any(line => line.Contains("--draft=false", StringComparison.Ordinal)));
        });
    }

    /// <summary>
    /// 公開操作が成功を返しても資産の改変、下書き状態の継続、手書き段落の挿入による先頭の案内のずれを検出してmainの送信を止める。
    /// </summary>
    [TestMethod]
    [DataRow("digest")]
    [DataRow("still-draft")]
    [DataRow("source-paragraph")]
    public async Task PublishDraftChecksAssetsStateAndSourceParagraphAgainBeforePushingMain(string publicationResult)
    {
        await RunCaseAsync(true, RepositoryStart.PreparedDraft, async fixture =>
        {
            string remoteMainBefore = await fixture.RemoteMainCommitAsync();
            fixture.PublicationResultOverride = publicationResult;

            ProcessResult result = await fixture.RunReleaseAsync("-PublishDraft");

            AssertFailure(result);
            Assert.AreEqual(remoteMainBefore, await fixture.RemoteMainCommitAsync());
            Assert.IsTrue(fixture.GhLogLines().Any(line => line == $"release edit {Tag} --draft=false"));
            if (publicationResult == "source-paragraph")
            {
                StringAssert.Contains(result.CombinedOutput, SourceAssetUrl(Tag));
                Assert.AreEqual(false, fixture.ReadRemoteRelease(Tag)["isDraft"]?.GetValue<bool>());
            }
            Assert.IsEmpty(Directory.GetFileSystemEntries(fixture.ReleaseTempRoot));
        });
    }

    /// <summary>
    /// remote mainが独立に進んだ入力では資産公開前に拒否し、非祖先の履歴へ正式releaseを押し込む誤りを検出する。
    /// </summary>
    /// <remarks>一時領域の実git履歴とremoteを実スクリプトで操作する。gh/文書生成だけを局所fixtureへ差し替え、外部公開せずtag・commit・配信順の保証を保つ。</remarks>
    [TestMethod]
    public async Task PublishDraftRejectsNonAncestorRemoteMainBeforePublishingAssets()
    {
        await RunCaseAsync(false, RepositoryStart.Clean, async fixture =>
        {
            AssertSuccess(await fixture.RunReleaseAsync("-CreateDraft"));
            string remoteMainBefore = await fixture.RemoteMainCommitAsync();
            await fixture.AdvanceRemoteMainOnIndependentCloneAsync();
            string advancedRemoteMain = await fixture.RemoteMainCommitAsync();

            ProcessResult result = await fixture.RunReleaseAsync("-PublishDraft");

            AssertFailure(result);
            string remoteMainAfter = await fixture.RemoteMainCommitAsync();
            Assert.AreNotEqual(remoteMainBefore, remoteMainAfter);
            Assert.AreEqual(advancedRemoteMain, remoteMainAfter);
            Assert.IsFalse(fixture.GhLogLines().Any(line => line.Contains("--draft=false", StringComparison.Ordinal)));
        });
    }

    /// <summary>
    /// version.txtと目録のCurrentWithMetadataがなくても通常版だけで下書きを作成でき、update.jsonが存在し、正式タグがHEADを指すことを確認する。
    /// 資産公開が失敗したときremote mainを保持し、配信に失敗した版だけを正式履歴へ進める誤りを検出する。
    /// </summary>
    /// <remarks>一時領域の実git履歴とremoteを実スクリプトで操作する。gh/文書生成だけを局所fixtureへ差し替え、外部公開せずtag・commit・配信順の保証を保つ。</remarks>
    [TestMethod]
    public async Task PublishDraftDoesNotPushMainWhenReleasePublicationFails()
    {
        await RunCaseAsync(false, RepositoryStart.Clean, async fixture =>
        {
            ProcessResult created = await fixture.RunReleaseAsync("-CreateDraft");
            AssertSuccess(created);
            Assert.IsTrue(File.Exists(fixture.UpdateManifestPath), created.CombinedOutput);
            Assert.AreEqual(await fixture.HeadCommitAsync(), await fixture.LocalTagCommitAsync(Tag));

            string remoteMainBefore = await fixture.RemoteMainCommitAsync();
            fixture.FailReleasePublication = true;

            ProcessResult result = await fixture.RunReleaseAsync("-PublishDraft");

            Assert.AreNotEqual(0, result.ExitCode, result.CombinedOutput);
            Assert.AreEqual(remoteMainBefore, await fixture.RemoteMainCommitAsync());
        });
    }

    /// <summary>
    /// 下書き作成直後に既存のversion.txtの内容を確認し、旧版向けの固定値を新版の値で上書きする誤りを検出する。
    /// 既に公開済みの同一releaseを再実行してmainを収束させ、公開操作を重複させたり完了済み状態を拒否したりする誤りを検出する。
    /// </summary>
    /// <remarks>一時領域の実git履歴とremoteを実スクリプトで操作する。gh/文書生成だけを局所fixtureへ差し替え、外部公開せずtag・commit・配信順の保証を保つ。</remarks>
    [TestMethod]
    public async Task PublishDraftAllowsRerunAfterReleaseIsAlreadyPublished()
    {
        await RunCaseAsync(false, RepositoryStart.WithCompatibilityFile, async fixture =>
        {
            string compatibilityPath = Path.Combine(fixture.Root, "version.txt");
            string compatibilityBefore = File.ReadAllText(compatibilityPath);
            AssertSuccess(await fixture.RunReleaseAsync("-CreateDraft"));
            Assert.AreEqual(compatibilityBefore, File.ReadAllText(compatibilityPath));
            AssertReleaseAssetNames(fixture, Tag, fixture.NormalPackagePath);
            using (var manifest = JsonDocument.Parse(File.ReadAllText(fixture.UpdateManifestPath)))
            {
                JsonElement assets = manifest.RootElement.GetProperty("assets");
                Assert.AreEqual(1, assets.GetArrayLength());
                AssertManifestAsset(assets[0], fixture.NormalPackagePath, "app", false);
            }

            AssertSuccess(await fixture.RunReleaseAsync("-PublishDraft"));
            int publishCallsBefore = fixture.GhLogLines().Count(line => line.Contains("--draft=false", StringComparison.Ordinal));

            ProcessResult result = await fixture.RunReleaseAsync("-PublishDraft");

            AssertSuccess(result);
            Assert.AreEqual(publishCallsBefore, fixture.GhLogLines().Count(line => line.Contains("--draft=false", StringComparison.Ordinal)));
            Assert.AreEqual(await fixture.HeadCommitAsync(), await fixture.RemoteMainCommitAsync());
        });
    }

    /// <summary>
    /// dev HEADからpreview draftを作成してtagを接続し、本文先頭の案内と元ノートを確認する。正式manifest・互換version・mainの内容をpreview版で変更する誤りを検出する。
    /// </summary>
    /// <remarks>一時領域の実git履歴とremoteを実スクリプトで操作する。gh/文書生成だけを局所fixtureへ差し替え、外部公開せずtag・commit・配信順の保証を保つ。</remarks>
    [TestMethod]
    public async Task PreviewDraftTagsDevHeadAndLeavesTrackedReleaseFilesAndMainUnchanged()
    {
        await RunCaseAsync(true, RepositoryStart.WithCompatibilityFile, async fixture =>
        {
            await fixture.CheckoutDevelopmentBranchAsync();
            string headBefore = await fixture.HeadCommitAsync();
            string mainBefore = await fixture.RemoteMainCommitAsync();
            byte[] manifestBefore = File.ReadAllBytes(fixture.UpdateManifestPath);
            byte[] compatibilityBefore = File.ReadAllBytes(Path.Combine(fixture.Root, "version.txt"));

            ProcessResult result = await fixture.RunReleaseAsync("-CreatePrereleaseDraft", "-PreviewSuffix", "preview.7");

            AssertSuccess(result);
            string previewTag = Tag + "-preview.7";
            AssertReleaseAssetNames(fixture, previewTag, fixture.NormalPackagePath, fixture.MetadataPackagePath);
            AssertSourceNotes(fixture, previewTag, fixture.ReadOriginalNotes());
            Assert.AreEqual(headBefore, await fixture.LocalTagCommitAsync(previewTag));
            Assert.AreEqual(headBefore, await fixture.RemoteTagCommitAsync(previewTag));
            Assert.AreEqual(headBefore, await fixture.HeadCommitAsync());
            Assert.AreEqual(mainBefore, await fixture.RemoteMainCommitAsync());
            CollectionAssert.AreEqual(manifestBefore, File.ReadAllBytes(fixture.UpdateManifestPath));
            CollectionAssert.AreEqual(compatibilityBefore, File.ReadAllBytes(Path.Combine(fixture.Root, "version.txt")));
            Assert.IsTrue(fixture.GhLogLines().Any(line => line.Contains("--prerelease", StringComparison.Ordinal) &&
                                                            line.Contains("--draft", StringComparison.Ordinal)));
        });
    }

    /// <summary>
    /// 同名preview tagが別HEADを指す場合は既存tagを保持して拒否し、過去のpreviewの識別先を上書きする誤りを検出する。
    /// </summary>
    /// <remarks>一時領域の実git履歴とremoteを実スクリプトで操作する。gh/文書生成だけを局所fixtureへ差し替え、外部公開せずtag・commit・配信順の保証を保つ。</remarks>
    [TestMethod]
    public async Task PreviewDraftRejectsExistingPreviewTagAtAnotherHead()
    {
        await RunCaseAsync(false, RepositoryStart.WithCompatibilityFile, async fixture =>
        {
            await fixture.CheckoutDevelopmentBranchAsync();
            string previewTag = Tag + "-preview.1";
            await fixture.CreateLocalTagAsync(previewTag, fixture.InitialHead);
            await fixture.AddCommitAsync("dev-change.txt", "new dev head");
            await fixture.WriteCatalogForHeadAsync();

            ProcessResult result = await fixture.RunReleaseAsync("-CreatePrereleaseDraft");

            Assert.AreNotEqual(0, result.ExitCode, result.CombinedOutput);
            Assert.AreEqual(fixture.InitialHead, await fixture.LocalTagCommitAsync(previewTag));
            Assert.IsFalse(fixture.GhLogLines().Any(line => line.Contains("release create", StringComparison.Ordinal)));
        });
    }

    private static void AssertSourceZip(ReleaseFixture fixture, string candidateCommit)
    {
        using ZipArchive zip = ZipFile.OpenRead(fixture.CapturedSourceZipPath);
        Assert.AreEqual(candidateCommit, zip.Comment);
        CollectionAssert.AreEquivalent(SourceFilePaths, zip.Entries
            .Where(entry => entry.Name.Length != 0).Select(entry => entry.FullName).ToArray());
        foreach (string path in SourceFilePaths)
        {
            ZipArchiveEntry entry = zip.GetEntry(path) ?? throw new InvalidDataException(path);
            Assert.AreEqual(new DateTime(2003, 2, 4, 6, 8, 10), entry.LastWriteTime.DateTime, path);
            using Stream content = entry.Open();
            if (path == SourceTarPath)
            {
                Assert.AreEqual(OriginalTarSha256, Convert.ToHexString(SHA256.HashData(content)), path);
                Assert.AreEqual(entry.Length, entry.CompressedLength, path);
            }
            else
            {
                using var bytes = new MemoryStream();
                content.CopyTo(bytes);
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(fixture.Root, path)), bytes.ToArray(), path);
            }
        }
        Assert.IsEmpty(Directory.GetFileSystemEntries(fixture.ReleaseTempRoot));
    }

    private static void AssertSourceNotes(ReleaseFixture fixture, string tag, string originalBody)
    {
        string body = fixture.ReadRemoteRelease(tag)["body"]?.GetValue<string>() ?? throw new InvalidDataException("body");
        string paragraph = SourceParagraph(tag);
        StringAssert.StartsWith(body, paragraph);
        StringAssert.EndsWith(body, originalBody);
        string separator = body[paragraph.Length..^originalBody.Length];
        Assert.IsTrue(separator is "\n\n" or "\r\n\r\n" or "\n\r\n" or "\r\n\n" ||
            (originalBody.Length == 0 && separator is "" or "\n" or "\r\n"), body);
    }

    private static string SourceParagraph(string tag) => $"[FFmpeg 9.1 対応ソース (LGPL-2.1-or-later)]({SourceAssetUrl(tag)})";

    private static string SourceAssetUrl(string tag)
    {
        return $"https://github.com/Neeted/bemusicseeker-unofficial-fork/releases/download/{tag}/{SourceZipName}";
    }

    private static JsonArray GetRemoteAssets(JsonObject release)
    {
        return release["assets"] as JsonArray ?? throw new InvalidDataException("assets");
    }

    private static JsonObject FindRemoteAsset(JsonObject release, string name)
    {
        return GetRemoteAssets(release).OfType<JsonObject>().Single(asset => asset["name"]?.GetValue<string>() == name);
    }

    private static void AssertReleaseAssetNames(ReleaseFixture fixture, string tag, params string[] appPaths)
    {
        string[] names = appPaths.Select(path => Path.GetFileName(path)).Append(SourceZipName).ToArray();
        CollectionAssert.AreEquivalent(names, fixture.RemoteAssetNames(tag));
    }

    private static void AssertManifestAsset(JsonElement asset, string packagePath, string kind, bool includesMetadata)
    {
        FileInfo package = new(packagePath);
        Assert.AreEqual(kind, asset.GetProperty("kind").GetString());
        Assert.AreEqual(package.Name, asset.GetProperty("fileName").GetString());
        Assert.AreEqual($"https://github.com/Neeted/bemusicseeker-unofficial-fork/releases/download/{Tag}/{package.Name}",
            asset.GetProperty("url").GetString());
        Assert.AreEqual(package.Length, asset.GetProperty("sizeBytes").GetInt64());
        Assert.AreEqual(includesMetadata, asset.GetProperty("includesChartInfoMetadata").GetBoolean());
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(packagePath))).ToLowerInvariant();
        Assert.AreEqual(hash, asset.GetProperty("sha256").GetString());
    }

    private static void AssertSuccess(ProcessResult result)
    {
        Assert.AreEqual(0, result.ExitCode, result.CombinedOutput);
    }

    private static void AssertFailure(ProcessResult result)
    {
        Assert.AreNotEqual(0, result.ExitCode, "PowerShell unexpectedly succeeded: " + result.CombinedOutput);
    }

    private enum RepositoryStart { Clean, WithCompatibilityFile, PreparedDraft }

    // 同じ開始状態は一度だけ実Gitと実スクリプトで作り、並列ケースは読み取り専用の複製元として使う。
    // 作成の失敗・期限は個々のケースの取消と分け、失敗したTaskも全利用ケースに伝える。
    private static readonly Dictionary<RepositoryStart, Lazy<Task<ReleaseFixture>>> Templates =
        Enum.GetValues<RepositoryStart>().ToDictionary(start => start,
            start => new Lazy<Task<ReleaseFixture>>(() => Task.Run(() => CreateTemplateAsync(start))));

    private static async Task<ReleaseFixture> CreateTemplateAsync(RepositoryStart start)
    {
        var deadline = ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(120));
        var failureCleanup = new Lazy<ProcessDeadline>(() => ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(5)));
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var template = new ReleaseFixture(workspace, deadline, failureCleanup, CancellationToken.None);
        Exception? primary = null;
        Exception? cleanup = null;
        try
        {
            await template.InitializeTemplateAsync(start);
            return template;
        }
        catch (Exception failure)
        {
            primary = failure;
            _ = failureCleanup.Value;
        }
        try { template.CleanupWorkspace(failureCleanup.Value); }
        catch (Exception failure) { cleanup = failure; }
        ThrowFailures(primary, cleanup);
        throw new InvalidOperationException("到達しない経路です。");
    }

    /// <summary>
    /// テンプレート領域を回収します。ケースは並列に複製元として読むため、全ケースの終端後を保証できるクラス終端で一度だけ回収します。
    /// </summary>
    /// <remarks>作成に失敗したテンプレートは作成側が回収または証跡保持を済ませているため、ここでは対象にしません。</remarks>
    [ClassCleanup]
    public static async Task CleanupTemplatesAsync()
    {
        var deadline = ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(30));
        var failures = new List<Exception>();
        foreach (Lazy<Task<ReleaseFixture>> lazy in Templates.Values)
        {
            if (!lazy.IsValueCreated) { continue; }
            ReleaseFixture template;
            try { template = await lazy.Value; }
            catch { continue; }
            try { template.CleanupWorkspace(deadline); }
            catch (Exception failure) { failures.Add(failure); }
        }
        if (failures.Count == 1) { ExceptionDispatchInfo.Capture(failures[0]).Throw(); }
        if (failures.Count > 1) { throw new AggregateException(failures); }
    }

    private async Task RunCaseAsync(bool includeMetadata, RepositoryStart start, Func<ReleaseFixture, Task> action)
    {
        var deadline = ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(360));
        var failureCleanup = new Lazy<ProcessDeadline>(() => ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(5)));
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new ReleaseFixture(workspace, deadline, failureCleanup, TestContext.CancellationToken);
        Exception? primary = null;
        Exception? cleanup = null;
        try
        {
            ReleaseFixture template = await Templates[start].Value.WaitAsync(TestContext.CancellationToken);
            fixture.Initialize(includeMetadata, template, start);
            await action(fixture);
        }
        catch (Exception failure)
        {
            primary = failure;
            _ = failureCleanup.Value;
        }
        try
        {
            fixture.CleanupWorkspace(primary is null ? deadline : failureCleanup.Value);
        }
        catch (Exception failure) { cleanup = failure; }
        ThrowFailures(primary, cleanup);
    }

    private static void ThrowFailures(Exception? primary, Exception? cleanup)
    {
        if (primary is not null)
        {
            if (cleanup is not null)
            {
                // 元の例外とstackを維持し、プロセス回収と媒体回収の失敗も別途残します。
                const string key = "ReleaseFixture.CleanupFailure";
                primary.Data[key] = primary.Data[key] is Exception previous
                    ? new AggregateException(previous, cleanup)
                    : cleanup;
            }
            ExceptionDispatchInfo.Capture(primary).Throw();
        }
        if (cleanup is not null) { ExceptionDispatchInfo.Capture(cleanup).Throw(); }
    }

    private sealed class ReleaseFixture
    {
        private static readonly string[] RequiredPackageEntries =
        [
            "BeMusicSeeker.exe",
            "BeMusicSeeker.dll.config",
            "test.mp3",
            "libs/x64/7z.dll",
            "native/Everything3_x64.dll",
            "native/EverythingBridge_x64.dll",
            "libs/x64/bass.dll",
            "libs/x64/bassasio.dll",
            "libs/x64/bassenc.dll",
            "libs/x64/bassmix.dll",
            "libs/x64/basswasapi.dll",
            "libs/x64/bass_fx.dll",
            "libs/x64/bms_vorbis.dll",
            "libs/x64/bms_video.dll",
            "libs/x64/avcodec-63.dll",
            "libs/x64/avformat-63.dll",
            "libs/x64/avutil-61.dll",
            "libs/x64/swscale-10.dll",
            "lang/en-US.json",
            "lang/fr-FR.json",
            "lang/ja-JP.json",
            "lang/ko-KR.json",
            "lang/zh-CN.json",
            "lang/zh-TW.json",
            "D3DCompiler_47_cor3.dll",
            "e_sqlite3.dll",
            "PenImc_cor3.dll",
            "PresentationNative_cor3.dll",
            "vcruntime140_cor3.dll",
            "wpfgfx_cor3.dll",
            "BeMusicSeeker.Updater.exe",
            "ThirdPartyNotices.txt",
            "ThirdPartyNotices.ja.txt",
            "third_party/licenses/03-LGPL-2.1.txt",
            "third_party/licenses/26-MinGW-w64-runtime.txt",
            "update-managed-files.txt"
        ];

        private readonly TestWorkspace workspace;
        private readonly ProcessDeadline deadline;
        private readonly Lazy<ProcessDeadline> failureCleanup;
        private readonly CancellationToken cancellationToken;
        private Dictionary<string, string?> environment = new(StringComparer.OrdinalIgnoreCase);
        private string gitPath = string.Empty;
        private string pwshPath = string.Empty;
        private bool preserveArtifacts;

        public ReleaseFixture(TestWorkspace workspace, ProcessDeadline deadline,
            Lazy<ProcessDeadline> failureCleanup, CancellationToken cancellationToken)
        {
            this.workspace = workspace;
            this.deadline = deadline;
            this.failureCleanup = failureCleanup;
            this.cancellationToken = cancellationToken;
            Root = workspace.GetPath("repo");
            DistRoot = workspace.GetPath("candidate");
            NormalPackagePath = Path.Combine(DistRoot, $"bemusicseeker-unofficial-fork-v{Version}.zip");
            MetadataPackagePath = Path.Combine(DistRoot, $"bemusicseeker-unofficial-fork-v{Version}-with-metadata.zip");
            ScriptPath = Path.Combine(Root, "scripts", "release.ps1");
            UpdateManifestPath = Path.Combine(Root, "update.json");
            RemotePath = workspace.GetPath("remote.git");
            FakeBinRoot = workspace.GetPath("fakebin");
            GhReleaseRoot = workspace.GetPath("gh-releases");
            ReleaseTempRoot = workspace.GetPath("release-temp");
            CapturedSourceZipPath = workspace.GetPath(SourceZipName);
            GhLogPath = workspace.GetPath("gh.log");
            InitialHead = string.Empty;
        }

        public string Root { get; }

        public string DistRoot { get; }

        public string CatalogPath => Path.Combine(DistRoot, "catalog.json");

        public string NormalPackagePath { get; }

        public string MetadataPackagePath { get; }

        public string ScriptPath { get; }

        public string UpdateManifestPath { get; }

        public string RemotePath { get; }

        public string FakeBinRoot { get; }

        public string GhReleaseRoot { get; }

        public string ReleaseTempRoot { get; }

        public string CapturedSourceZipPath { get; }

        public bool CaptureSourceZip { get; set; }

        public string? PublicationResultOverride { get; set; }

        public bool PrependRemoteDraftText { get; set; }

        public string GhLogPath { get; }

        public string InitialHead { get; private set; }

        public bool FailReleasePublication { get; set; }

        /// <summary>候補とGitの初期状態を作り、公開から始めるケース用には実スクリプトで下書きまで作ります。</summary>
        public async Task InitializeTemplateAsync(RepositoryStart start)
        {
            gitPath = ResolveExecutable("git.exe");
            pwshPath = ResolveExecutable("pwsh.exe");
            CreateTrackedFiles(includeCompatibilityFile: start != RepositoryStart.Clean);
            Directory.CreateDirectory(FakeBinRoot);
            File.WriteAllText(Path.Combine(FakeBinRoot, "gh.ps1"), FakeGhScript, Encoding.UTF8);
            File.WriteAllText(Path.Combine(FakeBinRoot, "uv.cmd"), FakeUvScript, Encoding.ASCII);
            Directory.CreateDirectory(DistRoot);
            CreateZip(NormalPackagePath, includeMetadata: false);
            CreateZip(MetadataPackagePath, includeMetadata: true);
            environment = CreateEnvironment();
            await InitializeGitAsync();
            if (start == RepositoryStart.PreparedDraft)
            {
                WriteCatalog(InitialHead);
                AssertSuccess(await RunReleaseAsync("-CreateDraft"));
            }
        }

        /// <summary>Git履歴・候補・模擬GHを専有領域へ複製し、目録はこのケースのZIPの絶対パスで作ります。</summary>
        public void Initialize(bool includeMetadata, ReleaseFixture template, RepositoryStart start)
        {
            gitPath = template.gitPath;
            pwshPath = template.pwshPath;
            CopyDirectory(template.Root, Root);
            CopyDirectory(template.RemotePath, RemotePath);
            CopyDirectory(template.FakeBinRoot, FakeBinRoot);
            RequireTime(deadline);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(DistRoot);
            File.Copy(template.NormalPackagePath, NormalPackagePath);
            if (includeMetadata) { File.Copy(template.MetadataPackagePath, MetadataPackagePath); }
            InitialHead = template.InitialHead;
            if (start == RepositoryStart.PreparedDraft)
            {
                // 下書き作成後の目録を引き継ぎ、内容の不整合は公開時にも観測できるようにする。
                File.Copy(template.CatalogPath, CatalogPath);
                ModifyCatalog(catalog =>
                {
                    void RelocatePackage(string key, string source, string destination)
                    {
                        JsonNode asset = catalog[key] ?? throw new InvalidDataException($"下書きの目録に {key} がありません。");
                        Assert.AreEqual(source, asset["packagePath"]?.GetValue<string>());
                        asset["packagePath"] = destination;
                    }
                    RelocatePackage("Current", template.NormalPackagePath, NormalPackagePath);
                    RelocatePackage("CurrentWithMetadata", template.MetadataPackagePath, MetadataPackagePath);
                });
                CopyDirectory(template.GhReleaseRoot, GhReleaseRoot);
                File.Copy(template.GhLogPath, GhLogPath);
            }
            else
            {
                WriteCatalog(InitialHead);
            }
            environment = CreateEnvironment();
        }

        public Task AddCommitAsync(string relativePath, string content) => AddFilesCommitAsync((relativePath, content));

        /// <summary>指定したファイルを必要なディレクトリごと書き、一つのコミットにまとめます。</summary>
        public async Task AddFilesCommitAsync(params (string RelativePath, string Content)[] files)
        {
            foreach ((string relativePath, string content) in files)
            {
                string path = Path.Combine(Root, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException(relativePath));
                File.WriteAllText(path, content, Encoding.UTF8);
            }
            await RunGitAsync(new[] { "add", "--" }.Concat(files.Select(file => file.RelativePath)).ToArray());
            await RunGitAsync("commit", "-m", "source change");
        }

        /// <summary>追跡中のファイルを移動して一つのコミットにします。</summary>
        public async Task RenameCommitAsync(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Root, to)) ?? throw new InvalidOperationException(to));
            await RunGitAsync("mv", from, to);
            await RunGitAsync("commit", "-m", "move file");
        }

        /// <summary>現在のHEADと同じツリーを持ち、HEADの祖先ではない親なしのコミットを作り、そのIDを返します。</summary>
        public async Task<string> CreateSameTreeRootCommitAsync()
        {
            ProcessResult result = await RunProcessAsync(gitPath, ["commit-tree", "HEAD^{tree}", "-m", "same tree"], Root,
                new Dictionary<string, string?> { ["GIT_COMMITTER_DATE"] = "2003-02-04T06:08:10Z" });
            AssertSuccess(result);
            return result.StandardOutput.Trim();
        }

        public async Task SeedExistingManifestAsync(string version, string releaseTag, string publishedAt)
        {
            string manifest = JsonSerializer.Serialize(new { version, releaseTag, publishedAt });
            File.WriteAllText(UpdateManifestPath, manifest + Environment.NewLine, Encoding.UTF8);
            await RunGitAsync("commit", "-m", "seed existing update manifest", "--", "update.json");
        }

        public async Task CheckoutDevelopmentBranchAsync()
        {
            await RunGitAsync("checkout", "-b", "dev");
            await RunGitAsync("push", "-u", "origin", "dev");
        }

        public async Task CreateLocalTagAsync(string tag, string commit)
        {
            await RunGitAsync("tag", tag, commit);
        }

        public async Task<string> HeadCommitAsync()
        {
            return await RunGitAsync("rev-parse", "HEAD");
        }

        public async Task<string?> LocalTagCommitAsync(string tag)
        {
            ProcessResult result = await RunProcessAsync(
                gitPath,
                new[] { "rev-parse", "--verify", $"{tag}^{{commit}}" },
                Root,
                null);
            return result.ExitCode == 0 ? result.StandardOutput.Trim() : null;
        }

        public async Task<string?> RemoteTagCommitAsync(string tag)
        {
            // bareのリモートを直接読み、ls-remoteの子プロセス連鎖を避けます。refが指すオブジェクトIDを観測します。
            ProcessResult result = await RunProcessAsync(
                gitPath,
                new[] { "--git-dir", RemotePath, "rev-parse", "--verify", "--quiet", $"refs/tags/{tag}" },
                Root,
                null);
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StandardOutput))
            {
                return null;
            }
            return result.StandardOutput.Trim();
        }

        public async Task<string> RemoteMainCommitAsync()
        {
            return await RunGitAsync("--git-dir", RemotePath, "rev-parse", "--verify", "refs/heads/main");
        }

        /// <summary>拒否後のローカルHEADとremote mainを読み、どちらにも正式・previewタグができていないことを確認します。</summary>
        public async Task AssertRefsAfterRejectionAsync(string head, string remoteMain, string diagnostic)
        {
            string tag = $"refs/tags/{Tag}";
            string previewTag = tag + "-preview.1";
            // show-ref --head はタグが無い場合もHEADを返す。余分なタグを作れば出力行が増える。
            string local = await RunGitAsync("show-ref", "--head", "--", tag, previewTag);
            Assert.AreEqual($"{head} HEAD", local, diagnostic);
            string remote = await RunGitAtAsync(RemotePath, "show-ref", "--", "refs/heads/main", tag, previewTag);
            Assert.AreEqual($"{remoteMain} refs/heads/main", remote, diagnostic);
        }

        public async Task<string[]> DiffNamesAsync(string baseCommit)
        {
            return (await RunGitAsync("diff", "--name-only", $"{baseCommit}..HEAD"))
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(path => path.Replace('\\', '/'))
                .ToArray();
        }

        public async Task SetRemoteTagCommitAsync(string commit)
        {
            await RunGitAtAsync(RemotePath, "update-ref", $"refs/tags/{Tag}", commit);
        }

        public JsonObject ReadRemoteRelease(string tag)
        {
            return JsonNode.Parse(File.ReadAllText(Path.Combine(GhReleaseRoot, tag + ".json"))) as JsonObject
                ?? throw new InvalidDataException($"模擬Releaseがありません: {tag}");
        }

        public void WriteRemoteRelease(string tag, JsonObject release)
        {
            File.WriteAllText(Path.Combine(GhReleaseRoot, tag + ".json"), release.ToJsonString());
        }

        public void ModifyRemoteRelease(string tag, Action<JsonObject> change)
        {
            JsonObject release = ReadRemoteRelease(tag);
            change(release);
            WriteRemoteRelease(tag, release);
        }

        public string ReadOriginalNotes()
        {
            return File.ReadAllText(Path.Combine(Root, "release notes", $"{Tag} リリースノート.md"));
        }

        public void ModifyRemoteAsset(string tag, string name, Action<JsonObject> change)
        {
            ModifyRemoteRelease(tag, release =>
            {
                change(FindRemoteAsset(release, name));
            });
        }

        public string[] RemoteAssetNames(string tag)
        {
            return GetRemoteAssets(ReadRemoteRelease(tag)).OfType<JsonObject>()
                .Select(asset => asset["name"]?.GetValue<string>() ?? throw new InvalidDataException("name")).ToArray();
        }

        public void AddManagedPackageEntry(string entry)
        {
            using ZipArchive archive = ZipFile.Open(NormalPackagePath, ZipArchiveMode.Update);
            using (Stream payload = archive.CreateEntry(entry).Open()) { payload.WriteByte((byte)'x'); }
            ZipArchiveEntry entryManifest = archive.GetEntry("update-managed-files.txt")
                ?? throw new InvalidDataException("update-managed-files.txt");
            using Stream manifest = entryManifest.Open();
            manifest.SetLength(0);
            manifest.Write(Encoding.UTF8.GetBytes(entry + "\n"));
        }

        public async Task RemoveTrackedSourceFileAsync(string path)
        {
            await RunGitAsync("rm", "--", path);
            await RunGitAsync("commit", "-m", "remove corresponding source");
        }

        public async Task AlterSourceTarAsync()
        {
            using (var tar = new FileStream(Path.Combine(Root, SourceTarPath), FileMode.Open, FileAccess.ReadWrite))
            {
                int first = tar.ReadByte();
                tar.Position = 0;
                tar.WriteByte((byte)(first ^ 0xFF));
            }
            await RunGitAsync("add", "--", SourceTarPath);
            await RunGitAsync("commit", "-m", "alter original tar");
        }

        /// <summary>目録を読み、変更してから書き戻します。</summary>
        public void ModifyCatalog(Action<JsonObject> change)
        {
            JsonObject catalog = JsonNode.Parse(File.ReadAllText(CatalogPath))?.AsObject()
                ?? throw new InvalidDataException("catalog がありません。");
            change(catalog);
            File.WriteAllText(CatalogPath, catalog.ToJsonString());
        }

        public void RewriteNormalPackageContent()
        {
            using ZipArchive archive = ZipFile.Open(NormalPackagePath, ZipArchiveMode.Update);
            ZipArchiveEntry entry = archive.GetEntry("test.mp3")
                ?? throw new InvalidOperationException("Fixture ZIP did not contain test.mp3.");
            using Stream stream = entry.Open();
            stream.Position = 0;
            stream.WriteByte((byte)'y');
        }

        public string[] ZipEntryNames(string packagePath)
        {
            using ZipArchive archive = ZipFile.OpenRead(packagePath);
            return archive.Entries.Select(entry => entry.FullName).ToArray();
        }

        public IReadOnlyList<string> GhLogLines()
        {
            return File.Exists(GhLogPath)
                ? File.ReadAllLines(GhLogPath)
                : Array.Empty<string>();
        }

        public Task<ProcessResult> RunReleaseAsync(params string[] arguments)
        {
            var additions = new Dictionary<string, string?>
            {
                ["GH_FAIL_EDIT"] = FailReleasePublication ? "1" : null,
                ["GH_PUBLICATION_OVERRIDE"] = PublicationResultOverride,
                ["GH_PREPEND_DRAFT_TEXT"] = PrependRemoteDraftText ? "1" : null,
                ["GH_CAPTURE_SOURCE"] = CaptureSourceZip ? CapturedSourceZipPath : null
            };
            return RunProcessAsync(pwshPath, new[] { "-NoProfile", "-NonInteractive", "-File", ScriptPath,
                "-DistributionCatalog", CatalogPath }.Concat(arguments), Root, additions);
        }

        public async Task AdvanceRemoteMainOnIndependentCloneAsync()
        {
            string cloneRoot = workspace.GetPath("mutator");
            await RunGitAtAsync(workspace.RootDirectory, "clone", "--branch", "main", RemotePath, cloneRoot);
            File.WriteAllText(Path.Combine(cloneRoot, "remote-only.txt"), "remote main advanced", Encoding.UTF8);
            await RunGitAtAsync(cloneRoot, "add", "--", "remote-only.txt");
            await RunGitAtAsync(cloneRoot, "commit", "-m", "remote main change");
            await RunGitAtAsync(cloneRoot, "push", "origin", "main");
            await RunGitAsync("fetch", "origin", "main");
        }

        public void CleanupWorkspace(ProcessDeadline cleanupDeadline)
        {
            if (preserveArtifacts) { return; }
            try
            {
                RequireTime(cleanupDeadline);
                // Gitが作った専有objectだけを削除可能へ戻し、全プロセス終端後に一度回収します。
                foreach (string objects in new[] { Path.Combine(Root, ".git", "objects"),
                    Path.Combine(RemotePath, "objects"), workspace.GetPath("mutator/.git/objects") })
                {
                    if (!Directory.Exists(objects)) { continue; }
                    foreach (string file in Directory.EnumerateFiles(objects, "*", SearchOption.AllDirectories))
                    {
                        RequireTime(cleanupDeadline);
                        File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
                    }
                }
                RequireTime(cleanupDeadline);
                workspace.Dispose();
                RequireTime(cleanupDeadline);
            }
            catch
            {
                PreserveArtifacts();
                throw;
            }
        }

        private void PreserveArtifacts()
        {
            preserveArtifacts = true;
            workspace.PreserveArtifacts();
        }

        private static void RequireTime(ProcessDeadline deadline)
        {
            if (deadline.Remaining == TimeSpan.Zero) { throw new TimeoutException("Releaseケースの共有期限を超えました。"); }
        }

        /// <summary>最初のコミットへ入る内容だけを作ります。テンプレート作成時に一度だけ呼びます。</summary>
        private void CreateTrackedFiles(bool includeCompatibilityFile)
        {
            Directory.CreateDirectory(Path.Combine(Root, "scripts"));
            Directory.CreateDirectory(Path.Combine(Root, "BeMusicSeeker", "Properties"));
            Directory.CreateDirectory(Path.Combine(Root, "release notes"));
            Directory.CreateDirectory(Path.Combine(Root, "docs"));

            string repositoryRoot = FindRepositoryRoot();
            File.Copy(Path.Combine(repositoryRoot, "scripts", "release.ps1"), ScriptPath);
            File.Copy(Path.Combine(repositoryRoot, "scripts", "application-version.ps1"), Path.Combine(Root, "scripts", "application-version.ps1"));
            File.Copy(
                Path.Combine(repositoryRoot, "scripts", "portable-package-layout.ps1"),
                Path.Combine(Root, "scripts", "portable-package-layout.ps1"));
            File.WriteAllText(
                Path.Combine(Root, "ApplicationVersion.props"),
                "<Project><PropertyGroup><BeMusicSeekerAppVersion>9.9.9.9</BeMusicSeekerAppVersion></PropertyGroup></Project>",
                Encoding.UTF8);
            string sourceNote = Directory.GetFiles(Path.Combine(repositoryRoot, "release notes"), "v2.1.6.0*").Single();
            File.Copy(sourceNote, Path.Combine(Root, "release notes", $"v{Version} リリースノート.md"));
            File.WriteAllText(Path.Combine(Root, "docs", "index.html"), "source", Encoding.UTF8);
            File.WriteAllText(Path.Combine(Root, "docs", "index.ja.html"), "source-ja", Encoding.UTF8);
            File.WriteAllText(Path.Combine(Root, "docs", ".nojekyll"), string.Empty, Encoding.UTF8);
            File.WriteAllText(
                Path.Combine(Root, ".gitignore"),
                "dist/\n",
                Encoding.ASCII);

            if (includeCompatibilityFile)
            {
                File.WriteAllText(Path.Combine(Root, "version.txt"), "2.1.6.0\n", Encoding.UTF8);
            }

            foreach (string path in SourceFilePaths)
            {
                string destination = Path.Combine(Root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? throw new InvalidDataException(destination));
                File.Copy(Path.Combine(repositoryRoot, path), destination);
            }

            File.WriteAllText(UpdateManifestPath, "{\"unchanged\":true}\n", Encoding.UTF8);
        }

        /// <summary>
        /// 現在のfixture ZIPの実体を記録した配布候補の目録を書きます。SourceCommitは指定値(nullはJSONのnull)を記録し、
        /// omitSourceCommitがtrueならキーごと省きます。
        /// </summary>
        public void WriteCatalog(string? sourceCommit, bool omitSourceCommit = false)
        {
            JsonObject Artifact(string path) => new()
            {
                ["version"] = Version,
                ["packagePath"] = path,
                ["sizeBytes"] = new FileInfo(path).Length,
                ["sha256"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()
            };
            var catalog = new JsonObject { ["Current"] = Artifact(NormalPackagePath) };
            if (File.Exists(MetadataPackagePath)) { catalog["CurrentWithMetadata"] = Artifact(MetadataPackagePath); }
            if (!omitSourceCommit) { catalog["SourceCommit"] = sourceCommit; }
            File.WriteAllText(CatalogPath, catalog.ToJsonString());
        }

        /// <summary>現在のHEADを生成元として目録を作り直します。生成元のソースを変える前提のケースで使います。</summary>
        public async Task WriteCatalogForHeadAsync() => WriteCatalog(await HeadCommitAsync());

        private async Task InitializeGitAsync()
        {
            await RunGitAsync("init", "-b", "main");
            await RunGitAsync("add", ".");
            await RunGitAsync("commit", "-m", "fixture base");
            InitialHead = await HeadCommitAsync();
            await RunGitAsync("init", "--bare", RemotePath);
            // repoとbareは専有領域内の兄弟なので、複製先でも同じoriginがそのケースのremoteを指す。
            await RunGitAsync("remote", "add", "origin", "../remote.git");
            await RunGitAsync("push", "-u", "origin", "main");
        }

        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
            }
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)));
            }
        }

        private void CreateZip(string path, bool includeMetadata)
        {
            using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (string entryName in RequiredPackageEntries)
            {
                ZipArchiveEntry entry = archive.CreateEntry(entryName);
                using Stream stream = entry.Open();
                stream.WriteByte((byte)'x');
            }
            if (includeMetadata)
            {
                ZipArchiveEntry entry = archive.CreateEntry("chart-info-metadata.7z");
                using Stream stream = entry.Open();
                stream.WriteByte((byte)'m');
            }
        }


        private Task<string> RunGitAsync(params string[] arguments) => RunGitAtAsync(Root, arguments);

        private async Task<string> RunGitAtAsync(string workingDirectory, params string[] arguments)
        {
            ProcessResult result = await RunProcessAsync(gitPath, arguments, workingDirectory);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"git failed: exit=0x{unchecked((uint)result.ExitCode):X8} ({result.ExitCode}), " +
                    $"cwd={workingDirectory}, args=[{string.Join(' ', arguments)}], " +
                    $"stdout=[{result.StandardOutput}], stderr=[{result.StandardError}]");
            }
            return result.StandardOutput.Trim();
        }

        private async Task<ProcessResult> RunProcessAsync(string fileName, IEnumerable<string> arguments,
            string workingDirectory, IReadOnlyDictionary<string, string?>? additions = null)
        {
            RequireTime(deadline);
            cancellationToken.ThrowIfCancellationRequested();
            // 待機の上限はケース共通の期限だけで、一回のcommandに独自の入れ子上限を設けない。
            var childEnvironment = new Dictionary<string, string?>(environment, StringComparer.OrdinalIgnoreCase);
            if (additions is not null)
            {
                foreach ((string key, string? value) in additions) { childEnvironment[key] = value; }
            }
            OwnedProcess? process = null;
            ProcessCompletion? completion = null;
            Exception? primary = null;
            Exception? cleanup = null;
            try
            {
                process = OwnedProcess.Start(new ProcessStartRequest(fileName, arguments.ToArray(),
                    workingDirectory, childEnvironment, ProcessOwnershipPolicy.Application), () => failureCleanup.Value);
                completion = await process.WaitForExitAsync(deadline, cancellationToken);
            }
            catch (Exception failure)
            {
                primary = failure;
                _ = failureCleanup.Value;
                if (failure is OwnedProcessStartException { CleanupFailure: not null }) { PreserveArtifacts(); }
            }
            if (process is not null)
            {
                try
                {
                    ProcessStopResult stopped = await process.StopAsync(null, primary is null ? deadline : failureCleanup.Value);
                    cleanup = stopped.CleanupFailure;
                    if (cleanup is not null) { _ = failureCleanup.Value; }
                    if (cleanup is not null || !process.Completion.IsCompletedSuccessfully) { PreserveArtifacts(); }
                }
                catch (Exception failure)
                {
                    cleanup = failure;
                    _ = failureCleanup.Value;
                    PreserveArtifacts();
                }
                try
                {
                    // StopAsyncの確定した期限を再利用するため、Disposeの既定10秒は追加されません。
                    await process.DisposeAsync();
                }
                catch (Exception failure)
                {
                    _ = failureCleanup.Value;
                    if (!ReferenceEquals(cleanup, failure))
                    {
                        cleanup = cleanup is null ? failure : new AggregateException(cleanup, failure);
                    }
                    PreserveArtifacts();
                }
            }
            ThrowFailures(primary, cleanup);
            ProcessCompletion result = completion ?? throw new InvalidOperationException("プロセス結果を回収できません。");
            return new ProcessResult(result.ExitCode, result.StandardOutput, result.StandardError);
        }

        private Dictionary<string, string?> CreateEnvironment()
        {
            var child = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in Environment.GetEnvironmentVariables().Keys)
            {
                if (key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)
                    || key.StartsWith("GH_", StringComparison.OrdinalIgnoreCase)
                    || key.StartsWith("GITHUB_", StringComparison.OrdinalIgnoreCase)
                    || key.StartsWith("UV_", StringComparison.OrdinalIgnoreCase))
                {
                    child[key] = null;
                }
            }
            string hooks = workspace.GetPath("empty-hooks");
            Directory.CreateDirectory(hooks);
            string configuration = workspace.GetPath("gitconfig");
            string escapedHooks = hooks.Replace('\\', '/').Replace("\"", "\\\"", StringComparison.Ordinal);
            File.WriteAllText(configuration,
                "[user]\n name = Release Integration Tests\n email = release-tests@example.invalid\n" +
                "[commit]\n gpgsign = false\n[tag]\n gpgsign = false\n" +
                $"[core]\n hooksPath = \"{escapedHooks}\"\n autocrlf = false\n" +
                $"[init]\n templateDir = \"{escapedHooks}\"\n", new UTF8Encoding(false));
            child["GIT_CONFIG_NOSYSTEM"] = "1";
            child["GIT_CONFIG_GLOBAL"] = configuration;
            child["GIT_TERMINAL_PROMPT"] = "0";
            child["GIT_ALLOW_PROTOCOL"] = "file";
            child["GH_RELEASE_ROOT"] = GhReleaseRoot;
            Directory.CreateDirectory(GhReleaseRoot);
            Directory.CreateDirectory(ReleaseTempRoot);
            child["TEMP"] = ReleaseTempRoot;
            child["TMP"] = ReleaseTempRoot;
            child["TZ"] = "JST-9";
            child["GH_LOG"] = GhLogPath;
            // 実gh/uvや別Gitの発見を避け、子だけを専有代替と解決済み実行体へ限定します。
            // Git Bash等からMSYSTEMを継承した子でGit for WindowsのmingwXX\bin\git.exeを直接起動すると、gitがPATHを補わず
            // ローカルpushが起動するshを解決できないため、0xC0000005で異常終了します。MSYSTEMが未設定ならmingw側のgitも
            // cmd\git.exeも自前でPATHを補うため、PATH先頭がmingw側でMSYSTEMを継承した環境でだけ起きます。
            // 同じ導入先のusr\binを末尾へ足し、PATHの並びに依らず同じ結果にします。usr\binにはfind.exeなど
            // System32と同名のUnix版があるため、System32より前に置いて置き換えません。shはSystem32にないので末尾でも解決できます。
            string gitDirectory = Path.GetDirectoryName(gitPath)
                ?? throw new InvalidOperationException($"gitの格納ディレクトリを解決できません: {gitPath}");
            string pwshDirectory = Path.GetDirectoryName(pwshPath)
                ?? throw new InvalidOperationException($"pwshの格納ディレクトリを解決できません: {pwshPath}");
            string gitShellDirectory = Path.GetFullPath(Path.Combine(gitDirectory, "..", "..", "usr", "bin"));
            var searchPath = new List<string> { FakeBinRoot, gitDirectory, pwshDirectory, Environment.SystemDirectory };
            if (Directory.Exists(gitShellDirectory)) { searchPath.Add(gitShellDirectory); }
            child["PATH"] = string.Join(Path.PathSeparator, searchPath);
            child["PATHEXT"] = ".COM;.EXE;.BAT;.CMD";
            return child;
        }

        private static string ResolveExecutable(string name)
        {
            foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
            {
                string candidateDirectory = directory.Trim('"');
                if (!Path.IsPathFullyQualified(candidateDirectory)) { continue; }
                string candidate = Path.Combine(candidateDirectory, name);
                if (File.Exists(candidate)) { return Path.GetFullPath(candidate); }
            }
            throw new FileNotFoundException($"実行に必要な実ファイルをPATHから解決できません: {name}");
        }

        private static string FindRepositoryRoot()
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "BeMusicSeeker.sln")))
                {
                    return directory.FullName;
                }
                directory = directory.Parent;
            }
            throw new DirectoryNotFoundException("Repository root was not found.");
        }

        private const string FakeUvScript = "@echo off\r\necho generated>docs\\index.html\r\necho generated-ja>docs\\index.ja.html\r\nexit /b 0\r\n";

        // ghへ渡した実ファイルからAPIと同じ名前・サイズ・digestを返し、タグごとに資産と本文を保存します。
        private const string FakeGhScript = """
            $ErrorActionPreference = "Stop"
            Add-Content -LiteralPath $env:GH_LOG -Value ($args -join ' ')
            if ($args[0] -eq "auth" -and $args[1] -eq "status") { exit 0 }
            if ($args[0] -ne "release") { exit 2 }
            $operation = $args[1]
            $tag = $args[2]
            $statePath = Join-Path $env:GH_RELEASE_ROOT "$tag.json"
            if ($operation -eq "create") {
                if (Test-Path -LiteralPath $statePath) { exit 3 }
                $release = @{
                    isDraft = $args -contains "--draft"
                    isPrerelease = $args -contains "--prerelease"
                    assets = @()
                    title = $args[[Array]::IndexOf($args, "--title") + 1]
                    body = ""
                }
            }
            else {
                if (-not (Test-Path -LiteralPath $statePath)) { exit 1 }
                $json = [IO.File]::ReadAllText($statePath)
                $state = [System.Text.Json.JsonSerializer]::Deserialize($json, [System.Text.Json.JsonElement])
                $release = @{
                    isDraft = $state.GetProperty("isDraft").GetBoolean()
                    isPrerelease = $state.GetProperty("isPrerelease").GetBoolean()
                    assets = @($state.GetProperty("assets").GetRawText() | ConvertFrom-Json -AsHashtable)
                    title = $state.GetProperty("title").GetString()
                    body = $state.GetProperty("body").GetString()
                }
            }

            if ($operation -eq "view") {
                if ($args -contains "--json") { $release | ConvertTo-Json -Depth 8 -Compress }
                exit 0
            }
            if ($operation -eq "create" -or $operation -eq "upload") {
                for ($index = 3; $index -lt $args.Count -and -not $args[$index].StartsWith("--"); $index++) {
                    $file = Get-Item -LiteralPath $args[$index]
                    $prior = $release.assets | Where-Object { $_.name -ceq $file.Name }
                    if ($prior -and $args -notcontains "--clobber") { exit 4 }
                    $sha = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
                    $release.assets = @($release.assets | Where-Object { $_.name -cne $file.Name })
                    $release.assets += @{ name = $file.Name; size = $file.Length; digest = "sha256:$sha" }
                    if ($file.Name -ceq "ffmpeg-9.1-source.zip" -and $env:GH_CAPTURE_SOURCE) {
                        Copy-Item -LiteralPath $file.FullName -Destination $env:GH_CAPTURE_SOURCE
                    }
                }
            }
            elseif ($operation -eq "delete-asset") {
                $assetName = $args[3]
                $release.assets = @($release.assets | Where-Object { $_.name -cne $assetName })
            }
            elseif ($operation -eq "edit") {
                if ($env:GH_FAIL_EDIT) { exit 7 }
                $titleIndex = [Array]::IndexOf($args, "--title")
                if ($titleIndex -ge 0) { $release.title = $args[$titleIndex + 1] }
                if ($args -contains "--draft=false") {
                    $release.isDraft = $env:GH_PUBLICATION_OVERRIDE -eq "still-draft"
                    if ($env:GH_PUBLICATION_OVERRIDE -eq "digest") {
                        $source = $release.assets | Where-Object { $_.name -ceq "ffmpeg-9.1-source.zip" }
                        $source.digest = "sha256:" + ("0" * 64)
                    }
                    elseif ($env:GH_PUBLICATION_OVERRIDE -eq "source-paragraph") {
                        $release.body = "Manually added paragraph.`n`n$($release.body)"
                    }
                }
            }
            else { exit 2 }

            $notesIndex = [Array]::IndexOf($args, "--notes-file")
            if ($notesIndex -ge 0) {
                $release.body = Get-Content -LiteralPath $args[$notesIndex + 1] -Raw
                if ($env:GH_PREPEND_DRAFT_TEXT) { $release.body = "Remote draft text.`n`n$($release.body)" }
            }
            $release | ConvertTo-Json -Depth 8 -Compress | Set-Content -LiteralPath $statePath -Encoding utf8
            exit 0
            """;
    }

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError)
    {
        public string CombinedOutput => StandardOutput + Environment.NewLine + StandardError;
    }
}
