#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using Ribbit.BMS;

namespace BeMusicSeeker.Models;

/// <summary>拍表示で小節線の間に置く補助線です。</summary>
internal readonly record struct PlaybackChartViewerGridLine(double Y, bool IsBeat);

/// <summary>レーンのキービーム、通常ボム、保持ボムが再生された進行実秒です。描かない演出は正の無限大です。</summary>
internal readonly record struct PlaybackChartViewerEffectAt(int Lane, double PressAge, double HitAge, double HeldBombAge, bool IsHeld,
    double ReleaseAge = double.PositiveInfinity)
{
    /// <summary>タップなど保持のない入力でキービームが見える秒数です。</summary>
    internal const double TransientPressSeconds = 0.15;

    /// <summary>PMS以外で通常押下の末尾と離鍵直後に全幅から中央へ縮む秒数です。</summary>
    internal const double BeamShrinkSeconds = 0.067;

    /// <summary>PMSの通常押下と離鍵からビームが消えるまでの秒数です。</summary>
    internal const double PmsBeamSeconds = 0.05;

    /// <summary>PMSでは保持中と通常押下・離鍵から16msは全幅を保ち、残り34msで中央へ縮めます。</summary>
    internal double PmsBeamWidth => IsHeld ? 1 : Math.Clamp((PmsBeamSeconds - Math.Min(PressAge, ReleaseAge)) / 0.034, 0, 1);

    /// <summary>ボムが見える秒数です。</summary>
    internal const double BombSeconds = 0.25;

    /// <summary>ninth のボムが見える秒数です。</summary>
    internal const double NinthBombSeconds = 0.15;
}

/// <summary>判定群の最新打点からの進行実秒と、この時点で表示する共通コンボ値です。</summary>
internal readonly record struct PlaybackChartViewerJudgmentAt(int Group, double Age, long? Combo)
{
    /// <summary>beat・keyboardの判定文字と数字が見える秒数です。</summary>
    internal const double VisibleSeconds = 0.5;

    /// <summary>PMSの判定文字と数字を最後に表示する進行実秒です。</summary>
    internal const double PmsEndSeconds = 0.32;

    /// <summary>PMSの判定と数字は120ms後から同じ割合で薄くなります。</summary>
    internal float PmsOpacity => (float)double.Lerp(0.57, 0.18, Math.Max(0, Age - 0.12) / (PmsEndSeconds - 0.12));
}

/// <summary>頭の基準の整数画素数と、打点の上下に必要な範囲です。奇数の余りは上側に含めます。</summary>
internal readonly record struct PlaybackHeadGeometry(int Height, int Above, int Below, double MaxExtra)
{
    /// <summary>アトラス、画面端の抽出と打点を同じ基準厚さに揃えます。拍拡大の余白は抽出だけに使います。</summary>
    internal static PlaybackHeadGeometry For(PlaybackViewerSkin skin, double dpi)
    {
        int unit = Math.Max(1, (int)Math.Round(skin.NoteThickness * dpi, MidpointRounding.AwayFromZero));
        int height = skin.NoteSkin is PlaybackChartViewerNoteSkin.Pop or PlaybackChartViewerNoteSkin.PopStatic ? 2 * unit : unit;
        int below = skin.CenteredHeads ? height / 2 : 0;
        return new(height, height - below, below, skin.Pulses ? height * ExtraHeight / 2 : 0);
    }

    /// <summary>中心基準の頭が最も大きいとき、上端に触れるだけの物理行を除いた最初の打点位置です。</summary>
    internal double FirstVisibleCenter(double dpi) => (Math.Floor(-Below - MaxExtra) + 1) / dpi;

    /// <summary>拍頭での等倍に対する高さの増分です。</summary>
    internal const double ExtraHeight = 0.12;
}

/// <summary>
/// 描画に使う作業領域です。譜面索引や曲内時計の状態は所有しません。
/// 各一覧は描画ごとに作り直し、注記の配置だけは同じ条件の間、描画をまたいで使い回します。
/// </summary>
internal sealed class PlaybackChartViewerFrame
{
    /// <summary>現在の描画に適用する設定です。</summary>
    internal PlaybackChartViewerSettings Settings { get; private set; } = PlaybackChartViewerSettings.Default;

    /// <summary>現在の描画の判定位置と座標変換です。</summary>
    internal PlaybackChartViewerProjection Projection { get; private set; }

