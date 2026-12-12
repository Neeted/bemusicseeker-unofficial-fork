using System.Windows;
using BeMusicSeeker.Views;

namespace BeMusicSeeker.Tests;

/// <summary>実モニターを使わず、再生設定ポップアップの出現位置の規則を作業領域・基準矩形・自然な大きさの入力から検証します。</summary>
[TestClass]
public sealed class PopupPlacementCalculatorTests
{
    private const double WorkLeft = 0, WorkTop = 0, WorkWidth = 1000, WorkHeight = 800;

    /// <summary>
    /// 下・上・右・左・高さ制限の順序と、各配置の揃え方・寄せ方・作業領域内への包含を行ごとに確認します。
    /// 順序の取り違え、同じ空きでの上下の選択誤り、等号境界の判定誤り、はみ出しを検出します。
    /// </summary>
    [TestMethod]
    // C1: 下の空きが広く収まる→下。左=ボタン左、上=ボタン下、高さ=自然な高さ
    [DataRow(100, 100, 40, 30, 300, 200, 100, 130, 300, 200)]
    // C1: 高さ=下の空き（等号）
    [DataRow(100, 100, 40, 30, 300, 670, 100, 130, 300, 670)]
    // 上の方が広くても下に収まる場合に、空きの広さだけで上を選ぶ誤りを検出する。
    [DataRow(100, 500, 40, 30, 300, 200, 100, 530, 300, 200)]
    // C2: 下に収まらず上に収まる→上、下端=ボタン上
    [DataRow(100, 600, 40, 30, 300, 200, 100, 400, 300, 200)]
    // C3: 同じ空きで収まる→下
    [DataRow(100, 385, 40, 30, 300, 200, 100, 415, 300, 200)]
    // C4: 上下に収まらず右に収まる→右、左=ボタン右、上=ボタン上
    [DataRow(100, 385, 40, 30, 300, 400, 140, 385, 300, 400)]
    // C5: 右に出して下端が作業領域を越える→上へ寄せる
    [DataRow(100, 500, 40, 30, 300, 790, 140, 10, 300, 790)]
    // C6: 自然な高さが作業領域より高く右に収まる→高さ=作業領域高、上端=作業領域上端
    [DataRow(100, 385, 40, 30, 300, 900, 140, 0, 300, 800)]
    // C7: 右に収まらず左に収まる→右端=ボタン左
    [DataRow(700, 385, 40, 30, 500, 790, 200, 10, 500, 790)]
    // C9: 上下配置でボタンが右端付近→横を内側へ寄せる
    [DataRow(950, 100, 40, 30, 300, 200, 700, 130, 300, 200)]
    // C9: 上下配置でボタンが作業領域の左外にかかる→左端を作業領域の左端へ寄せる
    [DataRow(-20, 100, 40, 30, 300, 200, 0, 130, 300, 200)]
    public void Calculate_choosesSideAlignsAndKeepsInsideWorkArea(
        double anchorLeft, double anchorTop, double anchorWidth, double anchorHeight,
        double width, double height, double expectedLeft, double expectedTop, double expectedWidth, double expectedHeight)
    {
        var work = new Rect(WorkLeft, WorkTop, WorkWidth, WorkHeight);
        var anchor = new Rect(anchorLeft, anchorTop, anchorWidth, anchorHeight);
        Rect result = InitialBounds(work, anchor, new Size(width, height));
        Assert.AreEqual(new Rect(expectedLeft, expectedTop, expectedWidth, expectedHeight), result);
        Assert.IsTrue(work.Contains(result), "結果は常に作業領域内です。");
    }

