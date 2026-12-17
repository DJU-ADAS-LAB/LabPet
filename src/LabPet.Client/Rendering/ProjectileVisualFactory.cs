using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using LabPet.Shared.Protocol;

namespace LabPet.Client.Rendering;

/// <summary>눈덩이 및 달걀 투사체의 손 보유·비행 비주얼을 생성하고 회전시킨다.</summary>
internal static class ProjectileVisualFactory
{
    private static readonly Geometry EggSilhouette = CreateEggSilhouette();
    private static readonly Brush SnowballHeldFill = Freeze(new RadialGradientBrush(
        Colors.White, Color.FromRgb(192, 219, 238)));
    private static readonly Brush EggShellFill = CreateEggShellBrush();
    private static readonly Brush EggShellStroke = Freeze(new SolidColorBrush(Color.FromRgb(196, 149, 106)));
    private static readonly Brush EggSpecularFill = Freeze(new SolidColorBrush(Color.FromArgb(196, 255, 255, 255)));
    private static readonly Brush EggSpeckleFill = Freeze(new SolidColorBrush(Color.FromArgb(62, 166, 121, 80)));

    /// <summary>투사체 종류에 맞는 경량 비주얼을 생성한다. 크기는 DIP 기준이다.</summary>
    internal static FrameworkElement CreateProjectileVisual(
        ThrowProjectileKind kind,
        double baseDiameterDip = 14,
        bool forFlight = true)
    {
        if (kind != ThrowProjectileKind.Egg)
        {
            return new Ellipse
            {
                Width = baseDiameterDip,
                Height = baseDiameterDip,
                Fill = forFlight ? Brushes.Snow : SnowballHeldFill,
                Stroke = forFlight ? Brushes.LightBlue : Brushes.White,
                StrokeThickness = forFlight ? 1.0 : 0.6,
                IsHitTestVisible = false,
                Focusable = false
            };
        }

        // 실제 달걀 비율(가로 1.0 : 세로 1.24)로 상단이 살짝 좁고 하단이 도톰한 실루엣을 구성한다.
        var scale = forFlight ? 1.12 : 1.04;
        var width = baseDiameterDip * 0.96 * scale;
        var height = baseDiameterDip * 1.24 * scale;
        var root = new Grid
        {
            Width = width,
            Height = height,
            IsHitTestVisible = false,
            Focusable = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(forFlight ? 0 : -18)
        };

        var viewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            IsHitTestVisible = false,
            Focusable = false
        };

        var canvas = new Canvas
        {
            Width = 16,
            Height = 20,
            IsHitTestVisible = false,
            Focusable = false
        };

        var shell = new Path
        {
            Data = EggSilhouette,
            Fill = EggShellFill,
            Stroke = EggShellStroke,
            StrokeThickness = 1.05,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false
        };
        canvas.Children.Add(shell);

        var highlight = new Ellipse
        {
            Width = 3.6,
            Height = 5.8,
            Fill = EggSpecularFill,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(-22),
            IsHitTestVisible = false
        };
        Canvas.SetLeft(highlight, 4.1);
        Canvas.SetTop(highlight, 4.2);
        canvas.Children.Add(highlight);

        var speckle1 = new Ellipse
        {
            Width = 1.3,
            Height = 1.3,
            Fill = EggSpeckleFill,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(speckle1, 10.6);
        Canvas.SetTop(speckle1, 9.8);
        canvas.Children.Add(speckle1);

        var speckle2 = new Ellipse
        {
            Width = 1.0,
            Height = 1.0,
            Fill = EggSpeckleFill,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(speckle2, 8.8);
        Canvas.SetTop(speckle2, 14.3);
        canvas.Children.Add(speckle2);

        viewbox.Child = canvas;
        root.Children.Add(viewbox);
        return root;
    }

    internal static void ResizeProjectileVisual(FrameworkElement visual, ThrowProjectileKind kind, double baseDiameterDip)
    {
        if (kind == ThrowProjectileKind.Egg)
        {
            visual.Width = baseDiameterDip * 0.96;
            visual.Height = baseDiameterDip * 1.24;
        }
        else
        {
            visual.Width = baseDiameterDip;
            visual.Height = baseDiameterDip;
        }
    }

    /// <summary>WPF 흑백 이모지(🥚)가 숫자 0처럼 보이는 문제를 방지하기 위한 선명한 버튼용 미니 달걀 아이콘.</summary>
    internal static FrameworkElement CreateButtonEggIcon(double sizeDip = 11.5)
    {
        var icon = CreateProjectileVisual(ThrowProjectileKind.Egg, baseDiameterDip: sizeDip, forFlight: false);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        if (icon.RenderTransform is RotateTransform rotate)
        {
            rotate.Angle = -10;
        }
        return icon;
    }

    internal static void UpdateFlightSpin(FrameworkElement visual, ThrowProjectileKind kind, double elapsedSeconds, bool clockwise)
    {
        if (kind != ThrowProjectileKind.Egg || visual.RenderTransform is not RotateTransform rotate) return;
        // 0.6초 비행 기준 약 2.3바퀴 회전해 날아가는 역동감을 준다.
        var degreesPerSecond = clockwise ? 1380.0 : -1380.0;
        rotate.Angle = (elapsedSeconds * degreesPerSecond) % 360.0;
    }

    internal static IProjectileImpactVisual CreateImpactVisual(ThrowProjectileKind kind) =>
        kind == ThrowProjectileKind.Egg ? new EggImpactVisual() : new SnowballImpactVisual();

    private static Geometry CreateEggSilhouette()
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(8.0, 1.0), isFilled: true, isClosed: true);
            ctx.BezierTo(new Point(12.2, 1.0), new Point(15.0, 7.6), new Point(14.8, 12.6), isStroked: true, isSmoothJoin: true);
            ctx.BezierTo(new Point(14.6, 16.9), new Point(11.8, 19.0), new Point(8.0, 19.0), isStroked: true, isSmoothJoin: true);
            ctx.BezierTo(new Point(4.2, 19.0), new Point(1.4, 16.9), new Point(1.2, 12.6), isStroked: true, isSmoothJoin: true);
            ctx.BezierTo(new Point(1.0, 7.6), new Point(3.8, 1.0), new Point(8.0, 1.0), isStroked: true, isSmoothJoin: true);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Brush CreateEggShellBrush()
    {
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.35, 0.28),
            Center = new Point(0.42, 0.36),
            RadiusX = 0.72,
            RadiusY = 0.72
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(255, 252, 245), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(247, 224, 194), 0.52));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(224, 182, 138), 1.0));
        brush.Freeze();
        return brush;
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