    /// <summary>小節線、注記、ノーツ頭です。</summary>
    internal List<PlaybackChartViewerMarkAt> Marks { get; } = [];

    /// <summary>視野と交わるLN胴です。</summary>
    internal List<PlaybackChartViewerBody> Bodies { get; } = [];

    /// <summary>拍軸の補助線です。</summary>
    internal List<PlaybackChartViewerGridLine> Grid { get; } = [];

    /// <summary>保持中のLNのうち、各レーンで最後に始まったLNの胴と頭の範囲です。</summary>
    internal List<PlaybackChartViewerBody> HeldLongs { get; } = [];

    /// <summary>演奏軸で現在表示する押下・判定の経過時間です。</summary>
    internal List<PlaybackChartViewerEffectAt> Effects { get; } = [];

    /// <summary>演奏軸で表示する各群の判定です。</summary>
    internal List<PlaybackChartViewerJudgmentAt> Judgments { get; } = [];

    /// <summary>間引いた後に画面内へ描く注記の行です。</summary>
    internal List<PlaybackChartViewerAnnotationAt> Annotations { get; } = [];

    /// <summary>SCROLL注記を補う際に、画面内にある左の注記の、画素行へ揃える前のY座標（DIP）です。</summary>
    internal List<double> LeftAnnotationRows { get; } = [];

    /// <summary>
    /// 譜面の先頭から詰めた注記の配置です。表示索引・表示方式・尺度・表示設定が変わるまで、<see cref="Reset"/> をまたいで使い回します。
    /// </summary>
    internal PlaybackChartViewerAnnotationLayout? AnnotationLayout { get; set; }

    /// <summary>グローを描く場合の、小節頭を起点とする現在の拍内位相です。</summary>
    internal double? GlowPhase { get; set; }

    /// <summary>投影した打点と頭の描画領域との関係です。</summary>
    internal PlaybackHeadGeometry Head { get; private set; }

    /// <summary>拍の前半だけ有効な拡大の強さです。グローとは独立しています。</summary>
    internal double Pulse { get; set; }

    /// <summary>アニメーション有効時の閉眼相です。拍が止まっていても曲内時計に追従します。</summary>
    internal bool ClosedEyes { get; set; }

    /// <summary>PMSの判定線を発光色へ合成する割合（0～1）です。点滅を描かない場合はnullです。</summary>
    internal double? JudgmentFlashOpacity { get; set; }

    private readonly Dictionary<(int Lane, PlaybackChartViewerMarkKind Kind, int Row), int> markIndices = [];

    /// <summary>同じレーン・種別の点を各物理画素行へ一度だけ登録し、画面端に掛かる中心基準の頭を残します。</summary>
    internal void AddMark(PlaybackChartViewerMarkAt mark, bool centered = false)
    {
        (int Lane, PlaybackChartViewerMarkKind Kind, int) key = (mark.Lane, mark.Kind, Projection.Row(mark.Y));
        if (markIndices.TryAdd(key, Marks.Count))
        {
            Marks.Add(mark);
        }
        else if (centered)
        {
            int index = markIndices[key];
            double previousY = Marks[index].Y;
            if (previousY < 0 && mark.Y > previousY || previousY > Projection.Height && mark.Y < previousY)
            {
                // 演奏の区間やCN・HCNの始端と終端をまたいでも、最初の描画順を保ちます。
                Marks[index] = mark;
            }
        }
    }

    /// <summary>一レーンのLN胴を合成する作業領域です。</summary>
    internal List<PlaybackChartViewerBody> BodyScratch { get; } = [];

    /// <summary>同じバッファを最新の描画だけに使います。</summary>
    internal void Reset(PlaybackChartViewerSettings settings, PlaybackChartViewerProjection projection)
    {
        Settings = settings;
        Projection = projection;
        Marks.Clear();
        Bodies.Clear();
        Grid.Clear();
        markIndices.Clear();
        HeldLongs.Clear();
        Effects.Clear();
        Judgments.Clear();
        Annotations.Clear();
        LeftAnnotationRows.Clear();
        GlowPhase = null;
        Head = PlaybackHeadGeometry.For(settings.Skin, projection.Dpi);
        Pulse = 0;
        ClosedEyes = false;
        JudgmentFlashOpacity = null;
    }
}

/// <summary>採用済みの譜面から作る変更不能な表示索引です。表示方式や設定の切替では作り直しません。</summary>
internal sealed partial class PlaybackChartViewerData
{
    /// <summary>基準BPMのOFFで使う固定BPMです。</summary>
    /// <remarks>LR2が緑数字固定で `150 / 基準BPM` を速度倍率とし、固定しない場合を倍率1とする扱いに合わせます。</remarks>
    internal const double FixedReferenceBpm = 150;

