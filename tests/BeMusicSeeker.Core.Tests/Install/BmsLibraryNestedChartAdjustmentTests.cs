using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using static BeMusicSeeker.TestSupport.Components.InstallServiceComponentTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class BmsLibraryPackageInstallServiceTests
{
    /// <summary>BGM用の音源を作品直下に置き、0ノートの無効化が移動に優先することを確認します。設定を切ると移動へ進み、可視ノートやLNはRANDOMの別枝にあっても無効化しません。</summary>
    [TestMethod]
    [DataRow("bms", "", true, true, "bmx")]
    [DataRow("bme", "", true, false, "bmx")]
    [DataRow("bml", "", true, true, "bmx")]
    [DataRow("pms", "", true, true, "pmx")]
    [DataRow("bms", "", false, true, "move")]
    [DataRow("bms", "", false, false, "keep")]
    [DataRow("bms", "#00111:01", true, false, "keep")]
    [DataRow("bms", "#RANDOM 2\n#IF 2\n#00111:01\n#ENDIF\n#ENDRANDOM", true, true, "move")]
    [DataRow("bms", "#RANDOM 2\n#IF 2\n#00151:0101\n#ENDIF\n#ENDRANDOM", true, true, "move")]
    public void NestedChartAdjustment_PrioritizesZeroNoteDisable(string extension, string notes, bool disable, bool move, string result)
    {
        WithTemporaryDirectory(root =>
        {
            string parent = CreateBmsFile(root, "parent.bms", "#TITLE Parent\n#BPM 120");
            string child = CreateBmsFile(Path.Combine(root, "sub"), "child." + extension,
                "#TITLE Child\n#BPM 120\n#WAV01 root.wav\n#00101:01\n" + notes);
            File.WriteAllBytes(Path.Combine(root, "root.wav"), [1, 2]);
            byte[] parentBytes = File.ReadAllBytes(parent);
            byte[] childBytes = File.ReadAllBytes(child);

            ApplyNewNestedChartAdjustment(root, disable, move);

            string expectedChild = result switch
            {
                "keep" => child,
                "move" => Path.Combine(root, Path.GetFileName(child)),
                _ => Path.ChangeExtension(child, result)
            };
            CollectionAssert.AreEquivalent(new[] { parent, expectedChild }, Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Where(path => Path.GetFileName(path) != "root.wav").ToArray());
            CollectionAssert.AreEqual(parentBytes, File.ReadAllBytes(parent));
            CollectionAssert.AreEqual(childBytes, File.ReadAllBytes(expectedChild));
        });
    }

    /// <summary>深い子譜面の使用音源が0件から改善する場合に作品直下へ移動します。現位置に使用音源がある場合、使用音源の定義がない場合、親参照や現存する非音源参照を移動で失う場合は元位置を保持します。</summary>
    [TestMethod]
    [DataRow("partial", true)]
    [DataRow("bmson", true)]
    [DataRow("unused-audio", false)]
    [DataRow("no-improvement", false)]
    [DataRow("existing-audio", false)]
    [DataRow("audio-parent", false)]
    [DataRow("preview-parent", false)]
    [DataRow("image-local", false)]
    [DataRow("movie-local", false)]
    [DataRow("stagefile-local", false)]
    [DataRow("banner-local", false)]
    [DataRow("backbmp-local", false)]
    [DataRow("preview-local", false)]
    [DataRow("aux-missing", true)]
    [DataRow("aux-preserved", true)]
    public void NestedChartAdjustment_MovesOnlyWhenAudioImprovesWithoutLosingReferences(string condition, bool moves)
    {
        WithTemporaryDirectory(root =>
        {
            string directory = Path.Combine(root, "middle", "sub");
            Directory.CreateDirectory(directory);
            string parent = CreateBmsFile(root, "parent.bms", "#TITLE Parent\n#BPM 120");
            // 作品の親譜面には自領域の参照を作らず、重要警告が各参照の見送りを代行しない入力にします。
            string body = "#TITLE Child\n#BPM 120\n#WAV01 root.wav\n#WAV02 absent.wav\n#00111:0102\n";
            switch (condition)
            {
                case "unused-audio": body = "#TITLE Child\n#WAV01 root.wav\n"; break;
                case "existing-audio":
                    body += "#WAV03 second-root.wav\n#00101:03\n";
                    File.WriteAllBytes(Path.Combine(directory, "absent.wav"), [3]);
                    File.WriteAllBytes(Path.Combine(root, "second-root.wav"), [4]);
                    break;
                case "audio-parent":
                    body += "#WAV03 ../above.wav\n#00101:03\n";
                    File.WriteAllBytes(Path.Combine(root, "middle", "above.wav"), [4]);
                    break;
                case "preview-parent": body += "#PREVIEW ../above.ogg\n"; break;
                case "image-local": body += "#BMP01 visual.png\n#00104:01\n"; File.WriteAllBytes(Path.Combine(directory, "visual.png"), [5]); break;
                case "movie-local": body += "#BMP01 visual.mp4\n#00104:01\n"; File.WriteAllBytes(Path.Combine(directory, "visual.mp4"), [6]); break;
                case "stagefile-local": body += "#STAGEFILE cover.png\n"; break;
                case "banner-local": body += "#BANNER cover.png\n"; break;
                case "backbmp-local":
                case "aux-missing":
                case "aux-preserved": body += "#BACKBMP cover.png\n"; break;
                case "preview-local": body += "#PREVIEW cover.ogg\n"; File.WriteAllBytes(Path.Combine(directory, "cover.ogg"), [7]); break;
            }
            if (condition is "stagefile-local" or "banner-local" or "backbmp-local" or "aux-preserved")
            {
                File.WriteAllBytes(Path.Combine(directory, "cover.png"), [8]);
            }
            if (condition == "aux-preserved") { File.WriteAllBytes(Path.Combine(root, "cover.png"), [8]); }
            if (condition != "no-improvement") { File.WriteAllBytes(Path.Combine(root, "root.wav"), [1, 2]); }
            string child = CreateBmsFile(directory, "child.bms", body);
            if (condition == "bmson")
            {
                File.Delete(child);
                child = Path.Combine(directory, "child.bmson");
                File.WriteAllText(child, """
                    {"version":"1.0.0","info":{"title":"Child","mode_hint":"beat-7k","init_bpm":120},"sound_channels":[{"name":"root.wav","notes":[{"x":1,"y":0,"l":0,"c":false}]}]}
                    """);
            }
            byte[] original = File.ReadAllBytes(child);

            ApplyNewNestedChartAdjustment(root, disable: condition is "bmson" or "unused-audio", move: true);

            string atRoot = Path.Combine(root, Path.GetFileName(child));
            Assert.AreEqual(moves, File.Exists(atRoot));
            Assert.AreEqual(!moves, File.Exists(child));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(moves ? atRoot : child));
            if (condition == "partial")
            {
                Assert.IsFalse(File.Exists(Path.Combine(root, "middle", Path.GetFileName(child))));
                Assert.IsTrue(File.Exists(parent));
            }
        });
    }

    /// <summary>同じWAV定義を持つ親子で通常の健康度を確認し、整理も現位置と作品直下の代替OGGの実ファイルだけを数えることを確かめます。</summary>
    [TestMethod]
    [DataRow("current-file", 1, 0, false)]
    [DataRow("root-file", 0, 1, true)]
    [DataRow("root-directory", 0, 0, false)]
    public void NestedChartAdjustment_UsesSameAudioAliasesAndFileKindsAsPendingHealth(
        string arrangement, int currentExisting, int rootExisting, bool moves)
    {
        WithTemporaryDirectory(root =>
        {
            const string body = "#BPM 120\n#WAV01 kick.wav\n#00111:01";
            string sub = Path.Combine(root, "sub");
            string parent = CreateBmsFile(root, "parent.bms", "#TITLE Parent\n" + body);
            string child = CreateBmsFile(sub, "child.bms", "#TITLE Child\n" + body);
            string rootOgg = Path.Combine(root, "kick.ogg");
            string currentOgg = Path.Combine(sub, "kick.ogg");
            if (arrangement == "current-file") { File.WriteAllBytes(currentOgg, [1]); }
            else if (arrangement == "root-file")
            {
                Directory.CreateDirectory(currentOgg);
                File.WriteAllBytes(rootOgg, [2]);
            }
            else { Directory.CreateDirectory(rootOgg); }
            byte[] original = File.ReadAllBytes(child);

            foreach ((string path, int existing) in new[] { (child, currentExisting), (parent, rootExisting) })
            {
                var entry = PackageChartEntry.FromPath(path);
                BmsLibraryPackageInstallService.ApplyPendingResourceHealthProjection(entry);
                Assert.AreEqual(1, entry.Chart.ResourceHealthMaintenanceSnapshot.WavFilesDefined, path);
                Assert.AreEqual(existing, entry.Chart.ResourceHealthMaintenanceSnapshot.WavFilesExisting, path);
            }

            ChartPackage package = ApplyNewNestedChartAdjustment(root, disable: false, move: true);

            string destination = Path.Combine(root, "child.bms");
            string expected = moves ? destination : child;
            Assert.IsFalse(File.Exists(moves ? child : destination));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(expected));
            CollectionAssert.AreEquivalent(new[] { parent, expected }, package.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
        });
    }

    /// <summary>通常取込みと自動収集が共有する整理・分類で、不正なファイル名の使用音源を未充足の1件として保持し、もう1件が作品直下で揃えば移動して音源不足の保留対象に分類します。</summary>
    [TestMethod]
    public void NestedChartAdjustment_KeepsInvalidResourceNameMissingWhenAnotherAudioFileImproves()
    {
        WithTemporaryDirectory(root =>
        {
            CreateBmsFile(root, "parent.bms", "#TITLE Parent\n#BPM 120");
            string child = CreateBmsFile(Path.Combine(root, "sub"), "child.bms",
                "#TITLE Child\n#BPM 120\n#WAV01 sound?.wav\n#WAV02 root.wav\n#00111:0102");
            File.WriteAllBytes(Path.Combine(root, "root.wav"), [1]);
            byte[] original = File.ReadAllBytes(child);
            var before = PackageChartEntry.FromPath(child);
            BmsLibraryPackageInstallService.ApplyPendingResourceHealthProjection(before);
            Assert.AreEqual(2, before.Chart.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(0, before.Chart.ResourceHealthMaintenanceSnapshot.WavFilesExisting);

            ChartPackage package = ApplyNewNestedChartAdjustment(root, disable: false, move: true);
            var workflow = new AutoInstallWorkflowResult();
            BmsLibraryPackageInstallService.ClassifyInstallPackages(workflow, [package], null, null,
                requireCompleteUsedResourcesForAutoInstall: false, autoNewInstallMinAudioHealth: 99);

            Assert.AreSame(package, workflow.PendingPackagesToAdd.Single());
            Assert.IsEmpty(workflow.AutoInstallCandidates);
            string destination = Path.Combine(root, "child.bms");
            Assert.IsFalse(File.Exists(child));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(destination));
            ChartFile moved = package.ChartEntries.Single(entry => entry.Chart.Path == destination).Chart;
            Assert.AreEqual(2, moved.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(1, moved.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            Assert.IsTrue(moved.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
        });
    }

    /// <summary>実ファイルの短縮名を、現位置の音源、移動先の音源、子の未使用定義による親子の導入禁止のそれぞれで照合します。短縮名を発行しないボリュームでは同じ参照を欠損として扱います。</summary>
    [TestMethod]
    [DataRow("current")]
    [DataRow("destination")]
    [DataRow("layout")]
    public void NestedChartAdjustment_ResolvesResourceShortNamesAtTheirActualLocation(string location)
    {
        WithTemporaryDirectory(root =>
        {
            string sub = Path.Combine(root, "sub");
            Directory.CreateDirectory(sub);
            string audioDirectory = location == "destination" ? root : sub;
            File.WriteAllBytes(Path.Combine(audioDirectory, "ReferenceTrack.wav"), [1]);
            bool shortNameExists = File.Exists(Path.Combine(audioDirectory, "REFERE~1.WAV"));
            string parentBody = "#TITLE Parent\n#BPM 120";
            string childBody = "#TITLE Child\n#BPM 120\n#WAV01 REFERE~1.WAV\n#00101:01";
            if (location == "layout")
            {
                File.WriteAllBytes(Path.Combine(root, "base.wav"), [2]);
                parentBody += "\n#WAV01 base.wav\n#00111:01";
                childBody = "#TITLE Child\n#BPM 120\n#WAV01 base.wav\n#WAV02 REFERE~1.WAV\n#00111:01";
            }
            string parent = CreateBmsFile(root, "parent.bms", parentBody);
            string child = CreateBmsFile(sub, "child.bms", childBody);
            byte[] original = File.ReadAllBytes(child);

            ChartPackage package = ApplyNewNestedChartAdjustment(root, disable: location == "current", move: true);

            bool disabled = location == "current" && !shortNameExists;
            bool moved = (location == "destination" && shortNameExists) || (location == "layout" && !shortNameExists);
            string atRoot = Path.Combine(root, "child.bms");
            string inactive = Path.ChangeExtension(child, ".bmx");
            Assert.AreEqual(disabled, File.Exists(inactive));
            Assert.AreEqual(moved, File.Exists(atRoot));
            Assert.AreEqual(!disabled && !moved, File.Exists(child));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(disabled ? inactive : moved ? atRoot : child));
            CollectionAssert.AreEquivalent(disabled ? new[] { parent } : new[] { parent, moved ? atRoot : child },
                package.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
        });
    }

    /// <summary>深い元位置でLR2の譜面・資源パス長を超えたBMSを作品直下へ移し、実配置・保守値のパス・互換性フラグ・表示警告が新しい位置に一致することを確認します。</summary>
    [TestMethod]
    public void NestedChartAdjustment_RefreshesLr2PathWarningsAfterMovingToPackageRoot()
    {
        WithTemporaryDirectory(root =>
        {
            CreateBmsFile(root, "parent.bms", "#TITLE Parent\n#BPM 120");
            string deep = Path.Combine(root, new string('a', 128), new string('b', 128));
            string child = CreateBmsFile(deep, "child.bms", "#TITLE Child\n#BPM 120\n#WAV01 root.wav\n#00111:01");
            File.WriteAllBytes(Path.Combine(root, "root.wav"), [1]);
            ChartFile before = PackageChartEntry.FromPath(child).Chart;
            Lr2CompatibilityWarningFlags pathFlags = Lr2CompatibilityWarningFlags.PathTooLong | Lr2CompatibilityWarningFlags.ResourcePathTooLong;
            Assert.AreEqual((int)pathFlags, before.ResourceHealthMaintenanceSnapshot.Lr2WarningFlags);
            Assert.IsTrue(before.Warnings.Any(warning => warning.Kind == ChartWarningKind.Lr2ResourcePathTooLong));

            ChartPackage package = ApplyNewNestedChartAdjustment(root, disable: false, move: true);

            string destination = Path.Combine(root, "child.bms");
            Assert.IsFalse(File.Exists(child));
            Assert.IsTrue(File.Exists(destination));
            ChartFile moved = package.ChartEntries.Single(entry => entry.Chart.Path == destination).Chart;
            Assert.AreEqual(destination, moved.ResourceHealthMaintenanceSnapshot.Path);
            Assert.AreEqual(0, moved.ResourceHealthMaintenanceSnapshot.Lr2WarningFlags);
            Assert.IsFalse(moved.Warnings.Any(warning => warning.Kind is ChartWarningKind.Lr2PathTooLong or ChartWarningKind.Lr2ResourcePathTooLong));
        });
    }

    /// <summary>同名の既存ファイルを上書きせず、実内容が一致する場合は元の重複を除き、異なる場合は連番へ移します。改名と作品直下への移動で既存の衝突規則を保ちます。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void NestedChartAdjustment_ResolvesCollisionByActualContents(bool disable, bool duplicate)
    {
        WithTemporaryDirectory(root =>
        {
            CreateBmsFile(root, "parent.bms", "#TITLE Parent\n#BPM 120");
            string child = CreateBmsFile(Path.Combine(root, "sub"), "child.bms",
                "#TITLE Child\n#BPM 120\n#WAV01 root.wav\n#00101:01\n" + (disable ? "" : "#00111:01"));
            File.WriteAllBytes(Path.Combine(root, "root.wav"), [1, 2]);
            byte[] original = File.ReadAllBytes(child);
            byte[] existing = duplicate ? original : "#TITLE Different\n#BPM 120\n"u8.ToArray();
            string atDestination = disable ? Path.ChangeExtension(child, ".bmx") : Path.Combine(root, "child.bms");
            File.WriteAllBytes(atDestination, existing);
            string numbered = Path.Combine(Path.GetDirectoryName(atDestination) ?? throw new AssertFailedException(),
                "child(1)" + Path.GetExtension(atDestination));

            ApplyNewNestedChartAdjustment(root, disable, move: true);

            Assert.IsFalse(File.Exists(child));
            CollectionAssert.AreEqual(existing, File.ReadAllBytes(atDestination));
            Assert.AreEqual(!duplicate, File.Exists(numbered));
            if (!duplicate) { CollectionAssert.AreEqual(original, File.ReadAllBytes(numbered)); }
        });
    }

    /// <summary>子譜面の移動先が実短縮名で同内容のファイルに当たる場合、有効譜面は長い実名の1項目へ統合し、対象外のバックアップは保って譜面を採番先へ移します。短縮名のない媒体では希望名をそのまま使用します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void NestedChartAdjustment_KeepsDiscoverableChartWhenDestinationIsAShortName(bool existingIsChart)
    {
        WithTemporaryDirectory(root =>
        {
            const string body = "#TITLE Child\n#BPM 120\n#WAV01 kick.wav\n#00111:01";
            const string requestedName = "REFERE~1.BMS";
            string longPath = CreateBmsFile(root, existingIsChart ? "ReferenceChart.bms" : "ReferenceChart.bmsbackup", body);
            string requestedPath = Path.Combine(root, requestedName);
            bool shortNameExists = File.Exists(requestedPath);
            string parent = CreateBmsFile(root, "parent.bms", "#TITLE Parent\n#BPM 120");
            string audio = Path.Combine(root, "kick.wav");
            File.WriteAllBytes(audio, [1]);
            string child = CreateBmsFile(Path.Combine(root, "sub"), requestedName, body);
            byte[] original = File.ReadAllBytes(child);

            ChartPackage package = ApplyNewNestedChartAdjustment(root, disable: false, move: true);

            string destination = requestedPath;
            if (shortNameExists) { destination = existingIsChart ? longPath : Path.Combine(root, "REFERE~1(1).BMS"); }
            string[] expectedFiles = destination == longPath ? [parent, audio, longPath] : [parent, audio, longPath, destination];
            // File.Existsは短縮名からも同じ実体を指すため、実ディレクトリエントリと作品の所属パスを別々に比較します。
            CollectionAssert.AreEquivalent(expectedFiles, Directory.GetFiles(root, "*", SearchOption.AllDirectories));
            string[] expectedCharts = existingIsChart && destination != longPath ? [parent, longPath, destination] : [parent, destination];
            CollectionAssert.AreEquivalent(expectedCharts, package.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
            var rediscovered = new ChartPackage { path = root };
            CollectionAssert.AreEquivalent(expectedCharts, rediscovered.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
            CollectionAssert.AreEqual(original, File.ReadAllBytes(destination));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(longPath));
        });
    }

    /// <summary>排他中の同名ファイルと内容を照合できない場合は失敗を1件報告し、元譜面・既存先・作品の譜面所属を保ちます。連番へ移して照合失敗を隠す誤りを検出します。</summary>
    [TestMethod]
    public void NestedChartAdjustment_ReportsUnreadableCollisionWithoutMovingEitherFile()
    {
        WithTemporaryDirectory(root =>
        {
            string parent = CreateBmsFile(root, "parent.bms", "#TITLE Parent\n#BPM 120");
            string child = CreateBmsFile(Path.Combine(root, "sub"), "child.bms",
                "#TITLE Child\n#BPM 120\n#WAV01 root.wav\n#00101:01");
            string audio = Path.Combine(root, "root.wav");
            File.WriteAllBytes(audio, [1, 2]);
            string atDestination = Path.ChangeExtension(child, ".bmx");
            byte[] original = File.ReadAllBytes(child);
            byte[] existing = "#TITLE Existing\n#BPM 120\n"u8.ToArray();
            File.WriteAllBytes(atDestination, existing);
            var package = new ChartPackage { path = root };
            List<NestedChartAdjustment> adjustments = BmsLibraryPackageInstallService.PlanNestedChartAdjustments(
                package, disableZeroNotes: true, moveToRoot: true, CancellationToken.None);
            Assert.AreEqual(atDestination, adjustments.Single().DestinationPath);
            var errors = new List<Exception>();

            using (File.Open(atDestination, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                BmsLibraryPackageInstallService.ApplyNestedChartAdjustments(package, adjustments, new BmsLibraryLibraryFileOperationsService(),
                    new RealFileMutationService(), new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly), CancellationToken.None, errors.Add);
            }

            Assert.HasCount(1, errors);
            CollectionAssert.AreEquivalent(new[] { parent, child }, package.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
            CollectionAssert.AreEquivalent(new[] { parent, child, atDestination, audio }, Directory.GetFiles(root, "*", SearchOption.AllDirectories));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(child));
            CollectionAssert.AreEqual(existing, File.ReadAllBytes(atDestination));
        });
    }

    private static ChartPackage ApplyNewNestedChartAdjustment(string root, bool disable, bool move)
    {
        var package = new ChartPackage { path = root };
        List<NestedChartAdjustment> adjustments = BmsLibraryPackageInstallService.PlanNestedChartAdjustments(package, disable, move, CancellationToken.None);
        var errors = new List<Exception>();
        BmsLibraryPackageInstallService.ApplyNestedChartAdjustments(package, adjustments, new BmsLibraryLibraryFileOperationsService(),
            new RealFileMutationService(), new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly), CancellationToken.None, errors.Add);
        Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
        return package;
    }
}
