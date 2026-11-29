using System.Reflection;

namespace BeMusicSeeker.TestSupport.Components.Update;

/// <summary>
/// managed更新ツールの再試行が使う時刻と待機を、このケースの呼出しの流れ（AsyncLocal）だけで仮想化します。
/// 待機は仮想時刻を進めるだけで実時間を待たず、破棄すると元の取得元へ戻ります。期限と待機の値そのものは本番の固定値のままです。
/// </summary>
internal sealed class VirtualRetryClock : IDisposable
{
    private readonly IDisposable scope;

    /// <param name="program">読み込み済みのmanaged更新ツールの<c>Program</c>型です。同じアセンブリの再試行型を反射で見つけます。</param>
    internal VirtualRetryClock(Type program)
    {
        Type retry = program.Assembly.GetType("BeMusicSeeker.Updater.UpdaterFileRetry", throwOnError: true)!;
        MethodInfo use = retry.GetMethod("UseClock", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingMethodException(retry.FullName, "UseClock");
        Func<long> now = () => Now;
        Action<int> sleep = Sleep;
        scope = (IDisposable)use.Invoke(null, [now, sleep])!;
    }

    /// <summary>仮想の現在時刻（ミリ秒）です。</summary>
    internal long Now { get; private set; }

    /// <summary>待機として要求された時間（ミリ秒）の記録です。</summary>
    internal List<int> Sleeps { get; } = [];

    /// <summary>待機が要求され、仮想時刻を進めた直後に呼びます。保持の解除や失敗時点の状態の観測に使います。</summary>
    internal Action<VirtualRetryClock>? OnSleep { get; set; }

    private void Sleep(int milliseconds)
    {
        Sleeps.Add(milliseconds);
        Now += milliseconds;
        OnSleep?.Invoke(this);
    }

    /// <summary>取得元を差し替え前の状態へ戻します。</summary>
    public void Dispose() => scope.Dispose();
}
