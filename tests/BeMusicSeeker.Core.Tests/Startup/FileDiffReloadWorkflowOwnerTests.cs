using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class FileDiffReloadWorkflowOwnerTests
{
    /// <summary>
    /// 差分で確定した出力基点を同じ要求・生存権限で反映し、局所出力の終端まで参照を開始せず、参照の終端まで結果を返しません。
    /// </summary>
    [TestMethod]
    public async Task ReloadAsync_AwaitsLocalOutputThenReferencesWithAcceptedRequest()
    {
        var outputTerminal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var referencesEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var referencesTerminal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var admission = new ChartFileOperationSynchronizer();
        Assert.IsTrue(admission.TryEnter(out IDisposable lease));
        using IDisposable acceptedLease = lease;
        using LibraryFileMutationCapability capability = admission.CreateMutationCapability(lease);
        var request = new FileDiffReloadRequest("ReloadFileDiff", capability);
        var fileResult = new LibraryFileInitializationResult
        {
            CatalogFullyApplied = true,
            NormalOutputBasePathChange = ("previous", "current")
        };
        var owner = new FileDiffReloadWorkflowOwner(
            actualRequest =>
            {
                Assert.AreSame(request, actualRequest);
                return Task.FromResult(fileResult);
            },
            (actualRequest, pathChange) =>
            {
                Assert.AreSame(request, actualRequest);
                Assert.AreSame(capability, actualRequest.Capability);
                Assert.AreEqual(("previous", "current"), pathChange);
                return outputTerminal.Task;
            },
            () =>
            {
                referencesEntered.SetResult();
                return referencesTerminal.Task;
            });

        Task<LibraryFileInitializationResult> operation = owner.ReloadAsync(request);
        try
        {
            Assert.IsFalse(operation.IsCompleted);
            Assert.IsFalse(referencesEntered.Task.IsCompleted);
            capability.Validate(admission);
            outputTerminal.SetResult();
            Assert.AreSame(referencesEntered.Task, await Task.WhenAny(referencesEntered.Task, operation));
            Assert.IsFalse(operation.IsCompleted);
            capability.Validate(admission);
            referencesTerminal.SetResult();

            Assert.AreSame(fileResult, await operation);
            capability.Validate(admission);
        }
        finally
        {
            outputTerminal.TrySetResult();
            referencesTerminal.TrySetResult();
            await operation;
        }
    }

    /// <summary>差分再読込みの失敗・取消で局所出力や参照を開始せず、同じ例外を返します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReloadAsync_FileFailureOrCancellationStopsLaterStages(bool cancelled)
    {
        Exception failure = cancelled ? new OperationCanceledException("file diff cancelled") : new IOException("file diff failed");
        var owner = new FileDiffReloadWorkflowOwner(
            _ => Task.FromException<LibraryFileInitializationResult>(failure),
            (_, _) => throw new AssertFailedException("差分確定前に出力基点を反映しました。"),
            () => throw new AssertFailedException("差分確定前に参照を反映しました。"));

        await AssertOriginalFailureAsync(owner.ReloadAsync(new("ReloadFileDiff")), failure);
    }

    /// <summary>確定した出力基点の反映で失敗・取消になれば、参照を開始せず同じ例外を返します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReloadAsync_OutputFailureOrCancellationStopsReferences(bool cancelled)
    {
        Exception failure = cancelled ? new OperationCanceledException("local output cancelled") : new IOException("local output failed");
        var input = new LibraryFileInitializationResult
        {
            CatalogFullyApplied = true,
            NormalOutputBasePathChange = ("previous", "current")
        };
        var owner = new FileDiffReloadWorkflowOwner(
            _ => Task.FromResult(input),
            (_, _) => Task.FromException(failure),
            () => throw new AssertFailedException("出力の失敗後に参照を反映しました。"));

        await AssertOriginalFailureAsync(owner.ReloadAsync(new("ReloadFileDiff")), failure);
    }

    /// <summary>参照反映で失敗・取消になれば、出力反映の終端後に同じ例外を返します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReloadAsync_ReferenceFailureOrCancellationFollowsLocalOutput(bool cancelled)
    {
        Exception failure = cancelled ? new OperationCanceledException("references cancelled") : new IOException("references failed");
        var input = new LibraryFileInitializationResult
        {
            CatalogFullyApplied = true,
            NormalOutputBasePathChange = ("previous", "current")
        };
        bool outputApplied = false;
        var owner = new FileDiffReloadWorkflowOwner(
            _ => Task.FromResult(input),
            (_, _) =>
            {
                outputApplied = true;
                return Task.CompletedTask;
            },
            () =>
            {
                Assert.IsTrue(outputApplied);
                return Task.FromException(failure);
            });

        await AssertOriginalFailureAsync(owner.ReloadAsync(new("ReloadFileDiff")), failure);
    }

    /// <summary>非反映と保護付き部分解除はいずれも参照を反映し、確定した出力基点だけを反映して収束可否は未完了に保ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReloadAsync_PartialResultReflectsConfirmedOutputChangeAndKeepsConvergenceClosed(bool changedOutputBase)
    {
        var input = new LibraryFileInitializationResult
        {
            NormalOutputBasePathChange = changedOutputBase ? ("previous", "current") : null
        };
        var events = new List<string>();
        var owner = new FileDiffReloadWorkflowOwner(
            _ => Task.FromResult(input),
            (_, _) =>
            {
                events.Add("output");
                return Task.CompletedTask;
            },
            () =>
            {
                events.Add("references");
                return Task.CompletedTask;
            });

        LibraryFileInitializationResult result = await owner.ReloadAsync(new("protected_root_change"));

        CollectionAssert.AreEqual(changedOutputBase ? new[] { "output", "references" } : new[] { "references" }, events);
        Assert.AreSame(input, result);
        Assert.IsFalse(result.CatalogFullyApplied);
    }

    /// <summary>差分・局所出力・参照の依存が欠落した構築を拒否します。</summary>
    [TestMethod]
    public void Constructor_RejectsMissingStageDependencies()
    {
        Assert.ThrowsExactly<ArgumentNullException>(
            () => new FileDiffReloadWorkflowOwner(null, (_, _) => Task.CompletedTask, () => Task.CompletedTask));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => new FileDiffReloadWorkflowOwner(_ => Task.FromResult(new LibraryFileInitializationResult()), null, () => Task.CompletedTask));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => new FileDiffReloadWorkflowOwner(_ => Task.FromResult(new LibraryFileInitializationResult()), (_, _) => Task.CompletedTask, null));
    }

    private static async Task AssertOriginalFailureAsync(Task operation, Exception failure)
    {
        Exception thrown = failure is OperationCanceledException
            ? await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => operation)
            : await Assert.ThrowsExactlyAsync<IOException>(() => operation);
        Assert.AreSame(failure, thrown);
    }
}
