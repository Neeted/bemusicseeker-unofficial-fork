using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>一つの譜面を読み込んで得た項目、発見専用のPREVIEW、読取り・解析の失敗です。</summary>
internal sealed record PackageChartReadResult(PackageChartEntry Entry, ChartResourceReference? Preview, Exception Failure);

/// <summary>発見の判定を逐次のまま保ち、判定が必要とする譜面の読取りと解析だけを先に並列で進めます。</summary>
/// <remarks>
/// 各譜面は、先読みのスレッドか <see cref="Read"/> の呼出元のどちらか一方だけが一回読みます。呼出元は未着手の譜面を待たずに自分で読むため、
/// 取消で先読みが止まっても待ち続けません。同時に保持する譜面の本文は、先読みのスレッド数と呼出元の分までです。
/// </remarks>
internal sealed class PackageChartReadAhead : IDisposable
{
    /// <summary>先読みの最大の並列度です。解析の一時的な確保が多く、増やしてもメモリ回収の待ちで伸びません。</summary>
    private const int MaxWorkerDegree = 4;

    private readonly Func<ChartFileSnapshot, ChartFile> fixedEncodingSource;

    private readonly CancellationToken token;

    private readonly Slot[] slots;

    private readonly Dictionary<string, Slot> slotsByPath;

    private readonly SemaphoreSlim readerGate;

    private readonly Task[] workers;

    private int nextSlot = -1;

    private volatile bool stopping;

    /// <param name="paths">判定が読む順の譜面のパスです。同じ表記の重複は一回だけ先読みします。</param>
    /// <param name="fixedEncodingSource">固定した文字コードの取得元です。複数のスレッドから同時に呼ぶため、構築後に変更しない情報だけを引く必要があります。</param>
    /// <param name="token">取消後は新しい譜面の先読みを始めません。</param>
    internal PackageChartReadAhead(IEnumerable<string> paths, Func<ChartFileSnapshot, ChartFile> fixedEncodingSource, CancellationToken token)
    {
        this.fixedEncodingSource = fixedEncodingSource;
        this.token = token;
        slots = [.. paths.Distinct(StringComparer.Ordinal).Select(path => new Slot(path))];
        slotsByPath = slots.ToDictionary(slot => slot.Path, StringComparer.Ordinal);
        readerGate = new SemaphoreSlim(ChartFileReadPipelinePolicy.ResolveReaderDegree(Environment.ProcessorCount, slots.Length));
        int workerDegree = slots.Length <= 1 ? 0
            : Math.Min(slots.Length, ChartFileReadPipelinePolicy.ResolveCpuWorkerDegree(Environment.ProcessorCount, MaxWorkerDegree));
        workers = [.. Enumerable.Range(0, workerDegree).Select(_ => BlockingPipelineStage.Start(ReadRemaining))];
    }

    /// <summary>譜面の読込み結果を返します。先読み済みならその結果、処理中なら完了を待った結果、未着手なら呼出元で読んだ結果です。</summary>
    internal PackageChartReadResult Read(string path)
    {
        if (!slotsByPath.TryGetValue(path, out Slot slot)) { return ReadChart(path); }
        if (slot.TryClaim()) { slot.Run(ReadChart); }
        return slot.WaitResult();
    }

    /// <summary>新しい先読みを止め、処理中の譜面が終わるまで待ちます。</summary>
    public void Dispose()
    {
        stopping = true;
        Task.WaitAll(workers);
        readerGate.Dispose();
    }

    private void ReadRemaining()
    {
        while (!stopping && !token.IsCancellationRequested)
        {
            int index = Interlocked.Increment(ref nextSlot);
            if (index >= slots.Length) { return; }
            Slot slot = slots[index];
            if (slot.TryClaim()) { slot.Run(ReadChart); }
        }
    }

    private PackageChartReadResult ReadChart(string path)
    {
        var entry = PackageChartEntry.FromPath(path, out ChartResourceReference? preview, out Exception failure, fixedEncodingSource, ReadBuffer);
        return new PackageChartReadResult(entry, preview, failure);
    }

    private ChartFileReadBuffer ReadBuffer(string path)
    {
        readerGate.Wait();
        try { return ChartFileContentReader.ReadBuffer(path); }
        finally { readerGate.Release(); }
    }

    private sealed class Slot(string path)
    {
        private readonly TaskCompletionSource<PackageChartReadResult> completion = new();

        private int claimed;

        internal string Path { get; } = path;

        internal bool TryClaim() => Interlocked.Exchange(ref claimed, 1) == 0;

        /// <summary>着手した側が一度だけ読みます。通常の失敗は結果に含まれ、想定外の例外も保持して、結果を待つ側を止めたままにしません。</summary>
        internal void Run(Func<string, PackageChartReadResult> read)
        {
            try { completion.SetResult(read(Path)); }
            catch (Exception exception) { completion.SetException(exception); }
        }

        internal PackageChartReadResult WaitResult() => completion.Task.GetAwaiter().GetResult();
    }
}
