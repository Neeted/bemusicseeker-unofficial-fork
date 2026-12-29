#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using BeMusicSeeker.Models;
using BeMusicSeeker.ViewModels;
using Ribbit.BMS;

namespace BeMusicSeeker.Views;

/// <summary>配置表示欄の選択欄に並べる、元鍵番号の配置の一項目です。</summary>
/// <param name="Keys">左から順の元鍵番号です。</param>
/// <param name="IsColored">鍵番号で色分けして表示するかです。</param>
public sealed record PlaybackKeyChoice(IReadOnlyList<int> Keys, bool IsColored)
{
    /// <summary>表示・保存と同じ書式の数列を返します。</summary>
    /// <remarks>選択欄は、項目の自動化名とキー入力による項目の検索にこの文字列を使います。</remarks>
    public override string ToString() => PlaybackChartViewerSideSettings.FormatSequence([.. Keys]);
}

/// <summary>再生設定のポップアップで、内蔵プレイヤーの表示設定を一項目ずつ確定します。</summary>
public partial class PlaybackChartViewerSettingsEditor : UserControl
{
    private static readonly PlaybackChartViewerArrangement[] ArrangementChoices =
    [
        PlaybackChartViewerArrangement.Normal, PlaybackChartViewerArrangement.Mirror, PlaybackChartViewerArrangement.Random,
        PlaybackChartViewerArrangement.RotationalRandom, PlaybackChartViewerArrangement.Random2356,
        PlaybackChartViewerArrangement.Split1P, PlaybackChartViewerArrangement.Split2P, PlaybackChartViewerArrangement.Numeric,
    ];

    private static readonly PlaybackSkinMode[] SkinModes = Enum.GetValues<PlaybackSkinMode>();

    private static readonly (PlaybackChartViewerJudgmentSkin Skin, string Resource)[] BeatJudgments =
    [
        (PlaybackChartViewerJudgmentSkin.Standard, nameof(Properties.Resources.Playback_viewer_skin_standard)),
        (PlaybackChartViewerJudgmentSkin.Default, nameof(Properties.Resources.Playback_viewer_skin_default)),
        (PlaybackChartViewerJudgmentSkin.DefaultStatic, nameof(Properties.Resources.Playback_viewer_skin_default_static)),
        (PlaybackChartViewerJudgmentSkin.Tricolor, nameof(Properties.Resources.Playback_viewer_skin_tricolor)),
        (PlaybackChartViewerJudgmentSkin.TricolorStatic, nameof(Properties.Resources.Playback_viewer_skin_tricolor_static)),
    ];

    private static readonly (PlaybackChartViewerJudgmentSkin Skin, string Resource)[] PmsJudgments =
    [
        (PlaybackChartViewerJudgmentSkin.Default, nameof(Properties.Resources.Playback_viewer_skin_default)),
    ];

    private static readonly (PlaybackChartViewerNoteSkin Skin, string Resource)[] BeatNotes =
    [
        (PlaybackChartViewerNoteSkin.Default, nameof(Properties.Resources.Playback_viewer_skin_default)),
        (PlaybackChartViewerNoteSkin.Simple, nameof(Properties.Resources.Playback_viewer_skin_simple)),
        (PlaybackChartViewerNoteSkin.Pastel, nameof(Properties.Resources.Playback_viewer_skin_pastel)),
        (PlaybackChartViewerNoteSkin.Light, nameof(Properties.Resources.Playback_viewer_skin_light)),
    ];

    private static readonly (PlaybackChartViewerNoteSkin Skin, string Resource)[] PmsNotes =
    [
        (PlaybackChartViewerNoteSkin.Pop, nameof(Properties.Resources.Playback_viewer_pop)),
        (PlaybackChartViewerNoteSkin.PopStatic, nameof(Properties.Resources.Playback_viewer_pop_static)),
        (PlaybackChartViewerNoteSkin.PmsBeat, nameof(Properties.Resources.Playback_viewer_pms_beat)),
        (PlaybackChartViewerNoteSkin.PmsBeatPulse, nameof(Properties.Resources.Playback_viewer_pms_beat_pulse)),
        (PlaybackChartViewerNoteSkin.PmsSimple, nameof(Properties.Resources.Playback_viewer_pms_skin_simple)),
        (PlaybackChartViewerNoteSkin.Default, nameof(Properties.Resources.Playback_viewer_pms_skin_beat_default)),
        (PlaybackChartViewerNoteSkin.Simple, nameof(Properties.Resources.Playback_viewer_pms_skin_beat_simple)),
        (PlaybackChartViewerNoteSkin.Pastel, nameof(Properties.Resources.Playback_viewer_pms_skin_beat_pastel)),
        (PlaybackChartViewerNoteSkin.Light, nameof(Properties.Resources.Playback_viewer_pms_skin_beat_light)),
    ];

