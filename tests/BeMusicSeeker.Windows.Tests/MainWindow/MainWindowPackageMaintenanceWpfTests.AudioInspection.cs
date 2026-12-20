using System.Windows.Automation;
using System.Windows.Controls;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using static BeMusicSeeker.TestSupport.Components.SelectedChartAudioConversionWorkflowOwnerTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class MainWindowPackageMaintenanceWpfTests
{
    /// <summary>各候補一覧の実メニューはSELECTでなく選択行の診断を非モーダルで開く。同等・失敗・非同等を全量で区別し、TSVと元の判定を変えない。</summary>
    [TestMethod]
    [DataRow("duplicate")]
    [DataRow("split")]
    [DataRow("audio")]
    public void AudioInspectionMenuUsesSelectedRowsWithoutChangingTsv(string kind)
    {
        var dialogs = new RecordingDialogService(new EventLog());
        RunDuplicateSelectionFixture((scope, viewModel, window, library, charts, navigation) =>
        {
            scope.PrepareForOwnedPresentation(window);
            _ = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
            MainWindowPresentationTestHarness.ShowCompiledContent(scope, viewModel, window);
            window.AudioInspectionWindows.PrepareWindowForShow = scope.PrepareForOwnedPresentation;
            bool audio = kind == "audio";
            string selectedFolder;
            string tsvBefore;
            Func<string?> readTsv;
            ChartFile[] expectedCharts;
            var table = (CustomTableView)window.FindName(audio ? "customTableAudioDuplicateCandidates" : "customTableDuplicateCandidates");
            if (audio)
            {
                CreateAudioDuplicatePair(charts[0].Directory);
                CreateAudioDuplicatePair(charts[1].Directory);
                SelectAudioDuplicateCandidateListNode(viewModel, (TreeViewItem)window.FindName("treeViewItemSearchAudioDuplicate"));
                AudioDuplicateCandidateListOwner list = viewModel.AudioDuplicateCandidateList;
                AudioDuplicateCandidateRow[] rows = [.. list.RowSet];
                Assert.IsTrue(rows.Length >= 2);
                AudioDuplicateCandidateRow selected = rows[0];
                selectedFolder = selected.Path;
                expectedCharts = [.. selected.State.Group.ChartFiles];
                list.WriteVerifications([new(selected.State.Group, new AudioDuplicateFolderInspection(
                    AudioDuplicateInspectionStage.Caution, [], ["a", "y", "z"], ["a"], InspectionPairs(selectedFolder)))]);
                list.SetSelectOfRows([rows[1]], selected: true);
                table.SelectRowsByPredicate(item => item is AudioDuplicateCandidateRow r && r.Path == selectedFolder);
                readTsv = () => list.BuildInspectionDetailsTsv(list.RowSet.Where(r => r.Path == selectedFolder));
            }
            else
            {
                if (kind == "split")
                {
                    SetSplitPairsIndex(library, charts);
                    SelectSplitPlacementCandidateList(viewModel, (TreeViewItem)window.FindName("treeViewItemSearchSplitPlacement"), searchFirst: true);
                }
                else
                {
                    var root = (TreeViewItem)window.FindName("treeViewItemSearchDuplicated");
                    SelectCandidateListAndAwaitView(viewModel, navigation, RealizeCandidateListNode(root));
                }
                DuplicateMergeCandidateListOwner list = viewModel.DisplayedCandidateList;
                DuplicateMergeCandidateRow[] rows = [.. list.RowSet];
                DuplicateMergeCandidateRow selected = rows[0];
                selectedFolder = selected.State.KeepFolder;
                expectedCharts = [.. selected.State.Group.ChartFiles];
                list.WriteVerifications([new(selected.State.Group, new DuplicateMergeVerificationResult(
                    DuplicateMergeVerificationStage.Caution, [], WavOggCollisionNames: ["a", "y", "z"],
                    AudioPairDiagnostics: InspectionPairs(selectedFolder)))]);
                list.SetSelectOfRows([rows.First(item => !ReferenceEquals(item.State, selected.State))], selected: true);
                table.SelectRowsByPredicate(item => item is DuplicateMergeCandidateRow r && ReferenceEquals(r.State, selected.State));
                readTsv = () => list.BuildInspectionDetailsTsv(list.RowSet.Where(r => ReferenceEquals(r.State, selected.State)));
            }
            tsvBefore = readTsv() ?? throw new AssertFailedException("選択行に診断のTSVが必要です。");
            StringAssert.Contains(tsvBefore, "\ta\t");
            string menuKey = audio ? "audioDuplicateCandidateContextMenu" : "duplicateCandidateContextMenu";
            string itemId = audio ? "ShowAudioDuplicateInspectionDetails" : "ShowDuplicateInspectionDetails";
            var menu = (ContextMenu)window.FindResource(menuKey);
            MenuItem open = menu.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == itemId);
            Assert.IsTrue(menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, Resources.Duplicate_merge_candidate_copy_details)));

            ChartFileOperationSynchronizer admission = MainWindowViewModelTestFactory.GetComposition(viewModel).OperationAdmission;
            Assert.IsTrue(admission.TryEnter(out IDisposable? existing)); // 通常の所有者を止めて復号しないことも確かめる。
            try
            {
                AwaitHandler(() => RaiseMenuClick(open), "material detail menu");
                DuplicateAudioInspectionWindow detail = window.AudioInspectionWindows.ActiveWindow ?? throw new AssertFailedException("詳細窓が開きません。");
                try
                {
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(detail.WorkCompletion, "material preparation");
                    Assert.AreSame(window, detail.Owner);
                    Assert.IsTrue(window.IsEnabled);
                    var grid = (DataGrid)detail.FindName("pairs");
                    DuplicateAudioInspectionWindow.PairRow[] actual = grid.Items.Cast<DuplicateAudioInspectionWindow.PairRow>().ToArray();
                    CollectionAssert.AreEqual(new[] { "z", "y", "a" }, actual.Select(row => row.Name).ToArray());
                    Assert.IsTrue(actual.All(row => row.Folder == selectedFolder));
                    StringAssert.Contains(actual[0].Result, Resources.Duplicate_merge_candidate_audio_result_non_equivalent);
                    Assert.IsFalse(actual[1].IsNonEquivalent, "読取り失敗を非同等の判定に変えない。");
                    var list = (ListBox)detail.FindName("charts");
                    CollectionAssert.AreEquivalent(expectedCharts.Select(c => c.Path).ToArray(),
                        list.Items.Cast<DuplicateAudioInspectionWindow.ChartRow>().Select(r => r.Path).ToArray());
                    Assert.AreEqual(tsvBefore, readTsv(), "窓の並べ替えはTSVの従来順に干渉しない。");
                    Assert.IsTrue(admission.IsActive, "別操作の受付を解放しない。");
                }
                finally
                {
                    detail.Close();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(detail.WorkCompletion, "detail close");
                }
            }
            finally { existing?.Dispose(); }
        }, dialogService: dialogs, rootFileEnumerator: new FastRootFileEnumerator());
    }

    private static DuplicateMergeAudioPairDiagnostic[] InspectionPairs(string folder)
    {
        DuplicateMergeAudioPairDiagnostic Make(string stem, DuplicateMergeAudioPairResult status, DuplicateMergeAudioPairReason reason)
            => new(stem, folder, stem + ".wav", folder, stem + ".ogg",
                new DuplicateMergeAudioPairMeasurement(status, reason, DuplicateMergeAudioQualityHints.None,
                    default, default, null, null, null));
        return [
            Make("a", DuplicateMergeAudioPairResult.Equivalent, DuplicateMergeAudioPairReason.None),
            Make("y", DuplicateMergeAudioPairResult.ReadFailure, DuplicateMergeAudioPairReason.None),
            Make("z", DuplicateMergeAudioPairResult.NonEquivalent, DuplicateMergeAudioPairReason.Volume)
        ];
    }
}
