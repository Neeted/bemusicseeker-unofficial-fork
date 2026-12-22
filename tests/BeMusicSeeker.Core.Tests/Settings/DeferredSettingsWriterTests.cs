using System.Collections.Concurrent;
using System.Xml.Linq;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class DeferredSettingsWriterTests
{
    /// <summary>時計を進めるだけで、静止後1秒または連続変更の開始後5秒に一組の書込みが開始されます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AutomaticSaveUsesQuietPeriodAndMaximumDelay(bool continuous)
    {
        var clock = new ManualRequestTimeProvider();
        var captured = new List<string[]>();
        var writer = new DeferredSettingsWriter(names =>
        {
            captured.Add(names);
            return () => { };
        }, clock);
        writer.Start(null);
        try
        {
            writer.MarkChanged(["First"]);
            int furtherChanges = continuous ? 6 : 1;
            for (int i = 0; i < furtherChanges; i++)
            {
                clock.Advance(TimeSpan.FromMilliseconds(750));
                writer.MarkChanged(["Second"]);
            }

            clock.Advance(TimeSpan.FromMilliseconds(continuous ? 499 : 999));
            Assert.HasCount(0, captured);
            clock.Advance(TimeSpan.FromMilliseconds(1));
            Assert.HasCount(1, captured);
            CollectionAssert.AreEquivalent(new[] { "First", "Second" }, captured.Single());
            Assert.IsTrue(await writer.FlushAsync());
            Assert.IsFalse(writer.HasPending);
        }
        finally
        {
            await writer.StopAsync(discard: true);
        }
        Assert.AreEqual(0, clock.ActiveTimerCount);
    }

    /// <summary>保存中の同じ設定の再変更は成功後も失敗後も残り、失敗時も再変更の時刻を起点に自動保存します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FlushJoinsCurrentWriteAndKeepsLatestEdit(bool failFirstWrite)
    {
        var clock = new ManualRequestTimeProvider();
        var firstWriteEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var written = new ConcurrentQueue<int>();
        int value = 1;
        int captured = 0;
        var writer = new DeferredSettingsWriter(_ =>
        {
            int current = value;
            int attempt = Interlocked.Increment(ref captured);
            return () =>
            {
                if (attempt == 1)
                {
                    firstWriteEntered.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(10))) { throw new TimeoutException(); }
                    if (failFirstWrite) { throw new IOException("最初の書込みの失敗"); }
                }
                written.Enqueue(current);
            };
        }, clock);
        writer.Start(null);
        try
        {
            writer.MarkChanged(["SameKey"]);
            clock.Advance(TimeSpan.FromSeconds(1));
            await firstWriteEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Task<bool> flush = writer.FlushAsync();
            value = 2;
            writer.MarkChanged(["SameKey"]);
            Assert.IsTrue(writer.HasPending);
            Assert.IsFalse(flush.IsCompleted);
            clock.Advance(TimeSpan.FromMilliseconds(400));
            release.Set();

            Assert.AreEqual(!failFirstWrite, await flush.WaitAsync(TimeSpan.FromSeconds(10)));
            if (failFirstWrite)
            {
                Assert.IsTrue(writer.HasFailure);
                Assert.IsTrue(writer.HasPending);
                clock.Advance(TimeSpan.FromMilliseconds(599));
                Assert.AreEqual(1, Volatile.Read(ref captured));
                clock.Advance(TimeSpan.FromMilliseconds(1));
                Assert.AreEqual(2, Volatile.Read(ref captured));
                Assert.IsTrue(await writer.FlushAsync().WaitAsync(TimeSpan.FromSeconds(10)));
            }

            Assert.AreEqual(2, Volatile.Read(ref captured));
            Assert.IsFalse(writer.HasFailure);
            Assert.IsFalse(writer.HasPending);
            CollectionAssert.AreEqual(failFirstWrite ? new[] { 2 } : new[] { 1, 2 }, written.ToArray());
        }
        finally
        {
            release.Set();
            await writer.StopAsync(discard: true);
        }
    }

    /// <summary>保存に失敗した後は時間の経過だけでは再試行せず、新しい変更を起点に、失敗した差分も含めて保存します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public async Task FailedSaveWaitsForNewChangeThenSavesAllPending(bool explicitSave, bool continuous)
    {
        var clock = new ManualRequestTimeProvider();
        var captured = new List<string[]>();
        using var release = new SemaphoreSlim(0);
        var writer = new DeferredSettingsWriter(names =>
        {
            captured.Add(names);
            bool fail = captured.Count < 3;
            return () =>
            {
                if (!release.Wait(TimeSpan.FromSeconds(10))) { throw new TimeoutException(); }
                if (fail) { throw new IOException("保存の失敗"); }
            };
        }, clock);
        writer.Start(null);

        // 保留中の書込みへ合流してから解放し、合流自体を次の再試行にしません。
        async Task<bool> CompleteCurrentWriteAsync()
        {
            Task<bool> flush = writer.FlushAsync();
            release.Release();
            return await flush.WaitAsync(TimeSpan.FromSeconds(10));
        }

        void AssertWaitingAfterFailure(int expectedCaptures)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.HasCount(expectedCaptures, captured);
            Assert.IsTrue(writer.HasFailure);
            Assert.IsTrue(writer.HasPending);
        }

        try
        {
            writer.MarkChanged(["First"]);
            if (!explicitSave)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                Assert.HasCount(1, captured);
            }
            Assert.IsFalse(await CompleteCurrentWriteAsync());
            AssertWaitingAfterFailure(1);

            writer.MarkChanged(["Second"]);
            for (int i = 0; continuous && i < 6; i++)
            {
                clock.Advance(TimeSpan.FromMilliseconds(750));
                writer.MarkChanged(["Second"]);
            }
            clock.Advance(TimeSpan.FromMilliseconds(continuous ? 499 : 999));
            Assert.HasCount(1, captured);
            clock.Advance(TimeSpan.FromMilliseconds(1));
            Assert.HasCount(2, captured);
            CollectionAssert.AreEquivalent(new[] { "First", "Second" }, captured[1]);
            Assert.IsTrue(writer.HasFailure);
            Assert.IsFalse(await CompleteCurrentWriteAsync());
            AssertWaitingAfterFailure(2);

            writer.MarkChanged(["Third"]);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.HasCount(3, captured);
            CollectionAssert.AreEquivalent(new[] { "First", "Second", "Third" }, captured[2]);
            Assert.IsTrue(writer.HasFailure);
            Assert.IsTrue(await CompleteCurrentWriteAsync());
            Assert.IsFalse(writer.HasFailure);
            Assert.IsFalse(writer.HasPending);
        }
        finally
        {
            release.Release(3);
            await writer.StopAsync(discard: true);
        }
    }

    /// <summary>起動前の通常変更は即時採用し、明示保存まで媒体を更新せず、別の設定窓口の最新値と未知キーを保持します。</summary>
    [TestMethod]
    public async Task DeferredPatchPreservesLatestUnrelatedSettingAndUnknownKey()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, """
            <configuration>
              <userSettings>
                <BeMusicSeeker.Properties.Settings>
                  <setting name="Lang" serializeAs="String"><value>en-US</value></setting>
                  <setting name="FutureKey" serializeAs="String"><value>retain</value></setting>
                </BeMusicSeeker.Properties.Settings>
              </userSettings>
            </configuration>
            """);
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        Assert.IsTrue(settings.ShowNewPackageInstallConfirmMsg);
        Settings other = TestSettingsFactory.OpenSettings(files.Path);
        (string Name, object Value)[] language = [(nameof(Settings.Lang), "fr-FR"), (nameof(Settings.LangDisplayName), "Français")];

        settings.Apply(language);
        Assert.AreEqual("fr-FR", settings.Lang);
        Assert.AreEqual("Français", settings.LangDisplayName);
        Assert.AreEqual("en-US", TestSettingsFactory.OpenSettings(files.Path).Lang);
        other.Commit((nameof(Settings.ShowNewPackageInstallConfirmMsg), false));

        Assert.IsTrue(await settings.Deferred.FlushAsync());
        Settings loaded = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual("fr-FR", loaded.Lang);
        Assert.AreEqual("Français", loaded.LangDisplayName);
        Assert.IsFalse(loaded.ShowNewPackageInstallConfirmMsg);
        Assert.AreEqual("retain", XDocument.Load(files.Path).Descendants("setting")
            .Single(element => (string?)element.Attribute("name") == "FutureKey").Element("value")?.Value);
    }

    /// <summary>実ファイルの置換に失敗しても採用済みの値と元のファイルを保ち、再試行で最新の値だけを保存します。</summary>
    [TestMethod]
    public async Task FailedReplacementPreservesFileAndPersistsLatestValueOnRetry()
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Commit((nameof(Settings.Lang), "en-US"));
        settings.Save();
        byte[] before = File.ReadAllBytes(files.Path);
        settings.Apply((nameof(Settings.Lang), "fr-FR"));
        File.SetAttributes(files.Path, FileAttributes.ReadOnly);
        try
        {
            Assert.IsFalse(await settings.Deferred.FlushAsync());
            Assert.IsTrue(settings.Deferred.HasFailure);
            Assert.AreEqual("fr-FR", settings.Lang);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));
            settings.Apply((nameof(Settings.Lang), "ja-JP"));
            Assert.AreEqual("en-US", TestSettingsFactory.OpenSettings(files.Path).Lang);
        }
        finally
        {
            File.SetAttributes(files.Path, FileAttributes.Normal);
        }

        Assert.IsTrue(await settings.Deferred.FlushAsync());
        Assert.IsFalse(settings.Deferred.HasFailure);
        Assert.AreEqual("ja-JP", TestSettingsFactory.OpenSettings(files.Path).Lang);
        Assert.HasCount(1, Directory.GetFiles(files.Directory));
    }

    /// <summary>終端破棄後の通常変更を保存せず、終了時の履歴と画面状態だけを新しい読取り口へ残します。</summary>
    [TestMethod]
    public async Task DiscardSuppressesLaterNormalWritesButKeepsSessionState()
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Commit((nameof(Settings.Lang), "en-US"));
        settings.Apply((nameof(Settings.Lang), "fr-FR"));
        await settings.Deferred.StopAsync(discard: true);
        settings.Apply((nameof(Settings.Lang), "ja-JP"));
        settings.KeywordSearchHistory = "radix";
        settings.TreeViewWidth = 390;
        settings.SaveSessionState();
        Assert.IsTrue(await settings.Deferred.FlushAsync());

        Settings loaded = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual("en-US", loaded.Lang);
        Assert.AreEqual("radix", loaded.KeywordSearchHistory);
        Assert.AreEqual(390d, loaded.TreeViewWidth);
    }
}