    private readonly PlaybackChartViewerAxes axes;
    private readonly TimeSpan? reverseTime;
    private readonly PlaybackChartViewerGameCutoff cutoff;
    private readonly Dictionary<int, PlaybackChartViewerGameCutoff> laneCutoffs = [];
    private readonly Lazy<PlaybackChartViewerData>? bmz;
    private readonly PlaybackChartViewerPointIndex[] points;
    private readonly LaneNotes[] lanes;
    private readonly double[] gridStarts;
    private readonly double[] gridEnds;
    private readonly double[] measureBeats;

    /// <summary>再生側から得た譜面だけを使用し、準備中の曲替えに伴う取消を受けます。</summary>
    internal PlaybackChartViewerData(PlaybackDisplayData source, CancellationToken cancellationToken = default, TimeSpan? duration = null)
        : this(source, cancellationToken, duration, null)
    {
    }

    private PlaybackChartViewerData(PlaybackDisplayData source, CancellationToken cancellationToken, TimeSpan? duration,
        PlaybackChartViewerDensity? sharedDensity)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LaneMode = source.Mode;
        SupportsDrawStyle = source.SupportsDrawStyle;
        reverseTime = source.Lr2Clock?.ReverseTime;
        axes = new PlaybackChartViewerAxes(source, cancellationToken);
        Density = sharedDensity ?? new PlaybackChartViewerDensity(source, cancellationToken, duration, axes);
        if (sharedDensity == null && Density.BmzSource is { } variant)
        {
            // 通常は三方式で同じ索引です。整数tickでSCROLLが変わる場合だけ初回選択時に別の座標を索引します。
            bmz = new Lazy<PlaybackChartViewerData>(() => new PlaybackChartViewerData(variant.Value, CancellationToken.None, duration, Density));
        }
        bool buildCutoffs = sharedDensity == null;
        var laneHeads = new Dictionary<int, List<PlaybackChartViewerPoint>>();
        var timeline = new List<PlaybackChartViewerPoint>(source.Notes.Count);
        var markGroups = new Dictionary<(int Lane, PlaybackChartViewerMarkKind Kind, bool Paired), List<PlaybackChartViewerMark>>();
        var laneGroups = new Dictionary<int, (List<TimeSpan> Presses, List<TimeSpan> Hits, List<TimeSpan> Releases, List<PlaybackChartViewerLong> Longs)>();

        var starts = new List<double>();
        var ends = new List<double>();
        var measureStarts = new List<double>();
        double previousMeasure = double.NaN;
        foreach (PlaybackMeasureLine measure in source.Measures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddMark(0, PlaybackChartViewerMarkKind.Measure, axes.Project(measure.Position), measure.Number);
            double beat = measure.Position.Beat;
            if (double.IsFinite(beat))
            {
                if (beat - previousMeasure > 0.25)
                {
                    starts.Add(previousMeasure);
                    ends.Add(beat);
                }

                measureStarts.Add(beat);
                previousMeasure = beat;
            }
        }

        if (double.IsFinite(previousMeasure))
        {
            starts.Add(previousMeasure);
            ends.Add(double.PositiveInfinity);
        }

        measureBeats = measureStarts.ToArray();
        gridStarts = starts.ToArray();
        gridEnds = ends.ToArray();
        double bpm = source.InitialBpm;
        double scroll = 1;
        // 折り返しのない通常譜面は、上へ抜けた後の再入もなく、レーン別の時系列索引は不要です。
        // PMSだけは上端からはみ出す拍拡大があるため、頭の厚さによる打切りも適用します。
        bool pms = PlaybackChartViewerPlacement.IsPms(LaneMode);
        bool needsLaneCutoffs = pms;
        for (int n = 0; n < source.Controls.Count; n++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlaybackDisplayControl control = source.Controls[n];
            PlaybackChartViewerMarkKind kind = control.Kind switch
            {
                PlaybackDisplayControlKind.Bpm => PlaybackChartViewerMarkKind.Bpm,
                PlaybackDisplayControlKind.Stop => PlaybackChartViewerMarkKind.Stop,
                _ => PlaybackChartViewerMarkKind.Scroll,
            };
            bool row = true;
            if (SupportsDrawStyle)
            {
                // 同値のSCROLL等も短線には残しますが、探索を止めるのはその拍で実効値が変わる行だけです。
                bool last = n + 1 == source.Controls.Count || source.Controls[n + 1].Position != control.Position
                    || source.Controls[n + 1].Kind != control.Kind;
                row = last && control.Kind switch
                {
                    PlaybackDisplayControlKind.Bpm => control.Value != bpm,
                    PlaybackDisplayControlKind.Scroll => control.Value != scroll,
                    _ => control.Value > 0,
                };
                if (last && kind == PlaybackChartViewerMarkKind.Bpm)
                {
                    bpm = control.Value;
                }
                if (last && kind == PlaybackChartViewerMarkKind.Scroll)
                {
                    scroll = control.Value;
                    needsLaneCutoffs |= scroll < 0;
                }
            }
            AddMark(0, kind, axes.Project(control.Position), control.Value, row);
        }

