using System.Security.Cryptography;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using static BeMusicSeeker.TestSupport.Components.BmsLibraryInitializationTestSupport;
using static BeMusicSeeker.TestSupport.Components.PackageInstallComponentTestSupport;
using static BeMusicSeeker.TestSupport.Components.PackageInstallWorkflowOwnerTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed partial class PackageInstallWorkflowOwnerTests
{
    /// <summary>資源付き親子一式では、個別に適格な0ノート譜面と移動可能な譜面も元位置のまま保留します。独立した正常入力は初段・推定後自動のどちらでも導入でき、実バイト、所持、SQLite、受付の終端を確認します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProductionImport_ResourceBearingNestedChartsRemainPendingWhileIndependentInputInstalls(bool keepNewPending)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, true, true);
        fixture.Options = fixture.CreateOptions(true, true, keepNewPending) with
        {
            DisableZeroNoteNestedCharts = true,
            MoveNestedChartsWithMissingAudio = true
        };
        string source = fixture.WriteInput("Nested", "parent.bms", "nested-parent");
        string child = fixture.WriteInput(Path.Combine("Nested", "child"), "child.bms", "nested-child");
        File.WriteAllBytes(Path.Combine(source, "sound.wav"), [3, 4]);
        File.WriteAllBytes(Path.Combine(child, "sound.wav"), [5, 6]);
        WriteNestedAdjustmentCandidates(source);
        string normal = fixture.WriteInput("Normal", "normal.bms", "independent-normal");
        if (!keepNewPending) { File.WriteAllBytes(Path.Combine(normal, "sound.wav"), [7]); }
        Dictionary<string, byte[]> preserved = Directory.GetFiles(source, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        byte[] owned = File.ReadAllBytes(Path.Combine(fixture.Destination, "owned.bms"));
        await fixture.InitializeAsync();

        Assert.IsTrue(fixture.Owner.Enqueue([source, normal]));
        await fixture.Owner.WaitForIdleAsync();

        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        ChartPackage blocked = fixture.Library.ChartPackagesPending.Single();
        Assert.AreEqual(source, blocked.path);
        Assert.IsTrue(blocked.HasResourceBearingNestedCharts);
        Assert.IsTrue(blocked.ChartEntries.All(entry => entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceBearingNestedCharts)));
        Assert.AreEqual(1, fixture.Library.ChartPackagesInstalled.Count);
        Assert.IsFalse(fixture.Library.BmsCharts.Any(chart => chart.Path == Path.Combine(fixture.Destination, "parent.bms") || chart.Path == Path.Combine(fixture.Destination, "child", "child.bms")));
        Assert.IsTrue(fixture.Library.BmsCharts.Any(chart => Path.GetFileName(chart.Path) == "normal.bms"));
        foreach ((string path, byte[] bytes) in preserved) { CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path)); }
        CollectionAssert.AreEqual(owned, File.ReadAllBytes(Path.Combine(fixture.Destination, "owned.bms")));
        using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        Assert.AreEqual(source, db.Table<LR2SongDBExtended.install>().Single().path);
        Assert.IsTrue(db.Table<LR2SongDB.song>().Any(row => Path.GetFileName(row.path) == "normal.bms"));
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }

    /// <summary>新しい子譜面の加工設定を両方有効にしても、登録済みルート配下と既存保留の物理範囲では元パスと実バイトを保ちます。</summary>
    [TestMethod]
    [DataRow("registered-root")]
    [DataRow("pending-package")]
    [DataRow("pending-child")]
    public async Task ProductionImport_KeepsNestedChartsInRegisteredAndPendingScopes(string scope)
    {
        await using var fixture = new AutomaticContinuationFixture(new ApplicationDatabaseScope(), false, false);
        string relative = scope == "registered-root" ? Path.Combine("Library", "Protected") : "Protected";
        string source = fixture.WriteInput(relative, "parent.bms", "protected-parent");
        string child = WriteNestedAdjustmentCandidates(source);
        Dictionary<string, byte[]> before = Directory.GetFiles(source, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        await fixture.InitializeAsync();
        if (scope != "registered-root")
        {
            string protectedPath = scope == "pending-child" ? child : source;
            SeedLegacyPending(fixture, [new ChartPackage { path = protectedPath }]);
        }
        fixture.Options = fixture.CreateOptions(false, false) with
        {
            DisableZeroNoteNestedCharts = true,
            MoveNestedChartsWithMissingAudio = true
        };

        Assert.IsTrue(fixture.Owner.Enqueue([source]));
        await fixture.Owner.WaitForIdleAsync();

        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        CollectionAssert.AreEquivalent(before.Keys.ToArray(), Directory.GetFiles(source, "*", SearchOption.AllDirectories));
        foreach ((string path, byte[] bytes) in before) { CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path)); }
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }

    /// <summary>作品直下に移して一部の音源だけ回復した譜面を、実パス・実MD5・不足警告で保留にします。推定後の取消またはSQLite書込み失敗でも元の子位置に戻しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProductionImport_PartialAudioMoveSurvivesLaterCancellationOrFailure(bool cancel)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, true, false);
        fixture.Options = fixture.CreateOptions(true, false, keepNewPending: false) with { MoveNestedChartsWithMissingAudio = true };
        string childDirectory = fixture.WriteInput(Path.Combine("Input", "sub"), "partial.bms", "partial");
        string source = Path.Combine(fixture.Root, "Input");
        string original = Path.Combine(childDirectory, "partial.bms");
        string moved = Path.Combine(source, "partial.bms");
        string destination = Path.Combine(fixture.Destination, "partial.bms");
        File.Copy(Path.Combine(fixture.Destination, "owned.bms"), Path.Combine(source, "owned.bms"));
        File.WriteAllBytes(Path.Combine(source, "sound.wav"), [2]);
        File.AppendAllText(original, "#WAV02 b.wav\n#00211:02\n", Encoding.ASCII);
        byte[] bytes = File.ReadAllBytes(original);
        string md5 = Convert.ToHexStringLower(MD5.HashData(bytes));
        await fixture.InitializeAsync();
        if (!cancel)
        {
            ExecuteSongDbFixtureTransaction(databaseScope, fixture.Database, db => db.Execute(
                "CREATE TRIGGER fail_moved_chart BEFORE INSERT ON song WHEN NEW.path = '"
                + destination.Replace("'", "''") + "' BEGIN SELECT RAISE(ABORT, 'moved-chart-install'); END;"));
        }
        bool observedPending = false;
        fixture.Observer.Preparing = path =>
        {
            Assert.AreEqual(source, path);
            ChartFile pending = fixture.Library.ChartPackagesPending.Single().ChartEntries.Single(entry => entry.Chart.Path == moved).Chart;
            Assert.AreEqual(md5, pending.Md5);
            Assert.AreEqual(2, pending.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(1, pending.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            Assert.IsTrue(pending.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.IsFalse(pending.Warnings.Any(warning => warning.Kind == ChartWarningKind.NestedChartFileInPackage));
            observedPending = true;
        };
        if (cancel) { fixture.Observer.Applied = fixture.Owner.CancelAll; }

        Assert.IsTrue(fixture.Owner.Enqueue([source]));
        await fixture.Owner.WaitForIdleAsync();

        Assert.IsTrue(observedPending, fixture.Failure?.Exception.ToString());
        Assert.IsFalse(File.Exists(original));
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(moved));
        Assert.AreEqual(source, fixture.Library.ChartPackagesPending.Single().path);
        Assert.IsFalse(fixture.Library.BmsCharts.Any(chart => chart.Md5 == md5));
        using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        Assert.AreEqual(source, db.Table<LR2SongDBExtended.install>().Single().path);
        Assert.IsNull(db.Find<LR2SongDB.song>(destination));
        if (!cancel)
        {
            Assert.IsNotNull(fixture.Result?.EstimatedInstallReceipt?.PrimaryFailure);
            StringAssert.Contains(fixture.Result.EstimatedInstallReceipt.PrimaryFailure.ToString(), "moved-chart-install");
        }
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }

    private static string WriteNestedAdjustmentCandidates(string source)
    {
        string child = Path.Combine(source, "child");
        Directory.CreateDirectory(child);
        File.WriteAllBytes(Path.Combine(source, "root-only.wav"), [5]);
        string body = "#PLAYER 1\n#TITLE Song\n#ARTIST Artist\n#BPM 120\n#WAV01 root-only.wav\n";
        File.WriteAllText(Path.Combine(child, "zero.bms"), body + "#00101:01\n", Encoding.ASCII);
        File.WriteAllText(Path.Combine(child, "movable.bms"), body + "#00111:01\n", Encoding.ASCII);
        return child;
    }
}
