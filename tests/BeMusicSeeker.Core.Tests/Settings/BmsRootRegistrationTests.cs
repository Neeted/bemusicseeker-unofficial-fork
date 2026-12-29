using System.Xml.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

/// <summary>候補・Windowを介さず、確定登録の保存媒体、限定公開と用途別readerを検証します。</summary>
[TestClass]
public sealed class BmsRootRegistrationTests
{
    private TestWorkspace? ownedWorkspace;

    /// <summary>初期化済みのケース専有媒体だけを返し、constructorでは領域を作りません。</summary>
    private TestWorkspace CaseWorkspace => ownedWorkspace
        ?? throw new InvalidOperationException("ケースの可変媒体はTestInitialize後に利用します。");

    /// <summary>ケースのconstructorと既存field準備が成功した後に可変媒体を所有します。</summary>
    [TestInitialize]
    public void InitializeWorkspace() => ownedWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

    /// <summary>ケース固有の処理と既存finallyが終わった後に、開始済みの所有媒体だけを回収します。</summary>
    [TestCleanup]
    public void CleanupWorkspace() => ownedWorkspace?.Dispose();

    /// <summary>standaloneの欠落・親子・順序を保持し、失敗時は旧公開値、成功時だけ次要求の入力へ揃えます。解除は導入先や別項目を書きません。</summary>
    [TestMethod]
    public void StandaloneRegistration_PreservesMissingNestedRootsAndPublishesOnlyAfterSave()
    {
        string directory = NewDirectory(CaseWorkspace);
        try
        {
            string config = Path.Combine(directory, "user.config");
            Settings settings = TestSettingsFactory.OpenSettings(config);
            string parent = Path.Combine(directory, "parent");
            string child = Path.Combine(parent, "missing-child");
            string retained = Path.Combine(directory, "retained");
            settings.OperationModeLR2DB = false;
            settings.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize([parent, child, retained]);
            settings.BMSRootPath = parent;
            settings.BMSInstallDir = retained;
            settings.Save();
            var store = new BmsRootRegistrationStore(settings, () => null);
            IReadOnlyList<string> before = store.CaptureUserRoots();
            CollectionAssert.AreEqual(new[] { parent, child, retained }, before.ToArray());
            using (File.Open(config, FileMode.Open, FileAccess.Read, FileShare.Read))
            { Assert.ThrowsExactly<PortableSettingsException>(() => store.SaveUserRoots([retained])); }
            CollectionAssert.AreEqual(before.ToArray(), store.CaptureUserRoots().ToArray());
            settings.Commit((nameof(Settings.StartupSortCachePrewarmPriority), 3));
            store.SaveUserRoots([retained]);
            CollectionAssert.AreEqual(new[] { retained }, store.CaptureUserRoots().ToArray());
            CollectionAssert.AreEqual(new[] { parent, child, retained }, before.ToArray(), "受理済み入力は後発公開で差し替わりません。");
            Settings fresh = TestSettingsFactory.OpenSettings(config);
            Assert.AreEqual(retained, fresh.BMSRootPath);
            Assert.AreEqual(retained, fresh.BMSInstallDir);
            Assert.AreEqual(3, fresh.StartupSortCachePrewarmPriority);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>LR2ユーザーreaderは欠落と順序を保持し、公開配置の全管理領域を除きます。走査は通常出力を含む別の集合を維持します。</summary>
    [TestMethod]
    public void Lr2Registration_ClassifiesPublishedPlacementWithoutChangingScanRoots()
    {
        string directory = NewDirectory(CaseWorkspace);
        try
        {
            string user = Directory.CreateDirectory(Path.Combine(directory, "user")).FullName;
            string missing = Path.Combine(directory, "missing");
            string normal = Directory.CreateDirectory(Path.Combine(directory, "normal")).FullName;
            string additional = Directory.CreateDirectory(Path.Combine(directory, "additional")).FullName;
            string root = Directory.CreateDirectory(Path.Combine(directory, "root-output")).FullName;
            string normalChild = Directory.CreateDirectory(Path.Combine(normal, "child")).FullName;
            string sibling = Directory.CreateDirectory(Path.Combine(directory, "normal2")).FullName;
            Settings settings = TestSettingsFactory.OpenSettings(Path.Combine(directory, "user.config"));
            settings.OperationModeLR2DB = true;
            settings.LR2CustomFolderOutputBaseDir = normal;
            settings.LR2CustomFolderAdditionalOutputBaseDirs = CustomFolderOutputBaseRegistry.SerializeBaseDirectories([additional]);
            settings.LR2CustomFolderOutputBaseDirRootType = root;
            LR2Config xml = TestLr2ConfigFactory.CreateLr2Config(directory, user, missing, normal, normalChild, additional, root, sibling);
            settings.LR2ConfigXmlPath = xml.ConfigFilePath;
            xml.Descendants("path").First().SetAttributeValue("future", "keep");
            xml.Save(xml.ConfigFilePath);
            var owner = new Lr2ConfigOwner(xml);
            var store = new BmsRootRegistrationStore(settings, () => owner);
            CollectionAssert.AreEqual(new[] { user, missing, sibling }, store.CaptureUserRoots().ToArray());
            Lr2SearchRootSnapshot scan = new Lr2SearchRootSnapshotOwner(owner,
                () => BmsLibraryOptionsSnapshot.CreateCurrent(settings).WithLr2Input(owner.Capture())).Capture();
            Assert.IsTrue(scan.Roots.Any(path => Same(path, normal)));
            Assert.IsFalse(scan.Roots.Any(path => Same(path, additional) || Same(path, root)));
            Assert.IsTrue(scan.RequestedRoots.Any(path => Same(path, missing)));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>実XML/configの片側失敗、最新別入力・同値入力の明示再保存を共通保存主体で保証します。UIの候補捕捉と差分終端は既存Settings接続へ分担します。</summary>
    [TestMethod]
    [DataRow("xml-failure")]
    [DataRow("latest-input")]
    [DataRow("same-input")]
    [DataRow("runtime-equal")]
    public void Lr2Registration_ExplicitSaveResavesLatestInputAcrossMediaFailures(string scenario)
    {
        string directory = NewDirectory(CaseWorkspace);
        try
        {
            string original = Directory.CreateDirectory(Path.Combine(directory, "original")).FullName;
            string first = Directory.CreateDirectory(Path.Combine(directory, "first")).FullName;
            string latest = Directory.CreateDirectory(Path.Combine(directory, "latest")).FullName;
            LR2Config xml = TestLr2ConfigFactory.CreateLr2Config(directory, original);
            var document = XDocument.Load(xml.ConfigFilePath);
            document.Root!.Add(new XElement("unknown", "preserved"));
            document.Save(xml.ConfigFilePath);
            string configPath = Path.Combine(directory, "user.config");
            Settings settings = TestSettingsFactory.OpenSettings(configPath);
            settings.OperationModeLR2DB = true;
            settings.LR2ConfigXmlPath = xml.ConfigFilePath;
            settings.BMSInstallDir = original;
            settings.Save();
            var owner = new Lr2ConfigOwner(TestLr2ConfigFactory.Load(xml.ConfigFilePath));
            var store = new BmsRootRegistrationStore(settings, () => owner);
            byte[] originalConfig = File.ReadAllBytes(configPath);
            using (File.Open(scenario == "xml-failure" ? xml.ConfigFilePath : configPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Exception? error = null;
                try { store.SaveUserRoots([first], first); } catch (Exception failure) { error = failure; }
                Assert.IsNotNull(error);
                if (scenario == "xml-failure") { Assert.IsInstanceOfType<IOException>(error); }
                else { Assert.IsInstanceOfType<PortableSettingsException>(error); }
            }
            Assert.AreEqual(original, settings.BMSInstallDir);
            CollectionAssert.AreEqual(new[] { original }, store.CaptureUserRoots().ToArray());
            CollectionAssert.AreEqual(originalConfig, File.ReadAllBytes(configPath));
            CollectionAssert.AreEqual(new[] { scenario == "xml-failure" ? original : first }, ReadRoots(xml.ConfigFilePath));
            settings.Commit((nameof(Settings.StartupSortCachePrewarmPriority), 3));
            settings.TreeViewWidth = 321d; settings.Save();
            byte[] partialConfig = File.ReadAllBytes(configPath);
            byte[] partialXml = File.ReadAllBytes(xml.ConfigFilePath);
            var reopened = new BmsRootRegistrationStore(settings, () => owner);
            CollectionAssert.AreEqual(new[] { original }, reopened.CaptureUserRoots().ToArray());
            CollectionAssert.AreEqual(partialConfig, File.ReadAllBytes(configPath));
            CollectionAssert.AreEqual(partialXml, File.ReadAllBytes(xml.ConfigFilePath));
            CollectionAssert.AreEqual(new[] { scenario == "xml-failure" ? original : first }, new Lr2ConfigOwner(TestLr2ConfigFactory.Load(xml.ConfigFilePath)).Capture().RegisteredRoots.Select(Trim).ToArray());
            string target = scenario == "runtime-equal" ? original : scenario == "same-input" ? first : latest;
            if (scenario == "same-input")
            {
                using (File.Open(xml.ConfigFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                { Assert.ThrowsExactly<IOException>(() => store.SaveUserRoots([target], target)); }
            }
            if (scenario == "runtime-equal")
            {
                using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                { Assert.ThrowsExactly<PortableSettingsException>(() => store.SaveUserRoots([target], target)); }
            }
            store.SaveUserRoots([target], target);
            CollectionAssert.AreEqual(new[] { target }, store.CaptureUserRoots().ToArray());
            CollectionAssert.AreEqual(new[] { target }, ReadRoots(xml.ConfigFilePath));
            Settings fresh = TestSettingsFactory.OpenSettings(configPath);
            Assert.AreEqual(target, fresh.BMSInstallDir);
            Assert.AreEqual(3, fresh.StartupSortCachePrewarmPriority);
            Assert.AreEqual(321d, fresh.TreeViewWidth);
            Assert.AreEqual("preserved", XDocument.Load(xml.ConfigFilePath).Root?.Element("unknown")?.Value);
            // roots-onlyの解除保存は、変更しないuser.configの共有拒否に依存しません。
            using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.Read)) { store.SaveUserRoots([target]); }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>確認済みprefixを元順序の登録・管理先・関連導入先へ限定適用し、未確認suffix・無関係な導入先・他操作の保存済み未公開rootを保持します。サウンドセットディレクトリも配下の綴りだけを直します。保存失敗では通知しません。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void RootSpellingChange_PreservesOtherRegistrationsAndPublishesAfterAllMedia(bool linked, bool relatedInstall)
    {
        string directory = NewDirectory(CaseWorkspace);
        try
        {
            string root = Directory.CreateDirectory(Path.Combine(directory, "MixedSongs")).FullName;
            string before = Path.Combine(directory, "mixedsongs");
            string nested = Path.Combine(before, "MissingChild");
            string missing = Path.Combine(directory, "Missing");
            string unrelated = Path.Combine(before, "UnrelatedInstall");
            string configPath = Path.Combine(directory, "user.config");
            Settings settings = TestSettingsFactory.OpenSettings(configPath);
            settings.OperationModeLR2DB = linked;
            settings.LR2RootPath = directory;
            settings.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize([before, nested, missing]);
            settings.BMSRootPath = before;
            settings.BMSInstallDir = relatedInstall ? before : unrelated;
            settings.LR2CustomFolderOutputBaseDir = Path.Combine(before, "Managed");
            settings.LR2CustomFolderOutputBaseDirRootType = Path.Combine(before, "RootOutput");
            settings.LR2CustomFolderAdditionalOutputBaseDirs = CustomFolderOutputBaseRegistry.SerializeBaseDirectories([Path.Combine(before, "Additional")]);
            string[] soundSets = [Path.Combine(before, "SoundSet"), before + "2", missing];
            settings.SoundSetDirectories = StandaloneBmsRootPathSettings.Serialize(soundSets);
            settings.Save();
            LR2Config xml = TestLr2ConfigFactory.CreateLr2Config(directory, before, nested, missing,
                settings.LR2CustomFolderOutputBaseDir, settings.LR2CustomFolderOutputBaseDirRootType, Path.Combine(before, "Additional"));
            xml.Descendants("path").First().SetAttributeValue("future", "keep");
            xml.Save(xml.ConfigFilePath);
            var owner = new Lr2ConfigOwner(xml);
            var store = new BmsRootRegistrationStore(settings, () => owner);
            BmsLibraryOptionsSnapshot input = (BmsLibraryOptionsSnapshot.CreateCurrent(settings) with { StandaloneBmsRootPaths = store.CaptureStandaloneRoots() })
                .WithLr2Input(linked ? owner.Capture() : null);
            string privateRoot = Path.Combine(directory, "Private");
            if (linked) { owner.SaveRoots(new Lr2RootChange([], [privateRoot]), publish: false); }
            BmsLibraryOptionsSnapshot confirmed = input.WithConfirmedRootPrefixes([before], [root]);
            int notices = 0;
            store.Published += (_, _) => notices++;
            if (linked)
            {
                using (File.Open(owner.ConfigFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                { Assert.ThrowsExactly<IOException>(() => store.SaveRootChanges(input, confirmed)); }
                Assert.AreEqual(0, notices);
                CollectionAssert.AreEqual(new[] { before, nested, missing }, store.CaptureUserRoots().ToArray());
            }
            {
                using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                { Assert.ThrowsExactly<PortableSettingsException>(() => store.SaveRootChanges(input, confirmed)); }
                Assert.AreEqual(0, notices);
                CollectionAssert.AreEqual(new[] { before, nested, missing }, store.CaptureUserRoots().ToArray());
            }
            CollectionAssert.AreEqual(soundSets, store.CaptureSoundSetDirectories().ToArray());
            store.SaveRootChanges(input, confirmed);
            Assert.AreEqual(1, notices);
            CollectionAssert.AreEqual(new[] { Path.Combine(root, "SoundSet"), before + "2", missing }, ReadSoundSets(configPath));
            CollectionAssert.AreEqual(new[] { root, Path.Combine(root, "MissingChild"), missing }, store.CaptureUserRoots().ToArray());
            Assert.AreEqual(relatedInstall ? root : unrelated, settings.BMSInstallDir);
            Settings fresh = TestSettingsFactory.OpenSettings(configPath);
            Assert.AreEqual(Path.Combine(root, "Managed"), fresh.LR2CustomFolderOutputBaseDir);
            Assert.AreEqual(Path.Combine(root, "RootOutput"), fresh.LR2CustomFolderOutputBaseDirRootType);
            Assert.AreEqual(Path.Combine(root, "Additional"), CustomFolderOutputBaseRegistry.DeserializeBaseDirectories(fresh.LR2CustomFolderAdditionalOutputBaseDirs).Single());
            if (linked)
            {
                CollectionAssert.Contains(owner.CaptureSaved().RegisteredRoots.ToArray(), privateRoot);
                Assert.IsFalse(owner.Capture().RegisteredRoots.Contains(privateRoot));
                CollectionAssert.Contains(owner.Capture().RegisteredRoots.ToArray(), Path.Combine(root, "Managed"));
                Assert.AreEqual("keep", (string?)XDocument.Load(owner.ConfigFilePath).Descendants("path").First().Attribute("future"));
            }
            store.Published += (_, _) => throw new InvalidOperationException("notification failure");
            store.SaveUserRoots(store.CaptureUserRoots());
            Assert.AreEqual(2, notices);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>保存だけ成功したBと公開Aを分離し、同所補正A′は公開側だけへ反映します。実providerの読取失敗は公開・通知を止めます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RootSpellingChange_DoesNotReAddReplacedSavedRootOrPublishUnrelatedPlacement(bool readFailure)
    {
        string directory = NewDirectory(CaseWorkspace);
        try
        {
            string before = Path.Combine(directory, "songs");
            string confirmedRoot = Path.Combine(directory, "Songs");
            string other = Path.Combine(directory, "Other");
            string settingsPath = Path.Combine(directory, "user.config");
            Settings settings = TestSettingsFactory.OpenSettings(settingsPath);
            settings.OperationModeLR2DB = true;
            settings.LR2RootPath = directory;
            settings.LR2CustomFolderOutputBaseDir = Path.Combine(before, "Managed");
            settings.Save();
            var applied = CustomFolderOutputSettingsSnapshot.CreateCurrent(settings);
            var owner = new Lr2ConfigOwner(TestLr2ConfigFactory.CreateLr2Config(directory, before, settings.LR2CustomFolderOutputBaseDir));
            owner.SetPlacement(applied);
            var store = new BmsRootRegistrationStore(settings, () => owner, () => applied, placement => applied = placement);
            BmsLibraryOptionsSnapshot input = BmsLibraryOptionsSnapshot.CreateCurrent(settings, applied).WithLr2Input(owner.Capture());
            BmsLibraryOptionsSnapshot confirmed = input.WithConfirmedRootPrefixes([before], [confirmedRoot]);
            owner.SaveRoots(new Lr2RootChange(owner.CaptureSaved().RegisteredRoots, [other]), publish: false);
            settings.Persist((nameof(Settings.LR2CustomFolderOutputBaseDir), Path.Combine(other, "Managed")));
            int notices = 0;
            store.Published += (_, _) => notices++;
            if (readFailure)
            {
                using (File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
                { Assert.ThrowsExactly<PortableSettingsException>(() => store.SaveRootChanges(input, confirmed)); }
            }
            else { store.SaveRootChanges(input, confirmed); }
            CollectionAssert.AreEqual(new[] { other }, owner.CaptureSaved().RegisteredRoots.ToArray());
            CollectionAssert.AreEqual(new[] { other }, ReadRoots(owner.ConfigFilePath));
            string publishedRoot = readFailure ? before : confirmedRoot;
            CollectionAssert.AreEqual(new[] { publishedRoot, Path.Combine(publishedRoot, "Managed") }, owner.Capture().RegisteredRoots.ToArray());
            Assert.AreEqual(Path.Combine(publishedRoot, "Managed"), settings.LR2CustomFolderOutputBaseDir);
            Assert.AreEqual(Path.Combine(publishedRoot, "Managed"), applied.LR2CustomFolderOutputBaseDir);
            Assert.AreEqual(Path.Combine(other, "Managed"), TestSettingsFactory.OpenSettings(settingsPath).LR2CustomFolderOutputBaseDir);
            Assert.AreSame(applied, owner.Capture().Placement);
            Assert.AreEqual(readFailure ? 0 : 1, notices);
        }
        finally { Directory.Delete(directory, true); }
    }

    /// <summary>条件：改名をA→B、B→Cの順に一回で適用する。配下は相対位置を保って最終の移動先へ移り、同名で始まる兄弟は変わらず、重なった登録は一件になり、通知は一回です。該当しない変更は、保存できない状態でも成功し、通知しません。</summary>
    [TestMethod]
    public void SoundSetDirectories_RelocateFollowsOrderedChangesOnce()
    {
        string config = Path.Combine(CaseWorkspace.RootDirectory, "user.config");
        (BmsRootRegistrationStore store, _) = OpenSoundSetStore(config, @"C:\S\A", @"C:\S\A\Child", @"C:\S\A2", @"C:\S\B", @"C:\Other");
        int notices = 0;
        store.SoundSetDirectoriesPublished += (_, _) => notices++;
        store.RelocateSoundSetDirectories([Relocation(@"C:\S\A", @"C:\S\B"), Relocation(@"C:\S\B", @"C:\S\C")]);
        string[] expected = [@"C:\S\C", @"C:\S\C\Child", @"C:\S\A2", @"C:\Other"];
        CollectionAssert.AreEqual(expected, store.CaptureSoundSetDirectories().ToArray());
        CollectionAssert.AreEqual(expected, ReadSoundSets(config));
        Assert.AreEqual(1, notices);
        using (File.Open(config, FileMode.Open, FileAccess.Read, FileShare.Read)) { store.RelocateSoundSetDirectories([Relocation(@"C:\S\Missing", @"C:\S\D")]); }
        Assert.AreEqual(1, notices);
    }

    /// <summary>条件：設定ファイルを保存できない状態で追従する。例外を返し、公開値・保存値・通知は変わりません。</summary>
    [TestMethod]
    public void SoundSetDirectories_SaveFailureKeepsPublishedAndSavedValues()
    {
        string config = Path.Combine(CaseWorkspace.RootDirectory, "user.config");
        (BmsRootRegistrationStore store, _) = OpenSoundSetStore(config, @"C:\S\A");
        int notices = 0;
        store.SoundSetDirectoriesPublished += (_, _) => notices++;
        using (File.Open(config, FileMode.Open, FileAccess.Read, FileShare.Read))
        { Assert.ThrowsExactly<PortableSettingsException>(() => store.RelocateSoundSetDirectories([Relocation(@"C:\S\A", @"C:\S\B")])); }
        CollectionAssert.AreEqual(new[] { @"C:\S\A" }, store.CaptureSoundSetDirectories().ToArray());
        CollectionAssert.AreEqual(new[] { @"C:\S\A" }, ReadSoundSets(config));
        Assert.AreEqual(0, notices);
    }

    /// <summary>条件：画面の追加と操作側の追従が別スレッドで重なり、通知を受けた側が別スレッドの更新を待つ。どの更新も失われず、通知中の更新も完了します。</summary>
    [TestMethod]
    public async Task SoundSetDirectories_ConcurrentUpdatesAreNotLostAndNotificationRunsOutsideGate()
    {
        string config = Path.Combine(CaseWorkspace.RootDirectory, "user.config");
        (BmsRootRegistrationStore store, _) = OpenSoundSetStore(config, @"C:\S\A");
        using var start = new Barrier(2);
        var add = Task.Run(() => { start.SignalAndWait(); for (int i = 0; i < 10; i++) { store.AddSoundSetDirectories([@"C:\Added" + i]); } });
        var relocate = Task.Run(() => { start.SignalAndWait(); for (int i = 0; i < 10; i++) { store.RelocateSoundSetDirectories([Relocation(i == 0 ? @"C:\S\A" : @"C:\S\A" + i, @"C:\S\A" + (i + 1))]); } });
        await Task.WhenAll(add, relocate);
        CollectionAssert.AreEquivalent(Enumerable.Range(0, 10).Select(i => @"C:\Added" + i).Append(@"C:\S\A10").ToArray(), ReadSoundSets(config));

        bool nestedCompleted = false;
        void AddFromAnotherThread(object? sender, EventArgs args)
        {
            store.SoundSetDirectoriesPublished -= AddFromAnotherThread;
            nestedCompleted = Task.Run(() => store.AddSoundSetDirectories([@"C:\Nested"])).Wait(TimeSpan.FromSeconds(30));
        }
        store.SoundSetDirectoriesPublished += AddFromAnotherThread;
        store.RemoveSoundSetDirectory(@"c:\s\a10");
        Assert.IsTrue(nestedCompleted, "通知はゲートの外で行います。");
        CollectionAssert.Contains(ReadSoundSets(config), @"C:\Nested");
        CollectionAssert.DoesNotContain(ReadSoundSets(config), @"C:\S\A10");
    }

    private static (BmsRootRegistrationStore Store, Settings Settings) OpenSoundSetStore(string config, params string[] directories)
    {
        Settings settings = TestSettingsFactory.OpenSettings(config);
        settings.OperationModeLR2DB = false;
        settings.SoundSetDirectories = StandaloneBmsRootPathSettings.Serialize(directories);
        settings.Save();
        return (new BmsRootRegistrationStore(settings, () => null), settings);
    }

    private static LibraryInstallDestinationChange Relocation(string source, string destination)
        => new() { SourceFolderPath = source, DestinationFolderPath = destination };

    private static string[] ReadSoundSets(string config)
        => [.. new BmsRootRegistrationStore(TestSettingsFactory.OpenSettings(config), () => null).CaptureSoundSetDirectories()];

    private static string[] ReadRoots(string path) => TestLr2ConfigFactory.Load(path).GetBMSSearchDirectoriesForChangeTracking().Select(Trim).ToArray();
    private static string Trim(string value) => value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    private static bool Same(string left, string right) => string.Equals(Trim(left), Trim(right), StringComparison.OrdinalIgnoreCase);
    private static string NewDirectory(TestWorkspace workspace)
    {
        string directory = Path.Combine(workspace.RootDirectory, "BmsRootRegistration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