        if (SupportsDrawStyle && buildCutoffs)
        {
            // SPだけは同値を含む明示点すべてが探索行です。線・文字は描きません。
            foreach (PlaybackDisplaySpeed speed in source.Speeds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                timeline.Add(axes.Project(speed.Position));
            }
        }

        foreach (PlaybackDisplayNote note in source.Notes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlaybackChartViewerMarkKind kind = note.Kind switch
            {
                PlaybackNoteKind.Normal => PlaybackChartViewerMarkKind.Normal,
                PlaybackNoteKind.Mine => PlaybackChartViewerMarkKind.Mine,
                PlaybackNoteKind.Invisible => PlaybackChartViewerMarkKind.Invisible,
                PlaybackNoteKind.Charge => PlaybackChartViewerMarkKind.Charge,
                PlaybackNoteKind.HellCharge => PlaybackChartViewerMarkKind.HellCharge,
                _ => PlaybackChartViewerMarkKind.Long,
            };
            PlaybackChartViewerPoint head = axes.Project(note.Start);
            bool hasEnd = kind is (PlaybackChartViewerMarkKind.Long or PlaybackChartViewerMarkKind.Charge
                or PlaybackChartViewerMarkKind.HellCharge) && note.Start != note.End;
            AddMark(note.Lane, kind, head, paired: hasEnd);
            if (needsLaneCutoffs && SupportsDrawStyle && buildCutoffs && kind != PlaybackChartViewerMarkKind.Invisible)
            {
                if (!laneHeads.TryGetValue(note.Lane, out List<PlaybackChartViewerPoint>? heads))
                {
                    laneHeads.Add(note.Lane, heads = []);
                }
                heads.Add(head);
            }
            if (kind >= PlaybackChartViewerMarkKind.Mine)
            {
                continue;
            }

            if (!laneGroups.TryGetValue(note.Lane, out (List<TimeSpan> Presses, List<TimeSpan> Hits, List<TimeSpan> Releases, List<PlaybackChartViewerLong> Longs) group))
            {
                group = ([], [], [], []);
                laneGroups.Add(note.Lane, group);
            }

            if (source.Lr2Clock?.IsDispatched(note.Start.Time) != false)
            {
                if (!hasEnd || note.End.Time <= note.Start.Time)
                {
                    // 保持できない長種別も、PMSでは離鍵と同じ設定・時間で短く光らせます。
                    if (pms && kind != PlaybackChartViewerMarkKind.Normal)
                    {
                        group.Releases.Add(note.Start.Time);
                    }
                    else
                    {
                        group.Presses.Add(note.Start.Time);
                    }
                }
                if (kind != PlaybackChartViewerMarkKind.Long)
                {
                    group.Hits.Add(note.Start.Time);
                }
            }

            if (!hasEnd)
            {
                continue;
            }

            PlaybackChartViewerPoint tail = axes.Project(note.End);
            if (source.Lr2Clock?.IsDispatched(note.End.Time) != false)
            {
                group.Hits.Add(note.End.Time);
                if (note.End.Time > note.Start.Time)
                {
                    group.Releases.Add(note.End.Time);
                }
            }
            switch (kind)
            {
                case PlaybackChartViewerMarkKind.Charge:
                    AddMark(note.Lane, PlaybackChartViewerMarkKind.ChargeEnd, tail, paired: true);
                    break;
                case PlaybackChartViewerMarkKind.HellCharge:
                    AddMark(note.Lane, PlaybackChartViewerMarkKind.HellChargeEnd, tail, paired: true);
                    break;
                default:
                    // 通常LNの終端は頭を描かなくても、演奏軸の探索を打ち切る点には含めます。
                    if (buildCutoffs)
                    {
                        timeline.Add(tail);
                    }
                    break;
            }

            group.Longs.Add(new PlaybackChartViewerLong(head, tail, kind));
        }

