using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.SelectedChartResourceHealthWorkflowOwnerTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>
/// 選択した譜面の資源警告の無視指定の所有者を確かめます。
/// 再スキャンの進捗・取消・読込み失敗の案内は共有の再スキャン所有者（<c>MaintenanceRescanWorkflowOwnerTests</c>）が担います。
/// </summary>
[TestClass]
public sealed class SelectedChartResourceHealthWorkflowOwnerTests
{
    /// <summary>無視・解除の要求値を保存へ渡し、保存失敗後に再試行や成功への代替を行う誤りを検出します。</summary>
    [TestMethod]
    public void SetWarningsIgnored_PassesUnsetAndDoesNotFallbackAfterFailure()
    {
        var store = new RecordingStore();
        var owner = new SelectedChartResourceHealthWorkflowOwner(
            () => UninitializedBmsLibrary.Create(),
            new RecordingDialogService(),
            store, new ChartFileOperationSynchronizer());

        SelectedChartResourceHealthWorkflowResult ignored = owner.SetWarningsIgnored(CreateRequest());
        SelectedChartResourceHealthWorkflowResult unignored = owner.SetWarningsIgnored(CreateRequest(), unset: true);

        Assert.IsTrue(ignored.Succeeded);
        Assert.IsTrue(unignored.Succeeded);
        CollectionAssert.AreEqual(new[] { false, true }, store.UnsetValues);

        store.Failure = new IOException("warning persistence failed");
        SelectedChartResourceHealthWorkflowResult failed = owner.SetWarningsIgnored(CreateRequest());

        Assert.IsFalse(failed.Succeeded);
        Assert.IsNotNull(failed.Failure);
        CollectionAssert.AreEqual(new[] { false, true, false }, store.UnsetValues);
    }

    private static ChartResourceHealthRequest CreateRequest()
    {
        ChartOperationTarget target = new(
            CreateChart(@"C:\Songs\resource-health.bms"),
            null,
            ChartOperationSourceScope.Library,
            isOwned: true,
            isPending: false,
            isPlaylistMissing: false,
            ChartOperationCapabilities.RunResourceHealthCheck);
        Assert.IsTrue(ChartResourceHealthRequest.TryCreate([target], out ChartResourceHealthRequest request));
        return request;
    }

    private static ChartFile CreateChart(string path)
    {
        return new ChartFile(ChartFileKind.Bms, path, "resource-health-hash", null, "Title", "Title", "Artist", "Genre", "Folder", string.Empty, string.Empty, null, null, null);
    }

    private sealed class RecordingStore : ISelectedChartResourceHealthStore
    {
        internal Exception Failure { get; set; } = null!;

        internal List<bool> UnsetValues { get; } = [];

        public void SetChartResourceWarningsIgnored(
            BMSLibrary library,
            IReadOnlyList<ChartFile> charts,
            bool unset, LibraryFileMutationCapability capability)
        {
            UnsetValues.Add(unset);
            if (Failure != null)
            {
                throw Failure;
            }
        }
    }
}