    /// <summary>どこにも収まらない場合に、上下の広い側へ高さをその側の空きまで制限して出すことを確認します（C8）。</summary>
    [TestMethod]
    public void Calculate_limitsHeightToWiderVerticalSideWhenNothingFits()
    {
        var work = new Rect(0, 0, 1000, 800);
        // 下の空き=800-(300+30)=470、上の空き=300。右の空き=1000-(200+40)=760 < 幅、左の空き=200 < 幅。
        Rect below = InitialBounds(work, new Rect(200, 300, 40, 30), new Size(900, 780));
        Assert.AreEqual(new Rect(100, 330, 900, 470), below);
        // 上が広い配置: 上の空き=600、下の空き=170。
        Rect above = InitialBounds(work, new Rect(200, 600, 40, 30), new Size(900, 780));
        Assert.AreEqual(new Rect(100, 0, 900, 600), above);
        Assert.IsTrue(work.Contains(below) && work.Contains(above));
    }

    /// <summary>作業領域の原点が負（左側・上側のセカンダリ）でも、同じ規則で作業領域内に収まることを確認します（C10）。</summary>
    [TestMethod]
    public void Calculate_handlesNegativeWorkAreaOrigin()
    {
        var work = new Rect(-1920, -200, 1920, 1040);
        Rect below = InitialBounds(work, new Rect(-1000, -150, 40, 30), new Size(300, 400));
        Assert.AreEqual(new Rect(-1000, -120, 300, 400), below);
        Rect shifted = InitialBounds(work, new Rect(-30, 300, 30, 30), new Size(300, 900));
        Assert.IsTrue(work.Contains(shifted));
        Assert.AreEqual(new Rect(-330, -60, 300, 900), shifted);
    }

    /// <summary>基準矩形の位置・自然な大きさを広く振り、全ての結果が作業領域内に収まることを確認します（C11）。</summary>
    [TestMethod]
    public void Calculate_alwaysReturnsRectangleInsideWorkArea()
    {
        var work = new Rect(-500, -300, 1400, 900);
        foreach (double left in new double[] { -500, -480, 0, 600, 860 })
        {
            foreach (double top in new double[] { -300, -270, 100, 540, 570 })
            {
                foreach (Size size in new Size[] { new(50, 50), new(300, 400), new(300, 900), new(1500, 300), new(1500, 1000) })
                {
                    var anchor = new Rect(left, top, 40, 30);
                    Rect result = InitialBounds(work, anchor, size);
                    Assert.IsTrue(work.Contains(result), $"anchor={anchor}, size={size}, result={result}");
                }
            }
        }
    }

    /// <summary>
    /// 開いた後に幅が増えても、選んだ側を変えずに使える幅まで広げます。
    /// ボタンを覆う拡大、作業領域からのはみ出し、初回の幅のまま広がらない誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(480, 600, 560, 540, 560)]
    [DataRow(780, 600, 100, 680, 280)]
    [DataRow(480, 200, 100, 1000, 480)]
    public void WidthChangesStayOnTheOpeningSide(int buttonX, int height, int finalX, int limit, int intermediateX)
    {
        var work = new Rect(100, 0, 1000, 800);
        var button = new Rect(buttonX, 350, 80, 30);
        PopupPlacement placement = PopupPlacementCalculator.Calculate(work, button, new Size(400, height));
        Rect initial = placement.BoundsForWidth(400);
        foreach (int width in new[] { 400, 500, 1200 })
        {
            Rect bounds = placement.BoundsForWidth(width);
            Assert.AreEqual((double)Math.Min(width, limit), bounds.Width);
            Assert.AreEqual(initial.Top, bounds.Top);
            Assert.IsTrue(work.Contains(bounds));
            Assert.IsFalse(Rect.Intersect(bounds, button) is { Width: > 0, Height: > 0 });
        }

        Assert.AreEqual((double)intermediateX, placement.BoundsForWidth(500).Left);
        Assert.AreEqual((double)finalX, placement.BoundsForWidth(1200).Left);
    }

    private static Rect InitialBounds(Rect work, Rect anchor, Size size)
        => PopupPlacementCalculator.Calculate(work, anchor, size).BoundsForWidth(size.Width);
}
