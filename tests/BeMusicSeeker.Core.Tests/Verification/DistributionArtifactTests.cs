using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Processes;
using BeMusicSeeker.TestSupport.Verification;

namespace BeMusicSeeker.Core.Tests.Verification;

/// <summary>最小限の実ZIPと採用済みPEを使い、配布入力の検査境界を保証します。実publish受入はFullが担当します。</summary>
[TestClass]
public sealed class DistributionArtifactTests
{
    /// <summary>manifestの行順・改行によらず全file集合を受理し、実binaryの版だけを正本にします。</summary>
    [TestMethod]
    public async Task ValidZipUsesBinaryVersionAndManifestSet()
    {
        using var fixture = new DistributionFixture();
        DistributionArtifact artifact = fixture.Create("v");
        IReadOnlyList<string> managed = await DistributionValidation.ValidateZipAsync(artifact.PackagePath, fixture.App("v"), fixture.PathFor("v/updater"), artifact.Version, Deadline(), default);
        CollectionAssert.AreEquivalent(artifact.ManagedFiles.ToArray(), managed.ToArray());
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionValidation.ValidateZipAsync(
            artifact.PackagePath, fixture.App("v"), fixture.PathFor("v/updater"), DistributionValidation.IncrementVersion(artifact.Version), Deadline(), default));
    }

    /// <summary>ZIPの内容だけを一条件ずつ変え、管理対象欠落・余分なfile・保護領域・native pin・AMD64・test依存を区別して拒否します。</summary>
    [TestMethod]
    [DataRow("manifest")]
    [DataRow("extra")]
    [DataRow("config")]
    [DataRow("data")]
    [DataRow("log")]
    [DataRow("logs")]
    [DataRow("update_work")]
    [DataRow("update_backup")]
    [DataRow("imported_metadata")]
    [DataRow("native-hash")]
    [DataRow("native-machine")]
    [DataRow("test-dependency")]
    [DataRow("updater-content")]
    public async Task InvalidZipIsRejectedAtTheDistributionBoundary(string mutation)
    {
        using var fixture = new DistributionFixture();
        DistributionArtifact artifact = fixture.Create("v");
        using (ZipArchive archive = ZipFile.Open(artifact.PackagePath, ZipArchiveMode.Update))
        {
            if (mutation == "manifest")
            {
                archive.GetEntry("update-managed-files.txt")?.Delete();
                using var writer = new StreamWriter(archive.CreateEntry("update-managed-files.txt").Open());
                writer.Write("BeMusicSeeker.exe");
            }
            else if (mutation.StartsWith("native-", StringComparison.Ordinal))
            {
                const string name = "libs/x64/bass.dll";
                ZipArchiveEntry entry = archive.GetEntry(name) ?? throw new InvalidDataException();
                byte[] bytes;
                using (Stream input = entry.Open()) { using var copy = new MemoryStream(); input.CopyTo(copy); bytes = copy.ToArray(); }
                entry.Delete();
                if (mutation == "native-hash") { bytes[^1] ^= 1; }
                else { int pe = BitConverter.ToInt32(bytes, 0x3c); bytes[pe + 4] = 0x4c; bytes[pe + 5] = 0x01; }
                using Stream output = archive.CreateEntry(name).Open();
                output.Write(bytes);
            }
            else if (mutation == "updater-content")
            {
                archive.GetEntry("BeMusicSeeker.Updater.exe")?.Delete();
                using var writer = new StreamWriter(archive.CreateEntry("BeMusicSeeker.Updater.exe").Open());
                writer.Write("changed updater");
            }
            else
            {
                string name = mutation == "extra" ? "extra.txt" : mutation == "test-dependency" ? "Microsoft.Testing.Platform.dll" : mutation + "/sentinel.txt";
                using (var writer = new StreamWriter(archive.CreateEntry(name).Open())) { writer.Write("mutation"); }
                if (mutation != "extra")
                {
                    // 禁止対象の拒否をmanifest不一致で代用できないよう、追加fileも管理対象へ含める。
                    archive.GetEntry("update-managed-files.txt")?.Delete();
                    using var writer = new StreamWriter(archive.CreateEntry("update-managed-files.txt").Open());
                    writer.Write(string.Join("\n", artifact.ManagedFiles.Append(name)));
                }
            }
        }
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionValidation.ValidateZipAsync(
            artifact.PackagePath, fixture.App("v"), fixture.PathFor("v/updater"), artifact.Version, Deadline(), default));
    }

    /// <summary>Everything二資産と映像bridge・代表FFmpegライブラリの欠落・SHA-256不一致・誤アーキテクチャを、manifest自体は整合したZIPでそれぞれの理由により拒否します。</summary>
    [TestMethod]
    [DataRow("native/Everything3_x64.dll", "missing")]
    [DataRow("native/Everything3_x64.dll", "hash")]
    [DataRow("native/Everything3_x64.dll", "machine")]
    [DataRow("native/EverythingBridge_x64.dll", "missing")]
    [DataRow("native/EverythingBridge_x64.dll", "hash")]
    [DataRow("native/EverythingBridge_x64.dll", "machine")]
    [DataRow("libs/x64/bms_video.dll", "missing")]
    [DataRow("libs/x64/bms_video.dll", "hash")]
    [DataRow("libs/x64/bms_video.dll", "machine")]
    [DataRow("libs/x64/avformat-63.dll", "missing")]
    [DataRow("libs/x64/avformat-63.dll", "hash")]
    [DataRow("libs/x64/avformat-63.dll", "machine")]
    public async Task EverythingAndVideoAssetsAreRequiredWithTheirPinnedHashAndAmd64(string name, string mutation)
    {
        using var fixture = new DistributionFixture();
        DistributionArtifact artifact = fixture.Create("v");
        using (ZipArchive archive = ZipFile.Open(artifact.PackagePath, ZipArchiveMode.Update))
        {
            ZipArchiveEntry entry = archive.GetEntry(name) ?? throw new InvalidDataException();
            if (mutation == "missing")
            {
                entry.Delete();
                archive.GetEntry("update-managed-files.txt")?.Delete();
                using var writer = new StreamWriter(archive.CreateEntry("update-managed-files.txt").Open());
                writer.Write(string.Join("\n", artifact.ManagedFiles.Where(path => path != name)));
            }
            else
            {
                byte[] bytes;
                using (Stream input = entry.Open()) { using var copy = new MemoryStream(); input.CopyTo(copy); bytes = copy.ToArray(); }
                entry.Delete();
                if (mutation == "hash") { bytes[^1] ^= 1; }
                else { int pe = BitConverter.ToInt32(bytes, 0x3c); bytes[pe + 4] = 0x4c; bytes[pe + 5] = 0x01; }
                using Stream output = archive.CreateEntry(name).Open();
                output.Write(bytes);
            }
        }
        InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionValidation.ValidateZipAsync(
            artifact.PackagePath, fixture.App("v"), fixture.PathFor("v/updater"), artifact.Version, Deadline(), default));
        string expected = mutation switch
        {
            "missing" => "ZIPにnative部品がありません: ",
            "hash" => "採用済みnative部品のSHA-256が一致しません: ",
            "machine" => "native部品がAMD64ではありません: ",
            _ => throw new InvalidOperationException(mutation),
        };
        Assert.AreEqual(expected + name, error.Message);
    }

    /// <summary>manifestまで自己整合したZIPでも、公開用の代表HTMLが欠落・空ならconsumerが拒否します。</summary>
    [TestMethod]
    [DataRow("README.html", false)]
    [DataRow("README.ja.html", true)]
    public async Task CatalogRejectsMissingOrEmptyPublicHtml(string name, bool empty)
    {
        using var fixture = new DistributionFixture();
        (string Path, DistributionCatalog Catalog) prepared = await fixture.PrepareCatalogAsync();
        DistributionArtifact current = prepared.Catalog.Current;
        string[] managed = empty ? current.ManagedFiles.ToArray() : current.ManagedFiles.Where(file => file != name).ToArray();
        using (ZipArchive archive = ZipFile.Open(current.PackagePath, ZipArchiveMode.Update))
        {
            (archive.GetEntry(name) ?? throw new InvalidDataException()).Delete();
            if (empty) { archive.CreateEntry(name); }
            (archive.GetEntry("update-managed-files.txt") ?? throw new InvalidDataException()).Delete();
            using var writer = new StreamWriter(archive.CreateEntry("update-managed-files.txt").Open());
            writer.Write(string.Join("\n", managed));
        }
        var changed = new DistributionArtifact(current.Version, current.AppPublishRoot, current.UpdaterPublishRoot, current.PackagePath,
            new FileInfo(current.PackagePath).Length, DistributionFixture.GetSha256(current.PackagePath), managed);
        File.WriteAllText(prepared.Path, JsonSerializer.Serialize(prepared.Catalog with { Current = changed }));
        InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionCatalog.ReadAsync(prepared.Path, fixture.Root, Deadline()));
        StringAssert.Contains(error.Message, name);
    }

    /// <summary>metadataだけの追加を受理し、同じ版と正しいmanifestでも通常fileの内容・集合が変われば同梱版を拒否します。</summary>
    [TestMethod]
    [DataRow("none")]
    [DataRow("content")]
    [DataRow("extra")]
    public async Task MetadataVariantAllowsOnlyTheMetadataAddition(string mutation)
    {
        using var fixture = new DistributionFixture();
        (string Path, DistributionCatalog Catalog) prepared = await fixture.PrepareCatalogAsync();
        DistributionArtifact metadata = fixture.CreateMetadataVariant(prepared.Catalog.Current, mutation);
        File.WriteAllText(prepared.Path, JsonSerializer.Serialize(prepared.Catalog with { CurrentWithMetadata = metadata }));
        if (mutation == "none")
        {
            DistributionCatalog catalog = await DistributionCatalog.ReadAsync(prepared.Path, fixture.Root, Deadline());
            Assert.AreEqual(metadata.PackagePath, catalog.CurrentWithMetadata?.PackagePath);
        }
        else { await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionCatalog.ReadAsync(prepared.Path, fixture.Root, Deadline())); }
    }

    /// <summary>ZIPは正常なままpublish updaterだけが欠落・置換された場合も、consumerがcatalogを受理しないことを保証します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CatalogRejectsMissingOrReplacedPublishedUpdater(bool replace)
    {
        using var fixture = new DistributionFixture();
        fixture.CreateLegacy();
        DistributionArtifact legacy = await DistributionPreparer.PrepareLegacyAsync(fixture.Root, Deadline(), default);
        DistributionArtifact current = fixture.Create("v");
        DistributionArtifact next = fixture.Create("next", DistributionValidation.IncrementVersion(current.Version));
        string catalogPath = fixture.PathFor("catalog.json");
        File.WriteAllText(catalogPath, JsonSerializer.Serialize(new DistributionCatalog(legacy, current, next)));
        string updater = fixture.PathFor("v/updater/BeMusicSeeker.Updater.exe");
        if (replace) { File.WriteAllText(updater, "replaced updater"); } else { File.Delete(updater); }
        InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionCatalog.ReadAsync(catalogPath, fixture.Root, Deadline()));
        StringAssert.Contains(error.Message, "BeMusicSeeker.Updater.exe");
    }

    /// <summary>準備済catalogの旧版だけを自己整合した別ZIP、同サイズ改変、または別Versionへ置換しても、正本descriptorとの相違を拒否します。</summary>
    [TestMethod]
    [DataRow("current-package")]
    [DataRow("same-size")]
    [DataRow("version")]
    public async Task CatalogRequiresTheTrustedLegacyIdentityBeyondItsOwnSizeAndHash(string mutation)
    {
        using var fixture = new DistributionFixture();
        (string Path, DistributionCatalog Catalog) prepared = await fixture.PrepareCatalogAsync();
        DistributionArtifact legacy = prepared.Catalog.Legacy;
        DistributionArtifact replacement;
        if (mutation == "current-package")
        {
            DistributionArtifact current = prepared.Catalog.Current;
            replacement = new(legacy.Version, null, null, current.PackagePath, current.SizeBytes, current.Sha256, []);
        }
        else if (mutation == "same-size")
        {
            byte[] bytes = File.ReadAllBytes(legacy.PackagePath);
            bytes[^1] ^= 1;
            string path = fixture.PathFor("other-legacy.zip");
            File.WriteAllBytes(path, bytes);
            replacement = new(legacy.Version, null, null, path, legacy.SizeBytes, Convert.ToHexString(SHA256.HashData(bytes)), []);
        }
        else
        {
            replacement = new(DistributionValidation.IncrementVersion(legacy.Version), null, null,
                legacy.PackagePath, legacy.SizeBytes, legacy.Sha256, []);
        }
        File.WriteAllText(prepared.Path, JsonSerializer.Serialize(prepared.Catalog with { Legacy = replacement }));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionCatalog.ReadAsync(prepared.Path, fixture.Root, Deadline()));
    }

    /// <summary>catalog近傍の一致する別descriptorへ切り替えず、明示repositoryの正本欠落・不正・identity相違をそのまま失敗にします。</summary>
    [TestMethod]
    [DataRow("different")]
    [DataRow("missing")]
    [DataRow("malformed")]
    public async Task CatalogDoesNotFallBackFromTheExplicitTrustedRepository(string trustedDescriptor)
    {
        using var fixture = new DistributionFixture();
        (string Path, DistributionCatalog Catalog) prepared = await fixture.PrepareCatalogAsync();
        string nearbyRoot = fixture.PathFor("catalog-neighbor");
        Directory.CreateDirectory(nearbyRoot);
        string package = Path.Combine(nearbyRoot, "legacy.zip");
        File.Copy(prepared.Catalog.Current.PackagePath, package);
        var replacement = new DistributionArtifact(prepared.Catalog.Legacy.Version, null, null, package,
            prepared.Catalog.Current.SizeBytes, prepared.Catalog.Current.Sha256, []);
        string catalogPath = Path.Combine(nearbyRoot, "catalog.json");
        File.WriteAllText(catalogPath, JsonSerializer.Serialize(prepared.Catalog with { Legacy = replacement }));
        string metadataRelative = "devdocs/acceptance/v216-first-hop/artifact.json";
        string trustedPath = fixture.PathFor(metadataRelative);
        JsonNode nearby = JsonNode.Parse(File.ReadAllText(trustedPath)) ?? throw new InvalidDataException();
        nearby["sizeBytes"] = replacement.SizeBytes;
        nearby["sha256"] = replacement.Sha256;
        string nearbyPath = Path.Combine(nearbyRoot, metadataRelative);
        Directory.CreateDirectory(Path.GetDirectoryName(nearbyPath) ?? throw new InvalidDataException());
        File.WriteAllText(nearbyPath, nearby.ToJsonString());
        if (trustedDescriptor == "missing") { File.Delete(trustedPath); }
        else if (trustedDescriptor == "malformed") { File.WriteAllText(trustedPath, "{"); }
        await Assert.ThrowsAsync<Exception>(() => DistributionCatalog.ReadAsync(catalogPath, fixture.Root, Deadline()));
    }

    /// <summary>旧ZIPのコピー先を受理し、元cacheが不在でもconsumerが再取得を始めず正本identityだけを照合します。</summary>
    [TestMethod]
    public async Task CatalogAcceptsTheCorrectLegacyCopyWithoutFetchingTheMissingCache()
    {
        using var fixture = new DistributionFixture();
        (string Path, DistributionCatalog Catalog) prepared = await fixture.PrepareCatalogAsync();
        DistributionArtifact legacy = prepared.Catalog.Legacy;
        string copy = fixture.PathFor("copied-legacy.zip");
        File.Move(legacy.PackagePath, copy);
        var relocated = new DistributionArtifact(legacy.Version, null, null, copy, legacy.SizeBytes, legacy.Sha256, []);
        File.WriteAllText(prepared.Path, JsonSerializer.Serialize(prepared.Catalog with { Legacy = relocated }));
        DistributionCatalog result = await DistributionCatalog.ReadAsync(prepared.Path, fixture.Root, Deadline());
        Assert.AreEqual(copy, result.Legacy.PackagePath);
        Assert.IsFalse(File.Exists(legacy.PackagePath));
    }

    /// <summary>正常catalogのLegacy候補ZIPだけが消失すると読取りを失敗させ、再取得や別候補で補いません。</summary>
    [TestMethod]
    public async Task CatalogRejectsMissingLegacyCandidateWithoutFetchingItAgain()
    {
        using var fixture = new DistributionFixture();
        (string Path, DistributionCatalog Catalog) prepared = await fixture.PrepareCatalogAsync();
        string candidate = prepared.Catalog.Legacy.PackagePath;
        File.Delete(candidate);
        await Assert.ThrowsAsync<FileNotFoundException>(() => DistributionCatalog.ReadAsync(prepared.Path, fixture.Root, Deadline()));
        Assert.IsFalse(File.Exists(candidate));
    }

    /// <summary>親環境を変えず子へcatalog環境変数とtrusted repositoryを渡し、直接module用wrapperが正例を受理し自己整合した別旧ZIPを拒否します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ChildEnvironmentConnectsTheCatalogReaderToTheTrustedDescriptor(bool replaceLegacy)
    {
        using var fixture = new DistributionFixture();
        (string Path, DistributionCatalog Catalog) prepared = await fixture.PrepareCatalogAsync();
        if (replaceLegacy)
        {
            DistributionArtifact current = prepared.Catalog.Current;
            var replacement = new DistributionArtifact(prepared.Catalog.Legacy.Version, null, null,
                current.PackagePath, current.SizeBytes, current.Sha256, []);
            File.WriteAllText(prepared.Path, JsonSerializer.Serialize(prepared.Catalog with { Legacy = replacement }));
        }
        string executable = Path.Combine(AppContext.BaseDirectory, "ProcessFixture", "ProcessFixture.exe");
        await using var process = OwnedProcess.Start(new ProcessStartRequest(executable, ["distribution-catalog", fixture.Root], fixture.Root,
            new Dictionary<string, string?> { [DistributionCatalog.EnvironmentVariable] = prepared.Path }));
        ProcessCompletion result = await process.WaitForExitAsync(Deadline());
        ProcessStopResult stopped = await process.StopAsync(null, Deadline());
        Assert.IsNull(stopped.CleanupFailure);
        Assert.AreEqual(replaceLegacy ? 3 : 0, result.ExitCode);
        if (replaceLegacy) { Assert.IsFalse(string.IsNullOrWhiteSpace(result.StandardError)); }
        else { Assert.AreEqual(prepared.Catalog.Legacy.Version, result.StandardOutput.Trim()); }
    }

    /// <summary>
    /// 子プロセス一つの中で、環境変数の入口の成功後にCurrent ZIPを変更しても再び成功して同じ識別情報を返し、
    /// 環境変数を消した後は前回の成功を返さず失敗することを保証します。
    /// 環境変数の入口が成功結果の再利用につながっていない誤り、未指定でも記憶を返す誤り、子のZIP変更が空振りでこの試験が素通りする誤りを検出します。
    /// </summary>
    [TestMethod]
    public async Task ChildEnvironmentReusesTheVerifiedCatalogUntilTheVariableIsRemoved()
    {
        using var fixture = new DistributionFixture();
        (string Path, DistributionCatalog Catalog) prepared = await fixture.PrepareCatalogAsync();
        long originalSize = new FileInfo(prepared.Catalog.Current.PackagePath).Length;
        string executable = Path.Combine(AppContext.BaseDirectory, "ProcessFixture", "ProcessFixture.exe");
        await using var process = OwnedProcess.Start(new ProcessStartRequest(executable,
            ["distribution-catalog", fixture.Root, prepared.Catalog.Current.PackagePath], fixture.Root,
            new Dictionary<string, string?> { [DistributionCatalog.EnvironmentVariable] = prepared.Path }));
        ProcessCompletion result = await process.WaitForExitAsync(Deadline());
        ProcessStopResult stopped = await process.StopAsync(null, Deadline());
        Assert.IsNull(stopped.CleanupFailure);
        Assert.AreEqual(0, result.ExitCode, result.StandardError);
        string[] lines = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        CollectionAssert.AreEqual(new[]
        {
            "first=" + prepared.Catalog.Current.Sha256,
            "second=" + prepared.Catalog.Current.Sha256,
            "unset=failed",
        }, lines);
        Assert.AreNotEqual(originalSize, new FileInfo(prepared.Catalog.Current.PackagePath).Length);
    }

    /// <summary>
    /// 内部の入口で成功した組は、Current ZIPの変更と目録の破損の後も同じ内容を返し、明示パスのReadAsyncは毎回全検査して失敗し、
    /// 返された配布物の展開は使用時の同一性検査で失敗します。
    /// 成功結果を再利用していない誤り、一部だけ検査し直す誤り、目録を読み直す誤り、明示パスの入口が記憶を参照する誤り、再利用が展開時の検査まで省く誤りを検出します。
    /// </summary>
    [TestMethod]
    public async Task VerifiedCatalogIsReusedWhileExplicitReadsAndExtractionStillVerify()
    {
        using var fixture = new DistributionFixture();
        (string Path, DistributionCatalog Catalog) prepared = await fixture.PrepareCatalogAsync();
        string path = fixture.CopyCatalog(prepared.Path, "reuse");
        DistributionCatalog first = await DistributionCatalog.ReadVerifiedOnceAsync(path, fixture.Root, Deadline());
        string expected = JsonSerializer.Serialize(first);

        File.AppendAllText(prepared.Catalog.Current.PackagePath, "x");

        DistributionCatalog second = await DistributionCatalog.ReadVerifiedOnceAsync(path, fixture.Root, Deadline());
        Assert.AreEqual(expected, JsonSerializer.Serialize(second));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionCatalog.ReadAsync(path, fixture.Root, Deadline()));
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => second.Current.ExtractInstallationAsync(workspace, "installation", Deadline()));

        File.WriteAllText(path, "{");
        DistributionCatalog third = await DistributionCatalog.ReadVerifiedOnceAsync(path, fixture.Root, Deadline());
        Assert.AreEqual(expected, JsonSerializer.Serialize(third));
    }

    /// <summary>
    /// 失敗した読取りを記憶せず、入力が正しくなれば次の読取りが成功し、不正なままなら再び失敗することを保証します。
    /// zip: ZIPの不一致で2回失敗し、元のバイト列へ戻すと成功する。canceled: 取消済みトークンで2回失敗し、取消なしで成功する。
    /// expired: 期限切れで2回失敗し、通常の期限で成功する。
    /// 失敗を成功へ読み替える誤り、失敗を記憶する誤り、途中まで検査した目録を成功として保持する誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow("zip")]
    [DataRow("canceled")]
    [DataRow("expired")]
    public async Task FailedVerificationIsNotRememberedAndTheNextReadChecksAgain(string failure)
    {
        using var fixture = new DistributionFixture();
        (string Path, DistributionCatalog Catalog) prepared = await fixture.PrepareCatalogAsync();
        string path = fixture.CopyCatalog(prepared.Path, "failure");
        string package = prepared.Catalog.Current.PackagePath;
        byte[] original = File.ReadAllBytes(package);
        if (failure == "zip")
        {
            File.AppendAllText(package, "x");
            for (int i = 0; i < 2; i++)
            {
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionCatalog.ReadVerifiedOnceAsync(path, fixture.Root, Deadline()));
            }
            File.WriteAllBytes(package, original);
        }
        else
        {
            for (int i = 0; i < 2; i++)
            {
                if (failure == "canceled")
                {
                    using var canceled = new CancellationTokenSource();
                    await canceled.CancelAsync();
                    await Assert.ThrowsAsync<OperationCanceledException>(() => DistributionCatalog.ReadVerifiedOnceAsync(path, fixture.Root, Deadline(), canceled.Token));
                }
                else
                {
                    await Assert.ThrowsAsync<TimeoutException>(() => DistributionCatalog.ReadVerifiedOnceAsync(path, fixture.Root, ProcessDeadline.FromTimeout(TimeSpan.Zero)));
                }
            }
        }
        DistributionCatalog catalog = await DistributionCatalog.ReadVerifiedOnceAsync(path, fixture.Root, Deadline());
        Assert.AreEqual(package, catalog.Current.PackagePath);
    }

    /// <summary>
    /// 成功済みの組と異なるcatalogパス、または異なるrepositoryの読取りは別の検査になり、ZIP変更を見逃さないことを保証します。
    /// パスだけを鍵にする誤り、最後の成功を組を区別せずに返す誤りを検出します。表明の失敗位置は、パス違いとrepository違いで別の行に現れます。
    /// </summary>
    [TestMethod]
    public async Task DifferentCatalogPathOrRepositoryIsVerifiedSeparately()
    {
        using var fixture = new DistributionFixture();
        (string Path, DistributionCatalog Catalog) prepared = await fixture.PrepareCatalogAsync();
        string path = fixture.CopyCatalog(prepared.Path, "pair");
        await DistributionCatalog.ReadVerifiedOnceAsync(path, fixture.Root, Deadline());
        File.AppendAllText(prepared.Catalog.Current.PackagePath, "x");

        string otherPath = fixture.CopyCatalog(prepared.Path, "pair-other-path");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionCatalog.ReadVerifiedOnceAsync(otherPath, fixture.Root, Deadline()));

        string otherRepository = fixture.PathFor("other-repository");
        string descriptor = "devdocs/acceptance/v216-first-hop/artifact.json";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(otherRepository, descriptor)) ?? throw new InvalidDataException());
        File.Copy(fixture.PathFor(descriptor), Path.Combine(otherRepository, descriptor));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionCatalog.ReadVerifiedOnceAsync(path, otherRepository, Deadline()));
    }

    /// <summary>
    /// catalogにSourceCommitが無い、またはnullでも読取りを受理し、SourceCommitを必須にしてFullの候補を拒否する誤りを検出します。
    /// 同じcatalogでもZIPの同一性検査は働き続け、SourceCommitの欠落を理由に他の検査まで省く誤りも検出します。
    /// </summary>
    [TestMethod]
    [DataRow("absent")]
    [DataRow("null")]
    public async Task CatalogReadingAcceptsAnAbsentOrNullSourceCommitAndKeepsTheOtherChecks(string form)
    {
        using var fixture = new DistributionFixture();
        (string Path, DistributionCatalog Catalog) prepared = await fixture.PrepareCatalogAsync();
        Assert.AreEqual(DistributionFixture.HeadCommit, prepared.Catalog.SourceCommit);
        JsonObject root = JsonNode.Parse(File.ReadAllText(prepared.Path))?.AsObject() ?? throw new InvalidDataException();
        if (form == "absent") { root.Remove("SourceCommit"); } else { root["SourceCommit"] = null; }
        File.WriteAllText(prepared.Path, root.ToJsonString());

        DistributionCatalog accepted = await DistributionCatalog.ReadAsync(prepared.Path, fixture.Root, Deadline());

        Assert.IsNull(accepted.SourceCommit);
        File.AppendAllText(prepared.Catalog.Current.PackagePath, "changed");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionCatalog.ReadAsync(prepared.Path, fixture.Root, Deadline()));
    }

    /// <summary>サイズ違いと同サイズ改変を独立に拒否し、hashだけまたはサイズだけの同一性判定を検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task IdentityRequiresBothSizeAndHash(bool changeSize)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("package.zip");
        byte[] original = [1, 2, 3];
        File.WriteAllBytes(path, changeSize ? [1, 2, 3, 4] : [1, 2, 4]);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionValidation.AssertIdentityAsync(path,
            original.Length, Convert.ToHexString(SHA256.HashData(original)), Deadline(), default));
    }

    /// <summary>各ケースがZIPから別installationを得て、片方の変更が共有ZIP・別ケースへ伝わらないことを保証します。</summary>
    [TestMethod]
    public async Task CaseInstallationsDoNotMutateSharedArtifacts()
    {
        using var fixture = new DistributionFixture();
        DistributionArtifact artifact = fixture.Create("v");
        using var first = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var second = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string firstRoot = await artifact.ExtractInstallationAsync(first, "installation", Deadline());
        string secondRoot = await artifact.ExtractInstallationAsync(second, "installation", Deadline());
        File.WriteAllText(Path.Combine(firstRoot, "payload.txt"), "changed");
        Assert.AreEqual("payload", File.ReadAllText(Path.Combine(secondRoot, "payload.txt")));
        Assert.AreEqual(artifact.Sha256, await DistributionValidation.HashAsync(artifact.PackagePath, Deadline(), default));
    }

    /// <summary>不完全JSON・catalog欠落を拒否し、入力不足から自動publishを始めないconsumer境界を保証します。</summary>
    [TestMethod]
    public async Task MissingAndMalformedCatalogFail()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => DistributionCatalog.ReadAsync(workspace.GetPath("missing.json"), workspace.RootDirectory, Deadline()));
        string path = workspace.GetPath("catalog.json");
        File.WriteAllText(path, "{}");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DistributionCatalog.ReadAsync(path, workspace.RootDirectory, Deadline()));
        File.WriteAllText(path, "{");
        await Assert.ThrowsExactlyAsync<JsonException>(() => DistributionCatalog.ReadAsync(path, workspace.RootDirectory, Deadline()));
    }

    private static ProcessDeadline Deadline() => ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(30));
}