        lanes = new LaneNotes[laneGroups.Count];
        int laneIndex = 0;
        foreach ((int lane, (List<TimeSpan> Presses, List<TimeSpan> Hits, List<TimeSpan> Releases, List<PlaybackChartViewerLong> Longs) group) in laneGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan[] presses = group.Presses.ToArray();
            TimeSpan[] hits = group.Hits.ToArray();
            Array.Sort(presses);
            Array.Sort(hits);
            PlaybackChartViewerLongIndex? longIndex = group.Longs.Count == 0
                ? null : new PlaybackChartViewerLongIndex(lane, group.Longs, source.Lr2Clock != null, cancellationToken, SupportsDrawStyle);
            TimeSpan[] releases = group.Releases.ToArray();
            Array.Sort(releases);
            lanes[laneIndex++] = new LaneNotes(lane, presses, hits, releases, longIndex);
        }

        cutoff = new PlaybackChartViewerGameCutoff(timeline, cancellationToken);
        foreach ((int lane, List<PlaybackChartViewerPoint> heads) in laneHeads)
        {
            laneCutoffs.Add(lane, new PlaybackChartViewerGameCutoff(heads, cancellationToken));
        }
        points = new PlaybackChartViewerPointIndex[markGroups.Count];
        int i = 0;
        foreach (((int lane, PlaybackChartViewerMarkKind kind, bool paired), List<PlaybackChartViewerMark> group) in markGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = new PlaybackChartViewerPointIndex(lane, kind, paired, group, cancellationToken);
            points[i++] = index;
            switch (kind)
            {
                case PlaybackChartViewerMarkKind.Measure:
                    measureIndex = index;
                    break;
                case PlaybackChartViewerMarkKind.Scroll:
                    scrollIndex = index;
                    break;
                case PlaybackChartViewerMarkKind.Stop:
                    stopIndex = index;
                    break;
                case PlaybackChartViewerMarkKind.Bpm:
                    bpmIndex = index;
                    break;
            }
        }

