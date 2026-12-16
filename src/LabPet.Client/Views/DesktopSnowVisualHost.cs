using System.Windows;
using System.Windows.Media;
using LabPet.Client.Rendering.Snowfall;

namespace LabPet.Client.Views;

/// <summary>
/// 단일 OnRender(DrawingContext) 호출로 눈송이, 흩날림 눈가루, 표면 적설 높이맵을 저부하 일괄 렌더링한다.
/// 동결된 브러시·펜을 재사용해 프레임당 비주얼 트리 변경과 GC 할당을 최소화한다.
/// </summary>
internal sealed class DesktopSnowVisualHost : FrameworkElement
{
    private const float VisibleHeightThreshold = 0.12f;

    private static readonly Brush[] FlakeLayerBrushes =
    [
        CreateFrozenBrush(122, 232, 244, 255), // 원경
        CreateFrozenBrush(192, 242, 249, 255), // 중경
        CreateFrozenBrush(238, 255, 255, 255)  // 전경
    ];

    private static readonly Brush[] SheddingFadeBrushes =
    [
        CreateFrozenBrush(72, 236, 246, 255),
        CreateFrozenBrush(136, 244, 250, 255),
        CreateFrozenBrush(196, 250, 253, 255),
        CreateFrozenBrush(236, 255, 255, 255)
    ];

    private static readonly Brush DriftShadowBrush = CreateFrozenBrush(115, 108, 152, 206);
    private static readonly Brush DriftFillBrush = CreateFrozenDriftGradient();
    private static readonly Pen DriftHighlightPen = CreateFrozenPen(235, 255, 255, 255, 1.35);
    private static readonly TranslateTransform DriftShadowTransform = CreateFrozenTranslateTransform(0, 1.5);

    private DesktopSnowSimulation? _simulation;

    internal DesktopSnowVisualHost()
    {
        IsHitTestVisible = false;
        Focusable = false;
        SnapsToDevicePixels = false;
    }

    internal void Bind(DesktopSnowSimulation? simulation)
    {
        _simulation = simulation;
        InvalidateVisual();
    }

    internal void RequestRedraw() => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        var sim = _simulation;
        if (sim is null || !sim.HasVisualWork)
        {
            return;
        }

        // 1. 표면 적설 높이맵 렌더링 (하단 음영 → 눈 본체 → 상단 미세 하이라이트)
        var surfaces = sim.Surfaces;
        for (var i = 0; i < surfaces.Count; i++)
        {
            var surface = surfaces[i];
            if (surface.PeakHeightDip < VisibleHeightThreshold)
            {
                continue;
            }

            DrawSnowDrift(dc, surface);
        }

        // 2. 낙하 눈송이 일괄 렌더링
        var flakes = sim.Flakes;
        for (var i = 0; i < flakes.Length; i++)
        {
            ref readonly var f = ref flakes[i];
            if (!f.Active)
            {
                continue;
            }

            var brush = FlakeLayerBrushes[Math.Clamp((int)f.DepthLayer, 0, FlakeLayerBrushes.Length - 1)];
            dc.DrawEllipse(brush, null, new Point(f.X, f.Y), f.Radius, f.Radius);
        }

