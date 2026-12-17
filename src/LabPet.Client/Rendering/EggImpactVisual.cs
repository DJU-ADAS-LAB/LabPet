using System.Windows;
using System.Windows.Media;

namespace LabPet.Client.Rendering;

/// <summary>
/// 달걀 명중 시 4단계 파열(충격 섬광 → 지그재그 껍질 2쪽·파편 튀김 → 흰자 스플랫·물방울 → 노른자 탄성 착지·점성 흘러내림)을
/// 공용 UI 루프에서 타이머 없이 렌더링한다.
/// </summary>
internal sealed class EggImpactVisual : FrameworkElement, IProjectileImpactVisual
{
    internal const double LifetimeSeconds = 1.50;
    private const double CanvasSize = 164.0;
    private const double Center = CanvasSize / 2.0;

    private static readonly Brush BurstFill = Freeze(new SolidColorBrush(Color.FromArgb(230, 255, 247, 210)));
    private static readonly Pen BurstRingPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(210, 255, 222, 128)), 2.2));
    private static readonly Brush EggWhiteFill = Freeze(new SolidColorBrush(Color.FromArgb(238, 255, 253, 244)));
    private static readonly Pen EggWhiteOutlinePen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(145, 210, 196, 162)), 1.25)
    {
        LineJoin = PenLineJoin.Round
    });
    private static readonly Brush EggWhiteGlossFill = Freeze(new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)));

    private static readonly Brush YolkFill = CreateYolkBrush();
    private static readonly Brush YolkTrailFill = CreateYolkTrailBrush();
    private static readonly Pen YolkRimPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(185, 214, 106, 0)), 1.2));
    private static readonly Brush YolkGlossFill = Freeze(new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)));

    private static readonly Brush ShellOuterFill = CreateShellOuterBrush();
    private static readonly Brush ShellInnerFill = Freeze(new SolidColorBrush(Color.FromRgb(255, 249, 238)));
    private static readonly Pen ShellStrokePen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(186, 138, 94)), 1.25)
    {
        LineJoin = PenLineJoin.Round
    });

    private static readonly Geometry StarburstGeometry = CreateStarburstGeometry();
    private static readonly Geometry WhiteSplatGeometry = CreateWhiteSplatGeometry();
    private static readonly Geometry LeftShellHalfGeometry = CreateLeftShellHalfGeometry();
    private static readonly Geometry RightShellHalfGeometry = CreateRightShellHalfGeometry();
    private static readonly Geometry YolkGlossArcGeometry = CreateYolkGlossArcGeometry();

    private readonly record struct ShardSpec(double Vx, double Vy, double Gravity, double SpinRate, double Size, double InitialAngle);
    private readonly record struct DropletSpec(double AngleRad, double MaxDistance, double RadiusX, double RadiusY, double Sag);
    private readonly record struct DripSpec(double OffsetX, double StartY, double Width, double MaxLength, double DelaySeconds);

    private static readonly ShardSpec[] Shards =
    [
        new(-98, -76, 360, -540, 5.2, 12),
        new(104, -68, 370, 580, 4.9, -24),
        new(-118, -12, 330, -470, 4.1, 45),
        new(116, -4, 340, 490, 4.3, -62),
        new(-64, -108, 390, -640, 3.8, 84),
        new(58, -112, 380, 620, 3.6, -15),
        new(18, -120, 410, 510, 3.2, 30)
    ];

    private static readonly DropletSpec[] Droplets =
    [
        new(-2.65, 36, 3.6, 2.5, 9),
        new(-1.95, 42, 3.1, 2.2, 8),
        new(-0.95, 38, 3.8, 2.7, 10),
        new(-0.22, 44, 3.0, 2.1, 11),
        new(0.68, 39, 3.5, 2.5, 13),
        new(2.38, 35, 3.3, 2.3, 12)
    ];

    private static readonly DripSpec[] WhiteDrips =
    [
        new(-13.5, 13.0, 6.2, 24.0, 0.16),
        new(1.5, 17.0, 7.6, 33.0, 0.13),
        new(14.0, 12.0, 5.8, 21.0, 0.20)
    ];

    private double _elapsed;

    public bool IsComplete => _elapsed >= LifetimeSeconds;
    public double HalfExtentDip => Center;
    public FrameworkElement Element => this;

    internal EggImpactVisual()
    {
        Width = Height = CanvasSize;
        IsHitTestVisible = false;
        Focusable = false;
    }

    public void Advance(double deltaSeconds)
    {
        Dispatcher.VerifyAccess();
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0 || IsComplete) return;
        _elapsed = Math.Min(LifetimeSeconds, _elapsed + deltaSeconds);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (IsComplete) return;

        var fade = _elapsed < 1.12 ? 1.0 : 1.0 - SmoothStep((_elapsed - 1.12) / (LifetimeSeconds - 1.12));
        if (fade <= 0.001) return;

        dc.PushOpacity(fade);
        DrawImpactStarburst(dc);
        DrawEggWhiteSplatAndDrips(dc);
        DrawGoldenYolkAndDrip(dc);
        DrawCrackedShellHalvesAndShards(dc);
        dc.Pop();
    }

    private void DrawImpactStarburst(DrawingContext dc)
    {
        const double burstDuration = 0.16;
        if (_elapsed >= burstDuration) return;

        var p = _elapsed / burstDuration;
        var easeOut = 1.0 - (1.0 - p) * (1.0 - p) * (1.0 - p);
        var burstOpacity = (1.0 - p) * (1.0 - p * 0.35);

        dc.PushOpacity(burstOpacity);

        var ringRadius = 11.0 + 35.0 * easeOut;
        dc.DrawEllipse(null, BurstRingPen, new Point(Center, Center), ringRadius, ringRadius);

        var starScale = 0.35 + 0.92 * easeOut;
        var transform = new TransformGroup();
        transform.Children.Add(new ScaleTransform(starScale, starScale));
        transform.Children.Add(new RotateTransform(p * 18.0));
        transform.Children.Add(new TranslateTransform(Center, Center));
        dc.PushTransform(transform);
        dc.DrawGeometry(BurstFill, null, StarburstGeometry);
        dc.Pop();

        dc.Pop();
    }

    private void DrawEggWhiteSplatAndDrips(DrawingContext dc)
    {
        var splatElapsed = _elapsed - 0.015;
        if (splatElapsed <= 0) return;

        // 0.015~0.14초에 탄성 오버슈트(0.24 -> 1.18 -> 1.0)로 철퍼덕 퍼진다.
        var popScale = EvaluateElasticSplat(splatElapsed / 0.13);
        var sagProgress = SmoothStep((_elapsed - 0.16) / 1.14);
        var baseY = Center + 8.5 * sagProgress;

        // 사방으로 튄 작은 흰자 물방울 6개
        var dropOut = SmoothStep(splatElapsed / 0.15);
        foreach (var drop in Droplets)
        {
            var dist = drop.MaxDistance * (0.28 + 0.72 * dropOut);
            var dx = Math.Cos(drop.AngleRad) * dist;
            var dy = Math.Sin(drop.AngleRad) * dist + drop.Sag * sagProgress;
            var pt = new Point(Center + dx, Center + dy);
            var rx = drop.RadiusX * (0.55 + 0.45 * dropOut);
            var ry = drop.RadiusY * (0.55 + 0.45 * dropOut) * (1.0 + 0.25 * sagProgress);
            dc.DrawEllipse(EggWhiteFill, EggWhiteOutlinePen, pt, rx, ry);
        }

        // 아래로 주르륵 흘러내리는 흰자 3가닥 (외곽선 먼저 그린 뒤 본체 흰자로 이음매를 덮어 매끄럽게 연결)
        List<(StreamGeometry Geo, double X, double BulbY, double BulbR)>? activeDrips = null;
        foreach (var drip in WhiteDrips)
        {
            var dripP = SmoothStep((_elapsed - drip.DelaySeconds) / 1.08);
            if (dripP <= 0.01) continue;

            var x = Center + drip.OffsetX;
            var topY = baseY + drip.StartY - 6.0;
            var length = drip.MaxLength * dripP + 6.0;
            var bulbY = topY + length;
            var halfW = drip.Width * 0.54;
            var neckW = halfW * (0.52 - 0.14 * dripP);
            var bulbR = halfW * (0.82 + 0.30 * dripP);

            var stream = new StreamGeometry();
            using (var ctx = stream.Open())
            {
                ctx.BeginFigure(new Point(x - halfW, topY), true, true);
                ctx.BezierTo(new Point(x - neckW, topY + length * 0.50), new Point(x - bulbR, bulbY - bulbR * 0.42), new Point(x - bulbR, bulbY), true, true);
                ctx.ArcTo(new Point(x + bulbR, bulbY), new Size(bulbR, bulbR * 1.16), 0, isLargeArc: false, SweepDirection.Counterclockwise, true, true);
                ctx.BezierTo(new Point(x + bulbR, bulbY - bulbR * 0.42), new Point(x + neckW, topY + length * 0.50), new Point(x + halfW, topY), true, true);
            }

            stream.Freeze();
            dc.DrawGeometry(EggWhiteFill, EggWhiteOutlinePen, stream);
            (activeDrips ??= []).Add((stream, x, bulbY, bulbR));
        }

        // 유기적 웨이브 흰자 스플랫 본체 (외곽선 포함 → 이어서 드립 내부 채움으로 경계선 이음매 제거)
        var splatTransform = new TransformGroup();
        splatTransform.Children.Add(new ScaleTransform(popScale * (1.0 - 0.04 * sagProgress), popScale * (1.0 + 0.10 * sagProgress)));
        splatTransform.Children.Add(new TranslateTransform(Center, baseY));
        dc.PushTransform(splatTransform);
        dc.DrawGeometry(EggWhiteFill, EggWhiteOutlinePen, WhiteSplatGeometry);
        dc.Pop();

        if (activeDrips is not null)
        {
            foreach (var d in activeDrips)
            {
                dc.DrawGeometry(EggWhiteFill, null, d.Geo);
                dc.DrawEllipse(EggWhiteGlossFill, null, new Point(d.X - d.BulbR * 0.25, d.BulbY - d.BulbR * 0.18), d.BulbR * 0.30, d.BulbR * 0.38);
            }
        }

        // 본체 위 촉촉한 반사광
        dc.PushTransform(splatTransform);
        dc.DrawEllipse(EggWhiteGlossFill, null, new Point(-12.5, -10.0), 4.8, 2.5);
        dc.DrawEllipse(EggWhiteGlossFill, null, new Point(13.5, -5.5), 3.2, 1.8);
        dc.DrawEllipse(EggWhiteGlossFill, null, new Point(-6.0, 14.0), 2.4, 1.4);
        dc.Pop();
    }

    private void DrawGoldenYolkAndDrip(DrawingContext dc)
    {
        var yolkElapsed = _elapsed - 0.025;
        if (yolkElapsed <= 0) return;

        // 젤리처럼 찰지게 착지하며 탄성 진동(Squash & Stretch)
        var pop = Math.Min(1.0, yolkElapsed / 0.10);
        var wobble = Math.Sin(yolkElapsed * 29.0) * Math.Exp(-yolkElapsed * 7.2) * 0.18;
        var slide = SmoothStep((_elapsed - 0.18) / 1.12);

        var yolkCenterX = Center + 1.0 * Math.Sin(slide * Math.PI);
        var yolkCenterY = Center + 24.0 * slide;

        // 노른자가 흘러내리며 남기는 둥근 물방울형 황금 잔여 꼬리 (위쪽 각진 선 없이 자연스럽게 연결)
        if (slide > 0.03)
        {
            var topY = Center - 1.5;
            var capR = 4.6 * (1.0 - 0.26 * slide);
            var trail = new StreamGeometry();
            using (var ctx = trail.Open())
            {
                ctx.BeginFigure(new Point(Center - capR, topY + capR), true, true);
                ctx.ArcTo(new Point(Center + capR, topY + capR), new Size(capR, capR), 0, isLargeArc: false, SweepDirection.Clockwise, true, true);
                ctx.BezierTo(
                    new Point(Center + capR * 0.72, topY + (yolkCenterY - topY) * 0.56),
                    new Point(yolkCenterX + 9.4, yolkCenterY - 6.5),
                    new Point(yolkCenterX + 8.6, yolkCenterY),
                    true, true);
                ctx.LineTo(new Point(yolkCenterX - 8.6, yolkCenterY), true, true);
                ctx.BezierTo(
                    new Point(yolkCenterX - 9.4, yolkCenterY - 6.5),
                    new Point(Center - capR * 0.72, topY + (yolkCenterY - topY) * 0.56),
                    new Point(Center - capR, topY + capR),
                    true, true);
            }

            trail.Freeze();
            dc.DrawGeometry(YolkTrailFill, null, trail);
        }

        var scaleX = (0.28 + 0.72 * pop) * (1.0 + wobble) * (1.0 - 0.09 * slide);
        var scaleY = (0.28 + 0.72 * pop) * (1.0 - wobble) * (1.0 + 0.24 * slide);

        var transform = new TransformGroup();
        transform.Children.Add(new ScaleTransform(scaleX, scaleY));
        transform.Children.Add(new TranslateTransform(yolkCenterX, yolkCenterY));
        dc.PushTransform(transform);

        // 탱글한 노른자 본체
        dc.DrawEllipse(YolkFill, YolkRimPen, new Point(0, 0), 11.6, 11.0);
        // 촉촉한 윗곡선 반사광 + 보조 점 광택
        dc.DrawGeometry(YolkGlossFill, null, YolkGlossArcGeometry);
        dc.DrawEllipse(YolkGlossFill, null, new Point(2.8, -6.2), 1.45, 1.05);

        dc.Pop();
    }

    private void DrawCrackedShellHalvesAndShards(DrawingContext dc)
    {
        const double shellDuration = 0.66;
        if (_elapsed >= shellDuration) return;

        var t = _elapsed;
        var shellOpacity = t < 0.42 ? 1.0 : 1.0 - SmoothStep((t - 0.42) / (shellDuration - 0.42));

        dc.PushOpacity(shellOpacity);

        // 1) 좌측 상단 지그재그 깨진 껍질 반쪽
        var leftX = Center - 4.0 - 68.0 * t;
        var leftY = Center - 4.0 - 54.0 * t + 0.5 * 330.0 * t * t;
        var leftAngle = -14.0 - 255.0 * t;
        DrawShellHalf(dc, LeftShellHalfGeometry, leftX, leftY, leftAngle, isLeft: true);

        // 2) 우측 하단 지그재그 깨진 껍질 반쪽
        var rightX = Center + 4.0 + 72.0 * t;
        var rightY = Center + 1.0 - 44.0 * t + 0.5 * 345.0 * t * t;
        var rightAngle = 16.0 + 275.0 * t;
        DrawShellHalf(dc, RightShellHalfGeometry, rightX, rightY, rightAngle, isLeft: false);

        // 3) 7개 삼각 껍질 파편 튀김
        const double shardDuration = 0.56;
        if (t < shardDuration)
        {
            var shardOpacity = t < 0.34 ? 1.0 : 1.0 - SmoothStep((t - 0.34) / (shardDuration - 0.34));
            dc.PushOpacity(shardOpacity);
            foreach (var shard in Shards)
            {
                var sx = Center + shard.Vx * t;
                var sy = Center + shard.Vy * t + 0.5 * shard.Gravity * t * t;
                var angle = shard.InitialAngle + shard.SpinRate * t;
                var s = shard.Size * (1.0 - 0.18 * (t / shardDuration));

                var shardTransform = new TransformGroup();
                shardTransform.Children.Add(new RotateTransform(angle));
                shardTransform.Children.Add(new TranslateTransform(sx, sy));
                dc.PushTransform(shardTransform);

                var tri = new StreamGeometry();
                using (var ctx = tri.Open())
                {
                    ctx.BeginFigure(new Point(0, -s), true, true);
                    ctx.LineTo(new Point(s * 0.92, s * 0.65), true, true);
                    ctx.LineTo(new Point(-s * 0.78, s * 0.48), true, true);
                }

                tri.Freeze();
                dc.DrawGeometry(ShellOuterFill, ShellStrokePen, tri);
                dc.Pop();
            }

            dc.Pop();
        }

        dc.Pop();
    }

    private static void DrawShellHalf(DrawingContext dc, Geometry geometry, double x, double y, double angle, bool isLeft)
    {
        var transform = new TransformGroup();
        transform.Children.Add(new RotateTransform(angle));
        transform.Children.Add(new TranslateTransform(x, y));
        dc.PushTransform(transform);

        // 안쪽 밝은 막 느낌을 살짝 깔고 바깥 껍질을 덮는다.
        dc.DrawEllipse(ShellInnerFill, null, new Point(isLeft ? 1.2 : -1.2, isLeft ? 0.8 : -0.8), 6.2, 3.2);
        dc.DrawGeometry(ShellOuterFill, ShellStrokePen, geometry);
        dc.Pop();
    }

    private static double EvaluateElasticSplat(double t)
    {
        if (t <= 0) return 0.22;
        if (t >= 1.0) return 1.0;
        if (t < 0.62)
        {
            var u = t / 0.62;
            return 0.22 + 0.96 * (1.0 - (1.0 - u) * (1.0 - u));
        }

        var settle = (t - 0.62) / 0.38;
        return 1.18 - 0.18 * SmoothStep(settle);
    }

    private static double SmoothStep(double value)
    {
        var t = Math.Clamp(value, 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static Brush CreateYolkBrush()
    {
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.35, 0.30),
            Center = new Point(0.42, 0.38),
            RadiusX = 0.72,
            RadiusY = 0.72
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(255, 238, 122), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(255, 188, 28), 0.48));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(235, 124, 0), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateYolkTrailBrush()
    {
        var brush = new LinearGradientBrush(
            Color.FromArgb(140, 255, 206, 72),
            Color.FromArgb(232, 255, 174, 24),
            new Point(0.5, 0.0),
            new Point(0.5, 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateShellOuterBrush()
    {
        var brush = new LinearGradientBrush(
            Color.FromRgb(255, 251, 242),
            Color.FromRgb(233, 198, 160),
            new Point(0.1, 0.1),
            new Point(0.9, 0.9));
        brush.Freeze();
        return brush;
    }

    private static Geometry CreateStarburstGeometry()
    {
        const int points = 10;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            for (var i = 0; i < points * 2; i++)
            {
                var angle = i * Math.PI / points - Math.PI / 2;
                var radius = i % 2 == 0 ? (i % 4 == 0 ? 34.0 : 26.0) : 11.5;
                var pt = new Point(Math.Cos(angle) * radius, Math.Sin(angle) * radius);
                if (i == 0) ctx.BeginFigure(pt, true, true);
                else ctx.LineTo(pt, true, false);
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private static Geometry CreateWhiteSplatGeometry()
    {
        // 비대칭 7엽 철퍼덕 스플랫 윤곽: 돌출 엽(26~33 DIP)과 오목 골(16~19 DIP)을 교차해 진짜 튄 흰자 질감을 낸다.
        Point[] anchors =
        [
            new(-3, -29),
            new(9, -18),
            new(24, -24),
            new(20, -9),
            new(33, 1),
            new(20, 10),
            new(24, 23),
            new(10, 19),
            new(1, 29),
            new(-10, 19),
            new(-24, 22),
            new(-19, 8),
            new(-31, -2),
            new(-19, -11),
            new(-23, -23),
            new(-10, -18)
        ];

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var count = anchors.Length;
            var start = Mid(anchors[count - 1], anchors[0]);
            ctx.BeginFigure(start, true, true);
            for (var i = 0; i < count; i++)
            {
                var ctrl = anchors[i];
                var next = anchors[(i + 1) % count];
                ctx.QuadraticBezierTo(ctrl, Mid(ctrl, next), true, true);
            }
        }

        geometry.Freeze();
        return geometry;

        static Point Mid(Point a, Point b) => new((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
    }

    private static Geometry CreateLeftShellHalfGeometry()
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(-10.5, 2.0), true, true);
            ctx.BezierTo(new Point(-9.5, -8.5), new Point(-3.5, -13.0), new Point(2.0, -12.0), true, true);
            ctx.BezierTo(new Point(7.0, -11.0), new Point(10.0, -5.5), new Point(10.0, -0.5), true, true);
            // 지그재그 균열선
            ctx.LineTo(new Point(5.8, 3.0), true, false);
            ctx.LineTo(new Point(2.2, -1.6), true, false);
            ctx.LineTo(new Point(-2.0, 3.6), true, false);
            ctx.LineTo(new Point(-6.2, -0.8), true, false);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Geometry CreateRightShellHalfGeometry()
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(-10.0, -1.0), true, true);
            // 지그재그 균열선 (윗쪽)
            ctx.LineTo(new Point(-5.6, 2.4), true, false);
            ctx.LineTo(new Point(-1.6, -2.5), true, false);
            ctx.LineTo(new Point(2.6, 2.2), true, false);
            ctx.LineTo(new Point(6.4, -2.2), true, false);
            ctx.LineTo(new Point(10.5, -0.4), true, false);
            // 둥근 하단 껍질 컵
            ctx.BezierTo(new Point(10.2, 7.6), new Point(5.8, 12.6), new Point(0.0, 12.6), true, true);
            ctx.BezierTo(new Point(-5.8, 12.6), new Point(-10.2, 7.4), new Point(-10.0, -1.0), true, true);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Geometry CreateYolkGlossArcGeometry()
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(-6.6, -2.2), true, true);
            ctx.BezierTo(new Point(-6.2, -6.2), new Point(-3.0, -7.8), new Point(0.2, -7.2), true, true);
            ctx.BezierTo(new Point(-2.4, -5.6), new Point(-4.0, -4.0), new Point(-4.5, -1.3), true, true);
            ctx.QuadraticBezierTo(new Point(-5.8, -0.8), new Point(-6.6, -2.2), true, true);
        }

        geometry.Freeze();
        return geometry;
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