/// <summary>版resource付き実PEと採用済nativeを専有領域へ複製する配布入力fixtureです。publishの成功を代用しません。</summary>
internal sealed class DistributionFixture : IDisposable
{
    private readonly TestWorkspace workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
    internal string Root => workspace.RootDirectory;
    internal string PathFor(string path) => workspace.GetPath(path);
    internal string App(string variant) => PathFor(variant + "/app");

    /// <summary>source-commit段階のgitが返す、クリーンな作業ツリー上のHEADのコミットIDです。</summary>
    internal const string HeadCommit = "0123456789abcdef0123456789abcdef01234567";

    /// <summary>
    /// source-commit段階のgitへ、完全に一致する引数のときだけクリーンな作業ツリーとHEADのコミットIDで応答します。
    /// 未知のcommandは成功を装わず失敗させ、段階が想定外のcommandを実行する誤りを検出します。
    /// </summary>
    internal static Task<ProcessCompletion> RespondToSourceGit(string executable, IReadOnlyList<string> arguments, ProcessDeadline deadline)
    {
        if (executable == "git" && arguments.SequenceEqual(new[] { "status", "--porcelain" }))
        {
            return Task.FromResult(new ProcessCompletion(0, "", ""));
        }
        if (executable == "git" && arguments.SequenceEqual(new[] { "rev-parse", "HEAD" }))
        {
            return Task.FromResult(new ProcessCompletion(0, HeadCommit + "\n", ""));
        }
        throw new InvalidOperationException($"source-commit段階の想定外のcommandです: {executable} {string.Join(' ', arguments)}");
    }

