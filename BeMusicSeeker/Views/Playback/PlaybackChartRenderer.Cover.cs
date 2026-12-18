#nullable enable
using System;
using System.Windows;
using System.Windows.Media;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.Views;

internal sealed partial class PlaybackChartRenderer
{
    private PlaybackViewerBitmap? cover;
    private (int Width, int Height) coverSize;

    // 開度だけが変わるときは、全閉時の寸法で描いた一枚をそのまま使います。
    private void PrepareCover(PlaybackChartViewerLanes lanes, PlaybackChartViewerSettings active, Size size)
    {
        if (lanes.IsPopn || active.Mode != PlaybackChartViewerMode.Game || active.Skin.CoverPermille == 0
            || active.Skin.CoverSkin != PlaybackChartViewerCoverSkin.Default) { return; }

        double scale = Fit(lanes, size.Width).XScale;
        double width = lanes.HasSeparatedFields ? lanes.PlayFields[0].Width : lanes.Width;
        double judge = PlaybackChartViewerProjection.JudgePosition(active, false, size.Height, dpi.DpiScaleY);
        int columns = PixelLength((width - 2 * active.Skin.LaneLineThickness) * scale * dpi.DpiScaleX);
        int rows = Math.Max(1, (int)Math.Floor(judge * dpi.DpiScaleY));
        if (coverSize == (columns, rows)) { return; }

        PlaybackViewerBitmap next = CreateTexture(target, new Rect(0, 0, 290, 484), columns, rows, DrawCover);
        cover?.Dispose();
        cover = next;
        coverSize = (columns, rows);
    }

    // 左右でパネルの明度だけを変え、レールと切り欠きの形状を共有します。
    private static void DrawCover(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 290, 484));
        Half(false);
        dc.PushTransform(new MatrixTransform(-1, 0, 0, 1, 290, 0));
        Half(true);
        dc.Pop();
        dc.DrawRectangle(Brushes.Black, null, new Rect(144, 0, 2, 17));
        Path("M10 480H280", null, 0x686f76, 2);

        void Half(bool right)
        {
            int main = right ? 0x373c42 : 0x434950;
            int rail = right ? 0x424950 : 0x505860;
            int edge = right ? 0x555d65 : 0x666f78;
            dc.DrawRectangle(Paint(rail), null, new Rect(3, 0, 142, 482));
            dc.DrawRectangle(Paint(0x171b1e), null, new Rect(17, 12, 128, 468));
            dc.DrawRectangle(Paint(right ? 0x30353a : 0x3a4046), null, new Rect(28, 15, 117, 458));
            Path("M16 480V434L20 430V254L17 251V233L23 227V188L29 182V18H57V199H28V468H40V480Z", 0x222528);
            Path("M33 18H55V184H53V194H38V186H33Z", 0x272a2e);
            Path("M39 19H43L49 25V85L44 91V133L49 138V155L44 160V184H39Z", 0x15171a);
            Path("M35 19V103L39 107H55M36 124H55M35 125V183H53M55 19V182M30 19V132H27V143H30", null, 0x000000);
            Path("M45 51V75M45 139V147M31 77H35M52 105V120M56 83V94", null, 0x646c75, .65);
            Path("M4 236V91L11 83V80H22V69H24V17H27V100L24 104V182L17 189V233H12V236Z", rail);
            Path("M6 230V101L10 96V84M11 225V125H15V94H18V123H22V82M10 122L13 129V212M23 101V125M22 187V198", null, 0x060809);
            Path("M4 242L9 237H17V251L21 255V325L18 329V347L21 351V421L17 425V438H10L5 433Z", edge);
            Path("M8 242V249M8 322V331M8 345V354M8 427V434M14 236V253M15 256V324M15 351V422M14 426V438", null, 0x161b20, 2);
            Path("M12 274V320M12 356V402", null, 0xa3acb3, .8);
            Path("M6 480V437H15V454H11V480Z", edge);
            Path("M58 17H122V162L132 172V209L128 213H84L80 209V202L77 199H58Z", main);
            Path("M22 204L27 199H34L38 203H49L53 199H77L80 202V209L84 213H128V306L134 312V365L128 371V457H72L68 461V470L64 474H53L49 470H38L34 474H25L22 471Z", main);
            Path("M122 33V155M128 241V296M128 380V435", null, 0x000000, 3);
            Path("M17 480V440L21 436V472L27 476V480M28 480V473M32 480V474M44 480V471M57 480V475M129 457L133 461H145", null, 0x040507);
            Path("M3 0H145V17H3Z", right ? 0x2f3237 : 0x393d43);
            Path("M3 8H42L48 3H55L57 5H144V14H134L131 17H59L56 14H3Z", rail);
            Path("M3 9H45V13H3M31 9V14M20 9V12H41M50 4H130M50 13L54 7L58 13Z", null, 0x090c0e);
            Path("M80 10H140M53 15H128", null, 0x87919b, .65);
            dc.DrawRectangle(Brushes.Black, null, new Rect(3, 337, 142, 2));
        }

        void Path(string data, int? fill, int stroke = 0x050709, double thickness = 1) =>
            dc.DrawGeometry(fill is int color ? Paint(color) : null, new Pen(Paint(stroke), thickness), Geometry.Parse(data));

        static SolidColorBrush Paint(int rgb) => new(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    }
}
