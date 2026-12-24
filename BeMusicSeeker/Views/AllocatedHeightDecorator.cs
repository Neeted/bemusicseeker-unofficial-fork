#nullable enable
using System.Windows;
using System.Windows.Controls;

namespace BeMusicSeeker.Views;

/// <summary>
/// 子を割り当てられた高さで測定・配置し、子が必要とする高さを親へ伝えない枠です。比率（<c>*</c>）の行の高さを、比率と下限だけで決めるために使います。
/// </summary>
/// <remarks>
/// <see cref="Grid"/> は、比率の行でも内容の必要な高さを配置時の下限にします。内容が行を満たすと、配置の丸めで行の合計が親の高さを1物理px超えることがあり、
/// <see cref="GridSplitter"/> はドラッグ中の合計の変化を検出して移動を取り消します。必要な高さを0と伝えると、行の合計が親の高さから変わりません。
/// </remarks>
public sealed class AllocatedHeightDecorator : Decorator
{
    /// <summary>子を割り当てられた高さで測り、幅だけを必要な寸法として返します。</summary>
    /// <param name="constraint">親が割り当てる寸法。</param>
    /// <returns>子の幅と、高さ0。</returns>
    protected override Size MeasureOverride(Size constraint) => new(base.MeasureOverride(constraint).Width, 0d);
}