    /// <summary>mockはcommand内の動的値を再解釈せず、既知の段階に対応する専有publish出力を作ります。引数の接続は実pwshの正例で検査します。</summary>
    internal DistributionArtifact CreatePublishedVariant(bool next) => Create(next ? "candidate/next" : "candidate/v",
        next ? DistributionValidation.IncrementVersion(DistributionValidation.ReadVersion(System.IO.Path.Combine(App("candidate/v"), "BeMusicSeeker.exe"))) : null);

    /// <summary>command出力だけを専有fixtureへ向け、全producer段階と正しいconsumer読取りを完了してからreader改変試験へ渡します。</summary>
    internal async Task<(string Path, DistributionCatalog Catalog)> PrepareCatalogAsync()
    {
        CreateLegacy();
        string path = await DistributionPreparer.PrepareAsync(Root, PathFor("candidate"), async (stage, action) =>
        {
            if (stage == "source-commit")
            {
                await action(RespondToSourceGit, ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(30)), default);
                return;
            }
            await action((_, arguments, _) =>
            {
                if (arguments[^1].Contains(" -ArtifactRoot ", StringComparison.Ordinal))
                {
                    CreatePublishedVariant(stage == "publish-next");
                }
                return Task.FromResult(new ProcessCompletion(0, "", ""));
            }, ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(30)), default);
        });
        DistributionCatalog catalog = await DistributionCatalog.ReadAsync(path, Root, ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(30)));
        return (path, catalog);
    }

    /// <summary>目録を、まだどの読取りにも使われていない新しいパスへ複写します。目録は絶対パスでZIPを指すため内容は同じです。</summary>
    internal string CopyCatalog(string source, string name)
    {
        string destination = PathFor("catalog-copies/" + name + ".json");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination) ?? throw new InvalidDataException());
        File.Copy(source, destination);
        return destination;
    }

    /// <summary>正本と同じ入力形式の小さい旧配布ZIPとdescriptorをケース内で所有します。</summary>
    internal void CreateLegacy()
    {
        string path = PathFor("legacy.zip");
        using (ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry("legacy.txt").Open());
            writer.Write("legacy");
        }
        string metadata = PathFor("devdocs/acceptance/v216-first-hop/artifact.json");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(metadata) ?? throw new InvalidDataException());
        File.WriteAllText(metadata, JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            manifestType = "BeMusicSeeker.V216Artifact",
            packageFormatVersion = 1,
            version = "2.1.6.0",
            fileName = "legacy.zip",
            artifactPath = "legacy.zip",
            downloadUrl = "https://example.invalid/legacy.zip",
            sizeBytes = new FileInfo(path).Length,
            sha256 = GetSha256(path),
            @sealed = true,
        }));
    }

    /// <summary>生成版だけをWin32 version resourceへ同長で埋め、実FileVersionInfo読取りを通します。</summary>
    /// <remarks>
    /// 元には同じビルド出力にある本体のapphost（実PE・同じ版resource）を使います。約10MBの本体DLLを
    /// 各fixtureで複製・圧縮・hashすると、版と実体照合の保証に関係しない入出力が大半を占めるためです。
    /// apphostがなければ読取りで失敗させ、別の元へ代替しません。
    /// </remarks>
    internal DistributionArtifact Create(string variant, string? version = null)
    {
        string app = App(variant);
        Directory.CreateDirectory(app);
        string original = System.IO.Path.ChangeExtension(typeof(BeMusicSeeker.App).Assembly.Location, ".exe");
        string actual = FileVersionInfo.GetVersionInfo(original).ProductVersion ?? throw new InvalidDataException("fixture元の版がありません。");
        version ??= actual;
        byte[] binary = File.ReadAllBytes(original);
        if (version != actual)
        {
            byte[] before = Encoding.Unicode.GetBytes(actual + "\0"), after = Encoding.Unicode.GetBytes(version + "\0");
            if (before.Length != after.Length) { throw new InvalidOperationException("fixtureは同長の版resourceだけを変更します。"); }
            int offset = binary.AsSpan().IndexOf(before);
            if (offset < 0) { throw new InvalidDataException("fixture元のversion resourceがありません。"); }
            after.CopyTo(binary, offset);
        }
        File.WriteAllBytes(System.IO.Path.Combine(app, "BeMusicSeeker.exe"), binary);
        string repo = FindRepository();
        string native = System.IO.Path.Combine(app, "libs", "x64");
        Directory.CreateDirectory(native);
        foreach (string file in Directory.EnumerateFiles(System.IO.Path.Combine(repo, "vendor", "native", "x64"), "*.dll"))
        {
            File.Copy(file, System.IO.Path.Combine(native, System.IO.Path.GetFileName(file)));
        }
        string everything = System.IO.Path.Combine(app, "native");
        Directory.CreateDirectory(everything);
        foreach (string name in new[] { "Everything3_x64.dll", "EverythingBridge_x64.dll" })
        {
            File.Copy(System.IO.Path.Combine(repo, "native", name), System.IO.Path.Combine(everything, name));
        }
        File.WriteAllText(System.IO.Path.Combine(app, "payload.txt"), "payload");
        File.WriteAllText(System.IO.Path.Combine(app, "README.html"), "<html>Readme</html>");
        File.WriteAllText(System.IO.Path.Combine(app, "README.ja.html"), "<html>説明</html>");
        string updater = PathFor(variant + "/updater");
        Directory.CreateDirectory(updater);
        File.WriteAllText(System.IO.Path.Combine(updater, "BeMusicSeeker.Updater.exe"), "updater fixture");
        string dist = PathFor(variant + "/dist");
        Directory.CreateDirectory(dist);
        string zip = System.IO.Path.Combine(dist, $"bemusicseeker-unofficial-fork-v{version}.zip");
        string[] files = Directory.EnumerateFiles(app, "*", SearchOption.AllDirectories)
            .Select(file => System.IO.Path.GetRelativePath(app, file).Replace('\\', '/')).Append("BeMusicSeeker.Updater.exe").ToArray();
        using (ZipArchive archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (string name in files)
            {
                string source = System.IO.Path.Combine(name == "BeMusicSeeker.Updater.exe" ? updater : app, name);
                // ZIPの圧縮率は検査対象外なので、ケースごとの同じネイティブ部品の再圧縮を省きます。
                archive.CreateEntryFromFile(source, name, CompressionLevel.NoCompression);
            }
            using var writer = new StreamWriter(archive.CreateEntry("update-managed-files.txt").Open());
            writer.Write(string.Join("\r\n", files.Reverse()));
        }
        return new(version, app, updater, zip, new FileInfo(zip).Length, GetSha256(zip), files);
    }

    /// <summary>通常ZIPをそのまま基にmetadataと対応するmanifestだけを追加し、指定時だけ独立した改変を混ぜます。</summary>
    internal DistributionArtifact CreateMetadataVariant(DistributionArtifact current, string mutation = "none")
    {
        string package = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(current.PackagePath) ?? throw new InvalidDataException(),
            $"bemusicseeker-unofficial-fork-v{current.Version}-with-metadata.zip");
        File.Copy(current.PackagePath, package);
        string[] managed = current.ManagedFiles.Append("chart-info-metadata.7z").Concat(mutation == "extra" ? new[] { "extra.txt" } : []).ToArray();
        using (ZipArchive archive = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            using (var writer = new StreamWriter(archive.CreateEntry("chart-info-metadata.7z").Open())) { writer.Write("metadata fixture"); }
            if (mutation == "content")
            {
                (archive.GetEntry("payload.txt") ?? throw new InvalidDataException()).Delete();
                using var writer = new StreamWriter(archive.CreateEntry("payload.txt").Open());
                writer.Write("changed");
            }
            if (mutation == "extra")
            {
                using var writer = new StreamWriter(archive.CreateEntry("extra.txt").Open());
                writer.Write("extra");
            }
            (archive.GetEntry("update-managed-files.txt") ?? throw new InvalidDataException()).Delete();
            using var manifest = new StreamWriter(archive.CreateEntry("update-managed-files.txt").Open());
            manifest.Write(string.Join("\n", managed));
        }
        return new(current.Version, current.AppPublishRoot, current.UpdaterPublishRoot, package, new FileInfo(package).Length,
            GetSha256(package), managed);
    }

    /// <summary>fixtureのZIP全体を一括確保せず、記録用のSHA-256を算出します。</summary>
    internal static string GetSha256(string path)
    {
        using FileStream input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    private static string FindRepository()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(System.IO.Path.Combine(directory.FullName, "BeMusicSeeker.sln"))) { return directory.FullName; }
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("fixture用repositoryがありません。");
    }

    public void Dispose() => workspace.Dispose();
}