    private PlaybackSkinMode editing = PlaybackSkinMode.Keys7;
    private readonly List<Action<PlaybackViewerPreferences>> updateFields = [];
    private readonly List<Action<bool>> updateSides = [];
    private bool updating;
    private PlaybackViewerPlayback? playback;
    private PlaybackChartViewerPlacement? placement;

    /// <summary>数値の入力と確定、即時に確定する選択肢を接続します。</summary>
    public PlaybackChartViewerSettingsEditor()
    {
        InitializeComponent();
        AddSkinNumber(KeyWidth, chart => chart.KeyWidth, (chart, value) => chart with { KeyWidth = value });
        AddSkinNumber(BlackKeyWidth, chart => chart.BlackKeyWidth, (chart, value) => chart with { BlackKeyWidth = value });
        AddSkinNumber(ScratchWidth, chart => chart.ScratchWidth, (chart, value) => chart with { ScratchWidth = value });
        AddSkinNumber(NoteWidthPercent, chart => chart.NoteWidthPercent, (chart, value) => chart with { NoteWidthPercent = value });
        AddSkinNumber(NoteThickness, chart => chart.NoteThickness, (chart, value) => chart with { NoteThickness = value });
        AddSkinNumber(LaneLineThickness, chart => chart.LaneLineThickness, (chart, value) => chart with { LaneLineThickness = value });
        AddSkinNumber(LaneBackgroundIntensity, chart => chart.LaneBackgroundIntensity, (chart, value) => chart with { LaneBackgroundIntensity = value });
        AddSkinNumber(LaneLineIntensity, chart => chart.LaneLineIntensity, (chart, value) => chart with { LaneLineIntensity = value });
        AddSkinNumber(BeatDoubleGap, chart => chart.BeatDoubleGap, (chart, value) => chart with { BeatDoubleGap = value });
        AddSkinNumber(BombDiameter, chart => chart.BombDiameter, (chart, value) => chart with { BombDiameter = value });
        AddSkinNumber(KeyBeamLength, chart => chart.KeyBeamLength, (chart, value) => chart with { KeyBeamLength = value });
        AddSkinNumber(JudgmentOffsetY, chart => chart.JudgmentOffsetY, (chart, value) => chart with { JudgmentOffsetY = value });
        AddSkinNumber(JudgmentScalePercent, chart => chart.JudgmentScalePercent, (chart, value) => chart with { JudgmentScalePercent = value });
        AddSkinNumber(MeasureLineThickness, chart => chart.MeasureLineThickness, (chart, value) => chart with { MeasureLineThickness = value });
        AddSkinNumber(MeasureLineOpacity, chart => chart.MeasureLineOpacity, (chart, value) => chart with { MeasureLineOpacity = value });
        AddSkinNumber(EventLineThickness, chart => chart.EventLineThickness, (chart, value) => chart with { EventLineThickness = value });
        AddSkinNumber(JudgmentLineThickness, chart => chart.JudgmentLineThickness, (chart, value) => chart with { JudgmentLineThickness = value });
        AddSkinNumber(ViewHeight, chart => chart.ViewHeight, (chart, value) => chart with { ViewHeight = value });
        AddCoverPercent();
        AddSkinNumber(LiftDip, chart => chart.LiftDip, (chart, value) => chart with { LiftDip = value });
        AddPreferenceNumber(GameTravelMilliseconds, preferences => preferences.Chart.GameTravelMilliseconds,
            (preferences, value) => preferences with { Chart = preferences.Chart with { GameTravelMilliseconds = value } });
        AddGreenNumber();
        AddPreferenceNumber(TimePixelsPerSecond, preferences => preferences.Chart.TimePixelsPerSecond,
            (preferences, value) => preferences with { Chart = preferences.Chart with { TimePixelsPerSecond = value } });
        AddPreferenceNumber(BeatPixelsPerBeat, preferences => preferences.Chart.BeatPixelsPerBeat,
            (preferences, value) => preferences with { Chart = preferences.Chart with { BeatPixelsPerBeat = value } });
        AddPreferenceNumber(OuterBackgroundTransparency, preferences => preferences.OuterBackgroundTransparency,
            (preferences, value) => preferences with { OuterBackgroundTransparency = value });
        AddToggle(viewerShowSpeedLines, preferences => preferences.ShowSpeedLines, (preferences, value) => preferences with { ShowSpeedLines = value });
        AddToggle(viewerShowBga, preferences => preferences.ShowBga, (preferences, value) => preferences with { ShowBga = value });
        AddSkinToggle(ShowMeasureNumbers, chart => chart.ShowMeasureNumbers, (chart, value) => chart with { ShowMeasureNumbers = value });
        AddSkinToggle(ShowBpm, chart => chart.ShowBpm, (chart, value) => chart with { ShowBpm = value });
        AddSkinToggle(ShowScroll, chart => chart.ShowScroll, (chart, value) => chart with { ShowScroll = value });
        AddSkinToggle(ShowStop, chart => chart.ShowStop, (chart, value) => chart with { ShowStop = value });
        AddSkinToggle(ShowInvisible, chart => chart.ShowInvisible, (chart, value) => chart with { ShowInvisible = value });
        AddToggle(FlipDouble, preferences => preferences.Chart.FlipDouble,
            (preferences, value) => preferences with { Chart = preferences.Chart with { FlipDouble = value } });
        AddSkinToggle(HighlightHeldLong, chart => chart.HighlightHeldLong, (chart, value) => chart with { HighlightHeldLong = value });
        AddSkinToggle(ShowHitExplosion, chart => chart.ShowHitExplosion, (chart, value) => chart with { ShowHitExplosion = value });
        AddSkinToggle(ShowKeyBeam, chart => chart.ShowKeyBeam, (chart, value) => chart with { ShowKeyBeam = value });
        AddSkinToggle(ShowLongKeyBeam, chart => chart.ShowLongKeyBeam, (chart, value) => chart with { ShowLongKeyBeam = value });
        AddSkinToggle(ShowJudgmentText, chart => chart.ShowJudgmentText, (chart, value) => chart with { ShowJudgmentText = value });
        AddSkinToggle(FlashJudgmentLine, chart => chart.FlashJudgmentLine, (chart, value) => chart with { FlashJudgmentLine = value });
        AddSkinToggle(ShowHitGlow, chart => chart.ShowHitGlow, (chart, value) => chart with { ShowHitGlow = value });

        AddChoice(ViewerMode, [PlaybackChartViewerMode.Game, PlaybackChartViewerMode.Time, PlaybackChartViewerMode.Beat],
            preferences => preferences.Chart.Mode, (preferences, value) => preferences with { Chart = preferences.Chart with { Mode = value } });
        AddChoice(ViewerDrawStyle, [PlaybackChartViewerDrawStyle.Standard, PlaybackChartViewerDrawStyle.OpenLr2, PlaybackChartViewerDrawStyle.Bmz],
            preferences => preferences.Chart.DrawStyle, (preferences, value) => preferences with { Chart = preferences.Chart with { DrawStyle = value } });
        AddChoice(SeekDisplay, [PlaybackViewerSeekDisplay.Standard, PlaybackViewerSeekDisplay.Density],
            preferences => preferences.SeekDisplay, (preferences, value) => preferences with { SeekDisplay = value });
        AddChoice(BgaAspectRatio, [PlaybackViewerBgaAspect.Square, PlaybackViewerBgaAspect.Widescreen],
            preferences => preferences.BgaAspect, (preferences, value) => preferences with { BgaAspect = value });
        AddChoice(BgaPosition, [PlaybackViewerBgaPosition.Right, PlaybackViewerBgaPosition.Left],
            preferences => preferences.BgaPosition, (preferences, value) => preferences with { BgaPosition = value });
        AddChoice(ReferenceBpm,
            [PlaybackChartViewerReferenceBpm.Main, PlaybackChartViewerReferenceBpm.Start, PlaybackChartViewerReferenceBpm.Maximum,
                PlaybackChartViewerReferenceBpm.Minimum, PlaybackChartViewerReferenceBpm.Off],
            preferences => preferences.Chart.ReferenceBpm, (preferences, value) => preferences with { Chart = preferences.Chart with { ReferenceBpm = value } });
        AddChoice(Playside, [PlaybackChartViewerPlayside.P1, PlaybackChartViewerPlayside.P2],
            preferences => preferences.Chart.Playside, (preferences, value) => preferences with { Chart = preferences.Chart with { Playside = value } });
        SkinMode.SelectionChanged += (_, args) =>
        {
            if (updating || SkinMode.SelectedIndex < 0 || !ReferenceEquals(args.OriginalSource, SkinMode)) { return; }
            editing = SkinModes[SkinMode.SelectedIndex];
            RefreshFields();
        };
        AddSkinChoice(NoteSkin, BeatNotes, PmsNotes, skin => skin.NoteSkin, (skin, value) => skin with { NoteSkin = value });
        AddSkinChoice<PlaybackChartViewerCoverSkin>(CoverSkin,
            [
                (PlaybackChartViewerCoverSkin.Default, nameof(Properties.Resources.Playback_viewer_skin_default)),
                (PlaybackChartViewerCoverSkin.Gray, nameof(Properties.Resources.Playback_viewer_cover_gray)),
                (PlaybackChartViewerCoverSkin.Black, nameof(Properties.Resources.Playback_viewer_cover_black)),
            ],
            [(PlaybackChartViewerCoverSkin.Default, nameof(Properties.Resources.Playback_viewer_skin_default))],
            skin => skin.CoverSkin, (skin, value) => skin with { CoverSkin = value });
        AddSkinChoice(JudgmentSkin, BeatJudgments, PmsJudgments, skin => skin.JudgmentSkin, (skin, value) => skin with { JudgmentSkin = value });
        updateFields.Add(UpdateSkinFields);
        AddChoice(HitExplosionSkin, [PlaybackChartViewerHitExplosionSkin.Standard, PlaybackChartViewerHitExplosionSkin.Ninth],
            preferences => preferences.Skins[editing].HitExplosionSkin,
            (preferences, value) => preferences.WithSkin(editing, preferences.Skins[editing] with { HitExplosionSkin = value }));
        AddChoice(HeldLongExplosionSkin, [PlaybackChartViewerHeldLongExplosionSkin.None, PlaybackChartViewerHeldLongExplosionSkin.SmogStar],
            preferences => preferences.Skins[editing].HeldLongExplosionSkin,
            (preferences, value) => preferences.WithSkin(editing, preferences.Skins[editing] with { HeldLongExplosionSkin = value }));
        BmsTimingMode.SelectionChanged += (_, args) =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || BmsTimingMode.SelectedIndex < 0
                || !ReferenceEquals(args.OriginalSource, BmsTimingMode))
            {
                return;
            }

