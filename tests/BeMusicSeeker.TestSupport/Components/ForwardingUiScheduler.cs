using BeMusicSeeker.Models;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>
/// すべての呼出しを、包んだUIスケジューラーへ引数・戻り値・例外を変えずに転送する、テスト用スケジューラーの基底です。
/// </summary>
/// <remarks>
/// 派生型は、保留・拒否・観測など、変える呼出しだけを上書きします。
/// 各メンバーは互いを経由せず直接転送するため、一つを上書きしてもほかの呼出しの動作は変わりません。
/// </remarks>
/// <param name="inner">転送先のスケジューラー。</param>
internal abstract class ForwardingUiScheduler(IUiScheduler inner) : IUiScheduler
{
    /// <summary>転送先のスケジューラーです。</summary>
    protected IUiScheduler Inner { get; } = inner ?? throw new ArgumentNullException(nameof(inner));

    public virtual bool IsAvailable => Inner.IsAvailable;

    public virtual bool CanExecuteInline => Inner.CanExecuteInline;

    public virtual bool CheckAccess() => Inner.CheckAccess();

    public virtual IUiScheduledOperation Schedule(Action action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        => Inner.Schedule(action, priority);

    public virtual void Invoke(Action action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        => Inner.Invoke(action, priority);

    public virtual T Invoke<T>(Func<T> action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        => Inner.Invoke(action, priority);

    public virtual Task InvokeAsync(Action action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        => Inner.InvokeAsync(action, priority);

    public virtual Task InvokeAsync(Func<Task> action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        => Inner.InvokeAsync(action, priority);
}
