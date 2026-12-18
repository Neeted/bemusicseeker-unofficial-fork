#nullable enable
using System;
using System.Windows;
using System.Windows.Media;
using BeMusicSeeker.Models;
using Ribbit.BMS;

namespace BeMusicSeeker.Views;

/// <summary>DXGI子面へ渡す譜面枠の寸法を、譜面の自然幅と再生設定から測ります。</summary>
public sealed class PlaybackChartViewerSurface : FrameworkElement
{
    private const double LabelSpace = 84;

    /// <summary>beatとkeyboardに表示する判定文字です。</summary>
    public static readonly DependencyProperty GreatLabelProperty = DependencyProperty.Register(
        nameof(GreatLabel), typeof(string), typeof(PlaybackChartViewerSurface),
        new PropertyMetadata(string.Empty));

    /// <summary>PMSに表示する判定文字です。</summary>
    public static readonly DependencyProperty CoolLabelProperty = DependencyProperty.Register(
        nameof(CoolLabel), typeof(string), typeof(PlaybackChartViewerSurface),
        new PropertyMetadata(string.Empty));

    /// <summary>beatとkeyboardに表示する、リソースから取得した判定文字です。</summary>
    public string GreatLabel
    {
        get => (string)GetValue(GreatLabelProperty);
        set => SetValue(GreatLabelProperty, value);
    }

    /// <summary>PMSに表示する、リソースから取得した判定文字です。</summary>
    public string CoolLabel
    {
        get => (string)GetValue(CoolLabelProperty);
        set => SetValue(CoolLabelProperty, value);
    }

    private double naturalLaneWidth;

    /// <summary>パネルから受け取った現在曲の完成済み索引です。</summary>
    internal PlaybackChartViewerData? Data { get; private set; }

    /// <summary>譜面枠の計測に使う現在の表示設定です。</summary>
    internal PlaybackChartViewerSettings Settings { get; private set; } = PlaybackChartViewerSettings.Default;

    /// <summary>表示設定と対になる、自然幅の計測に使った現在曲の鍵配置です。</summary>
    internal PlaybackChartViewerPlacement? Placement { get; private set; }

    /// <summary>採用した鍵配置で索引完成前から幅を決め、曲間だけは前の自然幅を保持します。</summary>
    internal void SetPresentation(PlaybackChartViewerData? data, PlaybackChartViewerSettings settings,
        PlaybackChartViewerPlacement? nextPlacement, bool keepWidth = false)
    {
        if (ReferenceEquals(Data, data) && Settings == settings && ReferenceEquals(Placement, nextPlacement)
            && (keepWidth || nextPlacement is not null || naturalLaneWidth == 0))
        {
            return;
        }

        double previousWidth = NaturalLaneWidth;
        naturalLaneWidth = nextPlacement is { Mode: not PlaybackLaneMode.Unsupported }
            ? new PlaybackChartViewerLanes(nextPlacement, settings).Width
            : keepWidth ? previousWidth : 0;
        Data = data;
        Settings = settings;
        Placement = nextPlacement;
        InvalidateMeasure();
        // 現在の枠に幅を制約されても、自然幅が変われば譜面とBGAの配分を測り直します。
        if (NaturalLaneWidth != previousWidth && VisualTreeHelper.GetParent(this) is FrameworkElement frame
            && VisualTreeHelper.GetParent(frame) is PlaybackChartViewerLayout layout)
        {
            layout.InvalidateMeasure();
        }
    }

    /// <summary>レーンと左右の注記欄を含む幅を求めます。初回の準備中と非対応譜面には7鍵幅を使います。</summary>
    protected override Size MeasureOverride(Size availableSize)
        => new(Math.Min(NaturalLaneWidth + 2 * LabelSpace, availableSize.Width), Math.Min(Settings.Skin.ViewHeight, availableSize.Height));

    private double NaturalLaneWidth => naturalLaneWidth != 0 ? naturalLaneWidth
        : 4 * Settings.Skin.KeyWidth + 3 * Settings.Skin.BlackKeyWidth + Settings.Skin.ScratchWidth + 9 * Settings.Skin.LaneLineThickness;
}