            panel.CommitViewerBmsTimingMode(BmsTimingMode.SelectedIndex == 1 ? BmsPlaybackTimingMode.Lr2 : BmsPlaybackTimingMode.Standard);
            RefreshFields();
        };
        AddArrangement(LeftArrangement, isRight: false);
        AddArrangement(RightArrangement, isRight: true);
        AddSide(isRight: false, LeftReroll, LeftNumeric, LeftOrder, LeftSequence, LeftKeys, LeftRotation, LeftSplit, LeftSplitFirst, LeftSplitSecond);
        AddSide(isRight: true, RightReroll, RightNumeric, RightOrder, RightSequence, RightKeys, RightRotation, RightSplit, RightSplitFirst, RightSplitSecond);
        DataContextChanged += (_, _) => RefreshFields(resetSequenceEdits: true);
        IsVisibleChanged += (_, args) =>
        {
            if (args.NewValue is true) { RefreshFields(resetSequenceEdits: true); }
        };
    }

    /// <summary>スキン欄の一行分の高さです。外側のメニューが、スキン欄の高さを行数で決めるために使います。</summary>
    internal double SkinRowPitch
    {
        get
        {
            if (SkinSettingsItems.Children.Count == 0 || SkinSettingsItems.Children[0] is not FrameworkElement first) { return 0; }
            // DesiredSizeは行の余白を含む、実際の行ピッチです。
            return first.DesiredSize.Height;
        }
    }

    /// <summary>採用した再生・鍵配置と、同じ曲で描画方式を選択できるかを受け取ります。</summary>
    internal void SetPlayback(PlaybackViewerPlayback? current, PlaybackChartViewerPlacement? currentPlacement, bool canChooseDrawStyle)
    {
        ViewerDrawStyle.IsEnabled = canChooseDrawStyle;
        bool samePlayback = ReferenceEquals(playback, current);
        if (samePlayback && ReferenceEquals(placement, currentPlacement)) { return; }
        // 曲替え中の直接入力やIMEの確定を次の編集枠に送らない。再抽選は同じ再生なので編集先を保つ。
        if (!samePlayback)
        {
            updating = true;
            LeftOrder.CancelDrag();
            RightOrder.CancelDrag();
            if (SkinSettingsItems.IsKeyboardFocusWithin)
            {
                SkinMode.Focus();
            }
            if (currentPlacement is not null && PlaybackViewerSkins.For(currentPlacement.Mode) is { } mode)
            {
                editing = mode;
            }
            updating = false;
        }
        playback = current;
        placement = currentPlacement;
        RefreshFields(resetSequenceEdits: !samePlayback);
    }

    /// <summary>これから開く内蔵設定の内容を、最初の幅・高さの測定に間に合うよう揃えます。外部方式では配置を要求しません。</summary>
    internal void PrepareForOpening() => RefreshFields(resetSequenceEdits: true, opening: true);

    /// <summary>フォーカスの位置によらず、編集中の鍵順ドラッグがあれば取り消します。</summary>
    /// <returns>取り消したドラッグがあった場合は真です。</returns>
    internal bool TryCancelKeyOrderDrag() => LeftOrder.CancelDrag() | RightOrder.CancelDrag();

    private void UpdateSkinFields(PlaybackViewerPreferences preferences)
    {
        GameTravelRow.Visibility = preferences.Chart.Mode == PlaybackChartViewerMode.Game ? Visibility.Visible : Visibility.Collapsed;
        TimeTravelRow.Visibility = preferences.Chart.Mode == PlaybackChartViewerMode.Time ? Visibility.Visible : Visibility.Collapsed;
        BeatTravelRow.Visibility = preferences.Chart.Mode == PlaybackChartViewerMode.Beat ? Visibility.Visible : Visibility.Collapsed;
        SkinMode.SelectedIndex = Array.IndexOf(SkinModes, editing);
        bool pms = editing == PlaybackSkinMode.Keys9;
        ScratchCell.Visibility = KeyWidthLabel.Visibility = BlackKeyWidthLabel.Visibility = pms ? Visibility.Collapsed : Visibility.Visible;
        ShowLongKeyBeam.Visibility = FlashJudgmentLine.Visibility = KeyWidthPmsLabel.Visibility = BlackKeyWidthPmsLabel.Visibility = pms ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddSkinChoice<T>(ComboBox combo, (T Skin, string Resource)[] beat, (T Skin, string Resource)[] pms,
        Func<PlaybackViewerSkin, T> read, Func<PlaybackViewerSkin, T, PlaybackViewerSkin> edit) where T : struct, Enum
    {
        (T Skin, string Resource)[]? displayed = null;
        updateFields.Add(preferences =>
        {
            (T Skin, string Resource)[] choices = editing == PlaybackSkinMode.Keys9 ? pms : beat;
            if (displayed != choices)
            {
                displayed = choices;
                combo.Items.Clear();
                foreach ((T Skin, string Resource) choice in choices)
                {
                    var item = new ComboBoxItem { Tag = choice.Skin };
                    item.SetBinding(ContentControl.ContentProperty, new Binding($"{nameof(ResourceService.Resources)}.{choice.Resource}")
                    {
                        Source = ResourceService.Current,
                        Mode = BindingMode.OneWay,
                    });
                    combo.Items.Add(item);
                }
            }
            combo.SelectedIndex = Array.FindIndex(choices, option => option.Skin.Equals(read(preferences.Skins[editing])));
        });
        combo.SelectionChanged += (_, args) =>
        {
            if (updating || !ReferenceEquals(args.OriginalSource, combo) || combo.SelectedItem is not ComboBoxItem { Tag: T value }
                || DataContext is not PlaybackPanelViewModel panel) { return; }
            PlaybackViewerPreferences preferences = panel.ViewerPreferences;
            panel.CommitViewerPreferences(preferences.WithSkin(editing, edit(preferences.Skins[editing], value)));
            RefreshFields();
        };
    }

    private void AddArrangement(ComboBox combo, bool isRight)
    {
        updateFields.Add(preferences =>
            combo.SelectedIndex = Array.IndexOf(ArrangementChoices, (isRight ? preferences.Chart.Right : preferences.Chart.Left).Arrangement));
        combo.SelectionChanged += (_, args) =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || combo.SelectedIndex < 0 || !ReferenceEquals(args.OriginalSource, combo))
            {
                return;
            }

            panel.CommitViewerArrangement(playback, isRight, ArrangementChoices[combo.SelectedIndex]);
            RefreshFields();
        };
    }

    private void AddSide(bool isRight, Button reroll, DockPanel numeric, PlaybackKeyOrderEditor order, TextBox sequence, PlaybackKeyArrangementView keys,
        ComboBox rotation, StackPanel split, ComboBox first, ComboBox second)
    {
        var display = PlaybackChartViewerArrangementDisplay.Create(null, PlaybackChartViewerSettings.Default, isRight);
        updateSides.Add(UpdateSide);

        void UpdateSide(bool resetSequenceEdit)
        {
            if (DataContext is not PlaybackPanelViewModel panel || panel.GetViewerArrangementDisplay(playback, isRight) is not { } current) { return; }
            PlaybackChartViewerArrangementDisplay previous = display;
            display = current;
            PlaybackChartViewerArrangementContent content = display.Content;
            // 再抽選はRANDOM系で抽選できる鍵数のときだけ表示し、他の方式では枠も残さない。
            reroll.Visibility = PlaybackChartViewerPlacement.CanRandomize(display.Arrangement, display.KeyCount) ? Visibility.Visible : Visibility.Collapsed;
            reroll.IsEnabled = display.CanReroll;
            numeric.Visibility = content == PlaybackChartViewerArrangementContent.Numeric ? Visibility.Visible : Visibility.Collapsed;
            // 24鍵は並べ替え欄が長いため、数列欄をその下に置く。
            DockPanel.SetDock(order, display.KeyCount > 9 ? Dock.Top : Dock.Left);
            order.Margin = display.KeyCount > 9 ? new Thickness(0, 0, 0, 2) : new Thickness(0, 0, 4, 0);
            order.IsColored = display.HasKeyColors;
            if (content == PlaybackChartViewerArrangementContent.Numeric) { order.Keys = display.Keys; }
            keys.Visibility = content == PlaybackChartViewerArrangementContent.ReadOnly ? Visibility.Visible : Visibility.Collapsed;
            rotation.Visibility = content == PlaybackChartViewerArrangementContent.Rotation ? Visibility.Visible : Visibility.Collapsed;
            split.Visibility = content == PlaybackChartViewerArrangementContent.Split ? Visibility.Visible : Visibility.Collapsed;
            // 通常の再表示では、編集中の側の方式・鍵数・確定順が同じなら下書きを保つ。
            if (resetSequenceEdit || display.Arrangement != previous.Arrangement || display.KeyCount != previous.KeyCount || display.Sequence != previous.Sequence)
            {
                sequence.Text = display.Sequence;
            }
            keys.IsColored = display.IsColored;
            keys.Keys = display.Keys;
            SetChoices(rotation, display.RotationChoices, display.IsColored);
            rotation.IsEnabled = display.CanSelect;
            rotation.SelectedIndex = display.RotationIndex;
            SetChoices(first, display.FirstSplitChoices, display.IsColored);
            SetChoices(second, display.SecondSplitChoices, display.IsColored);
            first.IsEnabled = second.IsEnabled = display.CanSelect;
            first.SelectedIndex = display.FirstSplitIndex;
            second.SelectedIndex = display.SecondSplitIndex;
            string black = Properties.Resources.Playback_viewer_split_black;
            string white = Properties.Resources.Playback_viewer_split_white;
            AutomationProperties.SetName(first, display.FirstSplitIsBlack ? black : white);
            AutomationProperties.SetName(second, display.FirstSplitIsBlack ? white : black);
        }

        void CommitSequence(string candidate)
        {
            if (updating || numeric.Visibility != Visibility.Visible || DataContext is not PlaybackPanelViewModel panel)
            {
                return;
            }

            panel.CommitViewerSequence(playback, isRight, candidate);
            // フォーカスの離脱では保存だけを終え、既に隠れた欄は次に表示するときに揃える。
            if (!numeric.IsVisible || !panel.CanControlPlaybackSession) { return; }
            // 再生前・SP右・不正入力では実配置の変更通知が来ない。入力元によらず、この側だけを確定値に揃える。
            updating = true;
            UpdateSide(resetSequenceEdit: true);
            updating = false;
        }

        sequence.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                CommitSequence(sequence.Text);
            }
        };
        sequence.LostFocus += (_, _) => CommitSequence(sequence.Text);
        sequence.LostKeyboardFocus += (_, _) => CommitSequence(sequence.Text);
        order.OrderCommitted += arranged => CommitSequence(PlaybackChartViewerSideSettings.FormatSequence(arranged));
        reroll.Click += (_, _) =>
        {
            if (!updating && reroll.IsEnabled && DataContext is PlaybackPanelViewModel panel)
            {
                panel.RerollViewerArrangement(playback, isRight);
                // 再生前の保持値の変更は配置の通知を伴わないため、ここで表示し直す。
                RefreshFields();
            }
        };
        rotation.SelectionChanged += (_, args) =>
        {
            if (updating || !ReferenceEquals(args.OriginalSource, rotation) || rotation.SelectedIndex < 0 || rotation.SelectedIndex >= display.RotationChoices.Count
                || DataContext is not PlaybackPanelViewModel panel)
            {
                return;
            }

            panel.SelectViewerArrangement(playback, isRight, display.RotationChoices[rotation.SelectedIndex]);
            RefreshFields();
        };
        first.SelectionChanged += (_, args) => SelectSplit(args, first, firstSelect: true);
        second.SelectionChanged += (_, args) => SelectSplit(args, second, firstSelect: false);

        void SelectSplit(SelectionChangedEventArgs args, ComboBox choice, bool firstSelect)
        {
            IReadOnlyList<int[]> choices = firstSelect ? display.FirstSplitChoices : display.SecondSplitChoices;
            if (updating || !ReferenceEquals(args.OriginalSource, choice) || choice.SelectedIndex < 0 || choice.SelectedIndex >= choices.Count
                || display.Current.Count == 0 || DataContext is not PlaybackPanelViewModel panel)
            {
                return;
            }

            int[] keys7 = display.WithSplitChoice([.. display.Current], firstSelect, choices[choice.SelectedIndex]);
            panel.SelectViewerArrangement(playback, isRight, keys7);
            RefreshFields();
        }
    }

    // 選択欄の項目は、鍵数と色分けが同じなら作り直さず、選択だけを更新する。
    private static void SetChoices(ComboBox combo, IReadOnlyList<int[]> choices, bool colored)
    {
        string signature = choices.Count == 0 ? "" : $"{choices.Count}:{colored}:{string.Join(',', choices[0])}:{string.Join(',', choices[^1])}";
        if ((combo.Tag as string ?? "") == signature) { return; }
        combo.Tag = signature;
        combo.ItemsSource = choices.Select(keys => new PlaybackKeyChoice(keys, colored)).ToList();
    }

    private void AddChoice<T>(ComboBox combo, T[] values, Func<PlaybackViewerPreferences, T> read,
        Func<PlaybackViewerPreferences, T, PlaybackViewerPreferences> edit) where T : struct, Enum
    {
        updateFields.Add(preferences => combo.SelectedIndex = Array.IndexOf(values, read(preferences)));
        combo.SelectionChanged += (_, args) =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || combo.SelectedIndex < 0 || !ReferenceEquals(args.OriginalSource, combo))
            {
                return;
            }

            if (combo.IsEnabled)
            {
                panel.CommitViewerPreferences(edit(panel.ViewerPreferences, values[combo.SelectedIndex]));
            }
            RefreshFields();
        };
    }

    // 緑数字は保存せず、保存したミリ秒から表示する。確定した整数だけをミリ秒へ換算して保存する。
    private void AddGreenNumber()
    {
        TextBox input = GreenNumber.TextEditor;
        // 見える見出しを持たないため、フォーカスを受ける入力欄そのものに、表示言語へ追随する名前を付ける。
        input.SetBinding(AutomationProperties.NameProperty, new Binding($"{nameof(ResourceService.Resources)}.{nameof(Properties.Resources.Playback_viewer_green_number)}")
        {
            Source = ResourceService.Current,
            Mode = BindingMode.OneWay,
        });
        string shown = "";
        updateFields.Add(preferences =>
        {
            shown = PlaybackChartViewerGreenNumber.FromMilliseconds(preferences.Chart.GameTravelMilliseconds).ToString(CultureInfo.CurrentCulture);
            input.Text = shown;
        });

        bool TryReadGreen(out int value) => int.TryParse(input.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value);

        void CommitGreen()
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel) { return; }
            // 表示から変えていない確定では、保存したミリ秒を換算し直さない。
            if (input.Text != shown && TryReadGreen(out int green)
                && PlaybackChartViewerGreenNumber.TryToMilliseconds(green, out double milliseconds))
            {
                PlaybackViewerPreferences preferences = panel.ViewerPreferences;
                panel.CommitViewerPreferences(preferences with { Chart = preferences.Chart with { GameTravelMilliseconds = milliseconds } });
            }

            ApplyFields(panel.ViewerPreferences);
        }

        GreenNumber.StepRequested += direction =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || !TryReadGreen(out int green)) { return; }
            if (PlaybackChartViewerGreenNumber.TryToMilliseconds(green + direction, out double milliseconds))
            {
                PlaybackViewerPreferences preferences = panel.ViewerPreferences;
                panel.CommitViewerPreferences(preferences with { Chart = preferences.Chart with { GameTravelMilliseconds = milliseconds } });
            }

            ApplyFields(panel.ViewerPreferences);
        };
        ConnectNumberCommit(input, CommitGreen);
    }

    private void AddCoverPercent()
    {
        TextBox input = CoverPercent.TextEditor;
        AutomationProperties.SetLabeledBy(input, CoverPercentLabel);
        updateFields.Add(preferences =>
            input.Text = (preferences.Skins[editing].CoverPermille / 10m).ToString("F1", CultureInfo.CurrentCulture));

        void CommitCover(int direction)
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel) { return; }
            const NumberStyles format = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite
                | NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if (decimal.TryParse(input.Text, format, CultureInfo.CurrentCulture, out decimal percent) && percent is >= 0 and <= 100)
            {
                decimal entered = percent * 10;
                decimal next = entered + direction;
                // 表示の0.1%を保存値の1と対応させ、入力の丸めや範囲外からの増減で別の値を採用しない。
                if (entered == decimal.Truncate(entered) && next is >= 0 and <= 1000)
                {
                    PlaybackViewerPreferences preferences = panel.ViewerPreferences;
                    panel.CommitViewerPreferences(preferences.WithSkin(editing, preferences.Skins[editing] with { CoverPermille = (int)next }));
                }
            }
            ApplyFields(panel.ViewerPreferences);
        }

        CoverPercent.StepRequested += CommitCover;
        ConnectNumberCommit(input, () => CommitCover(0));
    }

    private void AddSkinNumber(PlaybackViewerNumberInput numberInput, Func<PlaybackViewerSkin, double> read,
        Func<PlaybackViewerSkin, double, PlaybackViewerSkin> edit)
        => AddPreferenceNumber(numberInput, preferences => read(preferences.Skins[editing]),
            (preferences, value) => preferences.WithSkin(editing, edit(preferences.Skins[editing], value)));

    private void AddPreferenceNumber(PlaybackViewerNumberInput numberInput, Func<PlaybackViewerPreferences, double> read,
        Func<PlaybackViewerPreferences, double, PlaybackViewerPreferences> edit)
    {
        TextBox input = numberInput.TextEditor;
        updateFields.Add(preferences => input.Text = read(preferences).ToString(CultureInfo.CurrentCulture));
        bool TryReadNumber(out double value) =>
            double.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);

        void CommitNumber()
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel) { return; }
            PlaybackViewerPreferences preferences = panel.ViewerPreferences;
            if (TryReadNumber(out double value))
            {
                panel.CommitViewerPreferences(edit(preferences, value));
            }
            // 同じ設定を別の形で見せる欄（ミリ秒と緑数字）も、直ちに保存値へ追随させる。
            ApplyFields(panel.ViewerPreferences);
        }

        numberInput.StepRequested += direction =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || !TryReadNumber(out double value))
            {
                return;
            }

            PlaybackViewerPreferences preferences = panel.ViewerPreferences;
            PlaybackViewerPreferences entered = edit(preferences, value);
            PlaybackViewerPreferences candidate = edit(preferences, value + direction);
            if (entered != entered.Normalize() || candidate != candidate.Normalize())
            {
                return;
            }

            panel.CommitViewerPreferences(candidate);
            ApplyFields(panel.ViewerPreferences);
        };
        ConnectNumberCommit(input, CommitNumber);
    }

    private static void ConnectNumberCommit(TextBox input, Action commit)
    {
        input.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                commit();
            }
        };
        input.LostFocus += (_, _) => commit();
        input.LostKeyboardFocus += (_, _) => commit();
    }

    private void AddSkinToggle(CheckBox input, Func<PlaybackViewerSkin, bool> read,
        Func<PlaybackViewerSkin, bool, PlaybackViewerSkin> edit)
    {
        AddToggle(input, preferences => read(preferences.Skins[editing]),
            (preferences, value) => preferences.WithSkin(editing, edit(preferences.Skins[editing], value)));
    }

    private void AddToggle(CheckBox input, Func<PlaybackViewerPreferences, bool> read,
        Func<PlaybackViewerPreferences, bool, PlaybackViewerPreferences> edit)
    {
        updateFields.Add(preferences => input.IsChecked = read(preferences));
        RoutedEventHandler commit = (_, _) =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || input.IsChecked is not bool isChecked) { return; }
            PlaybackViewerPreferences preferences = panel.ViewerPreferences;
            panel.CommitViewerPreferences(edit(preferences, isChecked));
            updating = true;
            input.IsChecked = read(panel.ViewerPreferences);
            updating = false;
        };
        input.Checked += commit;
        input.Unchecked += commit;
    }

    private void ResetClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not PlaybackPanelViewModel panel) { return; }
        panel.CommitViewerPreferences(panel.ViewerPreferences.WithSkin(editing, PlaybackViewerPreferences.Default.Skins[editing]));
        RefreshFields();
    }

    private void ApplyFields(PlaybackViewerPreferences preferences)
    {
        bool wasUpdating = updating;
        updating = true;
        foreach (Action<PlaybackViewerPreferences> update in updateFields)
        {
            update(preferences);
        }
        updating = wasUpdating;
    }

    private void RefreshFields(bool resetSequenceEdits = false, bool opening = false)
    {
        // データの接続やReadyだけで非表示の側まで抽選しない。開く直前の測定だけは実際の表示内容を必要とする。
        if (DataContext is not PlaybackPanelViewModel { CanControlPlaybackSession: true } panel || (!IsVisible && !opening)) { return; }
        updating = true;
        PlaybackViewerPreferences preferences = panel.ViewerPreferences;
        BmsTimingMode.SelectedIndex = panel.ViewerBmsTimingMode == BmsPlaybackTimingMode.Lr2 ? 1 : 0;
        bool stacked = placement?.Mode is PlaybackLaneMode.Keyboard24 or PlaybackLaneMode.Keyboard48;
        ArrangementSides.Columns = stacked ? 1 : 2;
        // 左右に並べるときだけ、両側の間に他の行と同じ8 DIPを空ける。上下では両端を外枠の余白に揃える。
        LeftArrangementSide.Margin = stacked ? new Thickness(0, 1, 0, 1) : new Thickness(0, 1, 4, 1);
        RightArrangementSide.Margin = stacked ? new Thickness(0, 1, 0, 1) : new Thickness(4, 1, 0, 1);
        bool isDouble = PlaybackChartViewerPlacement.IsDouble(placement?.Mode ?? PlaybackLaneMode.Unsupported);
        FlipDouble.Visibility = isDouble ? Visibility.Visible : Visibility.Hidden;
        PlaysideCell.Visibility = isDouble ? Visibility.Hidden : Visibility.Visible;
        foreach (Action<PlaybackViewerPreferences> update in updateFields)
        {
            update(preferences);
        }
        foreach (Action<bool> update in updateSides)
        {
            update(resetSequenceEdits);
        }
        updating = false;
    }
}