        // 3. 마우스 쓸기·창 이동 흩날림 눈가루 렌더링
        var shedding = sim.SheddingParticles;
        for (var i = 0; i < shedding.Length; i++)
        {
            ref readonly var p = ref shedding[i];
            if (!p.Active || p.MaxLifeSeconds <= 0f)
            {
                continue;
            }

            var lifeRatio = Math.Clamp(p.LifeSeconds / p.MaxLifeSeconds, 0f, 1f);
            var idx = Math.Min(SheddingFadeBrushes.Length - 1, (int)(lifeRatio * SheddingFadeBrushes.Length));
            dc.DrawEllipse(SheddingFadeBrushes[idx], null, new Point(p.X, p.Y), p.Radius, p.Radius);
        }
    }

    private static void DrawSnowDrift(DrawingContext dc, SnowDriftSurface surface)
    {
        var heights = surface.Heights;
        var count = heights.Length;
        if (count < 2)
        {
            return;
        }

        var fillGeometry = new StreamGeometry();
        var highlightGeometry = new StreamGeometry();

        using (var fillCtx = fillGeometry.Open())
        using (var hiCtx = highlightGeometry.Open())
        {
            var i = 0;
            while (i < count)
            {
                while (i < count && heights[i] < VisibleHeightThreshold)
                {
                    i++;
                }

                if (i >= count)
                {
                    break;
                }

                var start = i;
                while (i < count && heights[i] >= VisibleHeightThreshold)
                {
                    i++;
                }

                var end = i - 1;
                var leftEdgeX = start == 0
                    ? surface.LeftDip
                    : Math.Max(surface.LeftDip, surface.GetBinCenterX(start) - SnowDriftSurface.BinWidthDip * 0.6);
                var rightEdgeX = end == count - 1
                    ? surface.RightDip
                    : Math.Min(surface.RightDip, surface.GetBinCenterX(end) + SnowDriftSurface.BinWidthDip * 0.6);

                var leftBaseY = surface.GetBaselineY(leftEdgeX) + 1.2;
                var rightBaseY = surface.GetBaselineY(rightEdgeX) + 1.2;

                fillCtx.BeginFigure(new Point(leftEdgeX, leftBaseY), isFilled: true, isClosed: true);
                hiCtx.BeginFigure(new Point(leftEdgeX, leftBaseY - 0.8), isFilled: false, isClosed: false);

                // 상단 실루엣(좌→우, 3점 이동평균 스무딩으로 몽글한 곡선 표현)
                for (var bin = start; bin <= end; bin++)
                {
                    var bx = surface.GetBinCenterX(bin);
                    var hCenter = heights[bin];
                    var hLeft = bin > start ? heights[bin - 1] : hCenter * 0.5f;
                    var hRight = bin < end ? heights[bin + 1] : hCenter * 0.5f;
                    var smoothH = hLeft * 0.25f + hCenter * 0.50f + hRight * 0.25f;
                    var topY = surface.GetBaselineY(bx) - smoothH;
                    var pt = new Point(bx, topY);
                    fillCtx.LineTo(pt, isStroked: false, isSmoothJoin: true);
                    hiCtx.LineTo(new Point(bx, topY + 0.6), isStroked: true, isSmoothJoin: true);
                }

                fillCtx.LineTo(new Point(rightEdgeX, rightBaseY), isStroked: false, isSmoothJoin: true);
                hiCtx.LineTo(new Point(rightEdgeX, rightBaseY - 0.8), isStroked: true, isSmoothJoin: true);

                // 아치 곡선(펫 머리 등)이 있으면 바닥선도 곡선을 따라 닫는다.
                if (surface.ArchDip > 0.01)
                {
                    for (var bin = end; bin >= start; bin--)
                    {
                        var bx = surface.GetBinCenterX(bin);
                        fillCtx.LineTo(new Point(bx, surface.GetBaselineY(bx) + 1.4), isStroked: false, isSmoothJoin: true);
                    }
                }
            }
        }

        fillGeometry.Freeze();
        highlightGeometry.Freeze();

        // 은은한 하단 그림자(1.5 DIP 아래 오프셋, 동결된 정적 변환 재사용)
        dc.PushTransform(DriftShadowTransform);
        dc.DrawGeometry(DriftShadowBrush, null, fillGeometry);
        dc.Pop();

        dc.DrawGeometry(DriftFillBrush, null, fillGeometry);
        dc.DrawGeometry(null, DriftHighlightPen, highlightGeometry);
    }

    private static TranslateTransform CreateFrozenTranslateTransform(double offsetX, double offsetY)
    {
        var transform = new TranslateTransform(offsetX, offsetY);
        transform.Freeze();
        return transform;
    }

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateFrozenDriftGradient()
    {
        var brush = new LinearGradientBrush(
            Color.FromArgb(250, 255, 255, 255),
            Color.FromArgb(240, 214, 236, 255),
            new Point(0.5, 0.0),
            new Point(0.5, 1.0));
        brush.Freeze();
        return brush;
    }

    private static Pen CreateFrozenPen(byte a, byte r, byte g, byte b, double thickness)
    {
        var pen = new Pen(CreateFrozenBrush(a, r, g, b), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }
}