        void AddMark(int lane, PlaybackChartViewerMarkKind kind, PlaybackChartViewerPoint point, double value = 0, bool row = true, bool paired = false)
        {
            if (buildCutoffs && row)
            {
                timeline.Add(point);
            }
            if (!markGroups.TryGetValue((lane, kind, paired), out List<PlaybackChartViewerMark>? group))
            {
                group = [];
                markGroups.Add((lane, kind, paired), group);
            }

            group.Add(new PlaybackChartViewerMark(point, value));
        }
    }

    /// <summary>レーンを地図化できない場合は、パネルが説明文を表示できます。</summary>
    internal bool IsSupported => LaneMode != PlaybackLaneMode.Unsupported;

    /// <summary>この譜面と時計で標準・OpenLR2風・BMZ風を切り替えられます。</summary>
    internal bool SupportsDrawStyle { get; }

    /// <summary>描画面が採用する物理入力の配置です。</summary>
    internal PlaybackLaneMode LaneMode { get; }

    /// <summary>秒別密度です。グラフの横軸は再生の曲長に従います。</summary>
    internal PlaybackChartViewerDensity Density { get; }

    /// <summary>演奏の基準表示に使う、採用譜面の元BPMです。</summary>
    internal PlaybackChartViewerSpeeds Speeds => Density.SpeedTimeline.Speeds;

    /// <summary>単独の描画用に、指定曲内時刻を等速で投影します。</summary>
    internal void Collect(TimeSpan position, double height, double dpi, PlaybackChartViewerSettings settings,
        PlaybackChartViewerFrame frame, PlaybackChartViewerLanes? layout = null) =>
        Collect(new PlaybackClockFrame(position), height, dpi, settings, frame, layout);

    /// <summary>同じ再生時計から投影と演出を集めます。判定の群と同時打点の順序には描画時の実配置を使います。</summary>
    internal void Collect(PlaybackClockFrame playback, double height, double dpi, PlaybackChartViewerSettings settings,
        PlaybackChartViewerFrame frame, PlaybackChartViewerLanes? layout = null)
    {
        if (settings.Mode == PlaybackChartViewerMode.Game && settings.DrawStyle == PlaybackChartViewerDrawStyle.Bmz && bmz != null)
        {
            bmz.Value.Collect(playback, height, dpi, settings, frame, layout);
            return;
        }
        TimeSpan position = playback.Position;
        double referenceBpm = settings.ReferenceBpm switch
        {
            PlaybackChartViewerReferenceBpm.Start => Speeds.StartBpm,
            PlaybackChartViewerReferenceBpm.Maximum => Speeds.MaximumBpm,
            PlaybackChartViewerReferenceBpm.Minimum => Speeds.MinimumBpm,
            PlaybackChartViewerReferenceBpm.Off => FixedReferenceBpm,
            _ => Speeds.MainBpm,
        };
        PlaybackChartViewerSpeedTimeline speedTimeline = settings.Mode == PlaybackChartViewerMode.Game
            ? Density.SpeedTimelineFor(settings.DrawStyle) : Density.SpeedTimeline;
        PlaybackChartViewerProjection view = axes.At(playback, height, dpi, settings, referenceBpm, speedTimeline);
        frame.Reset(settings, view);
        if (!IsSupported || !view.IsValid)
        {
            return;
        }

        // 逆走中も未到達の配置を保持し、判定線の拍だけを逆向きに動かします。
        PlaybackChartViewerKey start = reverseTime is TimeSpan reverse && position > reverse
            ? PlaybackChartViewerKey.EndOf(reverse)
            : PlaybackChartViewerKey.StartOf(position);
        PlaybackChartViewerKey upper = view.Mode == PlaybackChartViewerMode.Game
            && view.DrawStyle is null or PlaybackChartViewerDrawStyle.Standard
            ? cutoff.Find(start, view) : PlaybackChartViewerGameCutoff.NoCutoff;
        // OpenLR2風は他レーン・小節・制御・LN尾では打ち切りません。同じレーンの各系列で頭の上限を共有します。
        bool checkLanes = laneCutoffs.Count != 0 && view.DrawStyle == PlaybackChartViewerDrawStyle.OpenLr2 && view.Scale != 0;
        Span<PlaybackChartViewerKey> laneLimits = stackalloc PlaybackChartViewerKey[checkLanes ? 17 : 0];
        if (!laneLimits.IsEmpty)
        {
            laneLimits.Fill(upper);
            foreach ((int lane, PlaybackChartViewerGameCutoff laneCutoff) in laneCutoffs)
            {
                laneLimits[lane] = laneCutoff.Find(PlaybackChartViewerKey.EndOf(position), view);
            }
        }

        bool gameMode = view.Mode == PlaybackChartViewerMode.Game;
        bool showBeam = gameMode && settings.Skin.ShowKeyBeam;
        bool showHeld = gameMode && settings.Skin.HighlightHeldLong;
        bool showBomb = gameMode && settings.Skin.ShowHitExplosion;
        bool showHeldBomb = showBomb && settings.Skin.HeldLongExplosionSkin == PlaybackChartViewerHeldLongExplosionSkin.SmogStar;
        double bombDuration = settings.Skin.HitExplosionSkin == PlaybackChartViewerHitExplosionSkin.Ninth
            ? PlaybackChartViewerEffectAt.NinthBombSeconds : PlaybackChartViewerEffectAt.BombSeconds;
        PlaybackChartViewerLanes? judgmentLayout = gameMode && settings.Skin.ShowJudgmentText ? layout : null;
        Span<JudgedHit> latestHits = stackalloc JudgedHit[judgmentLayout?.JudgmentGroups.Count ?? 0];
        latestHits.Clear();
        bool pms = PlaybackChartViewerPlacement.IsPms(LaneMode);
        bool showLongBeam = showBeam && (!pms || settings.Skin.ShowLongKeyBeam);
        double pressDuration = pms ? PlaybackChartViewerEffectAt.PmsBeamSeconds : PlaybackChartViewerEffectAt.TransientPressSeconds;
        double releaseDuration = pms ? PlaybackChartViewerEffectAt.PmsBeamSeconds : PlaybackChartViewerEffectAt.BeamShrinkSeconds;
        bool centered = pms && settings.Skin.CenteredHeads;
        bool pulse = pms && settings.Skin.Pulses;
        bool glow = gameMode && settings.Skin.ShowHitGlow;
        if ((pulse || glow) && double.IsFinite(view.Beat))
        {
            int measure = LatestIndex(measureBeats, view.Beat);
            double offset = view.Beat - (measure >= 0 ? measureBeats[measure] : 0);
            double phase = offset - Math.Floor(offset);
            if (glow) { frame.GlowPhase = phase; }
            if (pulse && phase < 0.5) { frame.Pulse = (1 + Math.Cos(Math.Tau * phase)) / 2; }
        }
        if (pms)
        {
            long ticks = Math.Max(0, position.Ticks);
            frame.ClosedEyes = settings.Skin.NoteSkin == PlaybackChartViewerNoteSkin.Pop
                && ticks / (380 * TimeSpan.TicksPerMillisecond) % 2 == 1;
            if (gameMode && settings.Skin.FlashJudgmentLine && settings.Skin.JudgmentLineThickness > 0)
            {
                double seconds = ticks % (2 * TimeSpan.TicksPerSecond) / (double)TimeSpan.TicksPerSecond;
                frame.JudgmentFlashOpacity = (1 - Math.Abs(seconds % 1 * 2 - 1)) * (seconds < 1 ? 0.5 : 1);
            }
        }

        foreach (LaneNotes lane in lanes)
        {
            PlaybackChartViewerLong? held = null;
            if (lane.LongIndex is { } index)
            {
                index.Collect(view, start, laneLimits.IsEmpty ? upper : laneLimits[lane.Lane], frame, centered);
                if (showHeld || showLongBeam || showHeldBomb)
                {
                    held = index.FindHeldLong(position, reverseTime);
                }
            }

            if (showHeld && held is { } note)
            {
                double endY = !view.DrawStyle.HasValue && note.End.Key.CompareTo(upper) >= 0 ? 0 : view.Y(note.End.Game);
                if (view.DrawStyle != PlaybackChartViewerDrawStyle.Bmz || !double.IsFinite(endY) || endY <= view.Judge)
                {
                    double top = double.IsFinite(endY) ? Math.Clamp(endY, 0, view.Judge) : view.Judge;
                    frame.HeldLongs.Add(new PlaybackChartViewerBody(lane.Lane, top, view.Judge));
                }
            }

            int pressIndex = showBeam ? LatestIndex(lane.Presses, position) : -1;
            double press = pressIndex >= 0 ? playback.AgeSince(lane.Presses[pressIndex]) : double.PositiveInfinity;
            if (press >= pressDuration)
            {
                press = double.PositiveInfinity;
            }

            // 同じレーンに複数の押下があれば、描画時間内の最後の押下を使います。
            double heldAge = (showLongBeam || showHeldBomb) && held is { } active
                ? playback.AgeSince(active.Start.Key.Time) : double.PositiveInfinity;
            bool isHeld = showLongBeam && double.IsFinite(heldAge) && heldAge <= press;
            double releaseAge = double.PositiveInfinity;
            if (showLongBeam && !isHeld && lane.Releases.Length != 0)
            {
                int release = LatestIndex(lane.Releases, position);
                if (release >= 0 && (pressIndex < 0 || lane.Releases[release] > lane.Presses[pressIndex]))
                {
                    // 離鍵後の残光は保持やボムを延ばさず、同時刻以降の押し直しは常に優先する。
                    press = double.PositiveInfinity;
                    double age = playback.AgeSince(lane.Releases[release]);
                    if (age < releaseDuration) { releaseAge = age; }
                }
            }
            bool hasHeldBomb = showHeldBomb && double.IsFinite(heldAge);
            int hitIndex = (showBomb && !hasHeldBomb) || judgmentLayout != null ? LatestIndex(lane.Hits, position) : -1;
            double hitAge = hitIndex >= 0 ? playback.AgeSince(lane.Hits[hitIndex]) : double.PositiveInfinity;
            bool hasHitBomb = showBomb && !hasHeldBomb && hitAge < bombDuration;
            if (isHeld || double.IsFinite(press) || double.IsFinite(releaseAge) || hasHitBomb || hasHeldBomb)
            {
                frame.Effects.Add(new PlaybackChartViewerEffectAt(lane.Lane, isHeld ? heldAge : press,
                    hasHitBomb ? hitAge : double.PositiveInfinity, hasHeldBomb ? heldAge : double.PositiveInfinity, isHeld, releaseAge));
            }

            if (judgmentLayout != null && (pms ? hitAge <= PlaybackChartViewerJudgmentAt.PmsEndSeconds : hitAge < PlaybackChartViewerJudgmentAt.VisibleSeconds)
                && judgmentLayout.TryGetJudgmentLane(lane.Lane, out PlaybackChartViewerJudgmentLane target))
            {
                var hit = new JudgedHit(lane.Hits[hitIndex], target.Order + 1, hitAge);
                if (hit.IsLaterThan(latestHits[target.Group]))
                {
                    latestHits[target.Group] = hit;
                }
            }
        }

        if (judgmentLayout != null)
        {
            AddJudgments(judgmentLayout, latestHits, frame.Judgments);
        }

        foreach (PlaybackChartViewerPointIndex index in points)
        {
            index.Collect(view, start, laneLimits.IsEmpty ? upper : laneLimits[index.Lane], frame, centered);
        }

        CollectAnnotations(view, start, upper, frame);

        if (view.Mode == PlaybackChartViewerMode.Beat && settings.Skin.MeasureLineThickness > 0)
        {
            AddBeatGrid(view, settings.Skin.MeasureLineThickness, frame.Grid);
        }
    }

    private void AddJudgments(PlaybackChartViewerLanes layout, ReadOnlySpan<JudgedHit> hits,
        List<PlaybackChartViewerJudgmentAt> judgments)
    {
        int lastGroup = -1;
        if (layout.IsPopn)
        {
            JudgedHit last = default;
            for (int group = 0; group < hits.Length; group++)
            {
                if (hits[group].IsLaterThan(last))
                {
                    lastGroup = group;
                    last = hits[group];
                }
            }
        }

        for (int group = 0; group < hits.Length; group++)
        {
            JudgedHit hit = hits[group];
            if (hit.Order == 0)
            {
                continue;
            }

            long? combo = !layout.IsPopn || group == lastGroup ? CountCombo(hit, layout) : null;
            judgments.Add(new PlaybackChartViewerJudgmentAt(group, hit.Age, combo));
        }
    }

    private long CountCombo(JudgedHit hit, PlaybackChartViewerLanes layout)
    {
        // 左側と当該レーンの同時刻打点は全件含め、右側では同時刻直前までを数えます。
        // 累計や直近の打点の列を別途保持せず、既存のレーン別索引から復元します。
        long count = 0;
        foreach (LaneNotes lane in lanes)
        {
            if (layout.TryGetJudgmentLane(lane.Lane, out PlaybackChartViewerJudgmentLane target))
            {
                count += CountUntil(lane.Hits, hit.Time, includeSameTime: target.Order + 1 <= hit.Order);
            }
        }

        return count;
    }

    private static int CountUntil(TimeSpan[] times, TimeSpan position, bool includeSameTime)
    {
        int left = 0;
        int right = times.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (times[mid] < position || (includeSameTime && times[mid] == position))
            {
                left = mid + 1;
            }
            else
            {
                right = mid;
            }
        }

        return left;
    }

    // 時刻の逆戻りや飛び越しでも、その時刻までの直近の配送点を索引から復元します。
    private static int LatestIndex<T>(T[] values, T value)
    {
        int index = Array.BinarySearch(values, value);
        return index >= 0 ? index : ~index - 1;
    }

    private readonly record struct JudgedHit(TimeSpan Time, int Order, double Age)
    {
        internal bool IsLaterThan(JudgedHit other) => Order != 0
            && (other.Order == 0 || Time > other.Time || (Time == other.Time && Order > other.Order));
    }

    private readonly record struct LaneNotes(int Lane, TimeSpan[] Presses, TimeSpan[] Hits, TimeSpan[] Releases, PlaybackChartViewerLongIndex? LongIndex);

    private void AddBeatGrid(PlaybackChartViewerProjection view, double thickness, List<PlaybackChartViewerGridLine> lines)
    {
        double low = view.Coordinate(view.Height + thickness);
        double high = view.Coordinate(0);
        int first = Array.BinarySearch(gridEnds, low);
        int i = first >= 0 ? first + 1 : ~first;
        while (i < gridStarts.Length && gridStarts[i] < high)
        {
            double start = gridStarts[i];
            double end = gridEnds[i];
            double index = Math.Max(1, Math.Ceiling((low - start) * 4));
            for (double coordinate = start + index / 4; coordinate < end && coordinate <= high;)
            {
                bool isBeat = index % 4 == 0;
                lines.Add(new PlaybackChartViewerGridLine(view.Y(coordinate), isBeat));
                index++;
                double next = start + index / 4;
                if (next <= coordinate)
                {
                    break;
                }

                coordinate = next;
            }

            i++;
        }
    }
}
