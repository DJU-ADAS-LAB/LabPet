using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using LabPet.Client.Rendering;
using LabPet.Shared.Models;

namespace LabPet.Client.Views;

internal readonly record struct PetWindowDisplayMetrics(
    double NormalizedScale,
    double NormalizedOpacity,
    Size ViewportSize,
    Size WindowSize);

/// <summary>
/// 내 펫 창(<see cref="PetWindow"/>)과 방문 펫 창(<see cref="VisitorPetWindow"/>)이
/// 동일한 3D 뷰포트 크기·창 크기·투명도·하단 네임텍 위치를 공유하도록 계산하는 공통 헬퍼.
/// </summary>
internal static class PetDisplayLayoutHelper
{
    public const double BaseWindowWidth = 214.0;
    public const double BaseViewportHeight = 224.0;
    public const double MinimumWindowWidth = 180.0;
    public const double NameplateRowHeight = 28.0;
    public const double NameplateGap = 4.0;
    public const double MinPetOpacity = 0.25;
    public const double MaxPetOpacity = 1.0;

    /// <summary>
    /// 타이핑 미니 키보드(Y=-0.80, Z=1.04)와 바닥 회전 링 오라(Y=-0.78, Z=1.24)의 앞쪽 하단 기준점.
    /// 네임태그가 캐릭터 발바닥뿐 아니라 키보드·오라 효과도 가리지 않도록 함께 비교한다.
    /// </summary>
    public static readonly Point3D KeyboardAuraAnchor = new(0, -0.81, 1.12);

    public static double NormalizeOpacity(double opacity)
        => Math.Clamp(double.IsFinite(opacity) ? opacity : MaxPetOpacity, MinPetOpacity, MaxPetOpacity);

    public static Size ComputeViewportSize(double scale)
    {
        var clamped = PetProfile.NormalizePetScale(scale);
        return new Size(Math.Round(BaseWindowWidth * clamped), Math.Round(BaseViewportHeight * clamped));
    }

    public static PetWindowDisplayMetrics ComputeDisplayMetrics(
        double scale,
        double opacity,
        double nameplateRowHeight = NameplateRowHeight)
    {
        var clampedScale = PetProfile.NormalizePetScale(scale);
        var clampedOpacity = NormalizeOpacity(opacity);
        var viewportSize = ComputeViewportSize(clampedScale);
        var effectiveRowHeight = double.IsFinite(nameplateRowHeight) && nameplateRowHeight > 0
            ? nameplateRowHeight
            : NameplateRowHeight;
        var windowSize = new Size(
            Math.Max(MinimumWindowWidth, viewportSize.Width),
            viewportSize.Height + effectiveRowHeight);
        return new PetWindowDisplayMetrics(clampedScale, clampedOpacity, viewportSize, windowSize);
    }

    public static PetWindowDisplayMetrics ApplyScaleAndSize(
        Window window,
        FrameworkElement viewport,
        double scale,
        double opacity,
        double nameplateRowHeight = NameplateRowHeight,
        double horizontalAnchorRatio = 0.5)
    {
        var metrics = ComputeDisplayMetrics(scale, opacity, nameplateRowHeight);
        var previousWidth = double.IsFinite(window.Width) && window.Width > 0 ? window.Width : window.ActualWidth;
        var previousHeight = double.IsFinite(window.Height) && window.Height > 0 ? window.Height : window.ActualHeight;

        // 모든 배율에서 동일한 3D 뷰포트 종횡비를 유지해 상단(모자)·하단(키보드)이 잘리지 않도록 한다.
        viewport.Width = metrics.ViewportSize.Width;
        viewport.Height = metrics.ViewportSize.Height;
        window.Width = metrics.WindowSize.Width;
        window.Height = metrics.WindowSize.Height;

        if (window.IsLoaded && double.IsFinite(window.Left) && double.IsFinite(window.Top))
        {
            window.Left += (previousWidth - window.Width) * horizontalAnchorRatio;
            window.Top += previousHeight - window.Height;
        }

        return metrics;
    }

    /// <summary>모델 내부 좌표를 뷰포트 DIP로 투영한다. 화면 물리 픽셀 변환은 호출자가 PointToScreen으로 수행한다.</summary>
    internal static bool TryProjectPointToViewport(
        Viewport3D viewport, ModelVisual3D petVisual, Point3D modelPoint, out Point pointDip)
    {
        pointDip = default;
        if (!viewport.Dispatcher.CheckAccess() || !petVisual.Dispatcher.CheckAccess()) return false;
        if (petVisual.Content is null || viewport.Camera is null ||
            !double.IsFinite(viewport.ActualWidth) || viewport.ActualWidth <= 0 ||
            !double.IsFinite(viewport.ActualHeight) || viewport.ActualHeight <= 0 ||
            !double.IsFinite(modelPoint.X) || !double.IsFinite(modelPoint.Y) ||
            !double.IsFinite(modelPoint.Z) || !viewport.IsAncestorOf(petVisual)) return false;

        // Visual3D의 투영에는 Content 자체의 모델 변환이 포함되지 않으므로 한 번 적용한다.
        var visualPoint = petVisual.Content.Transform.Transform(modelPoint);
        if (!double.IsFinite(visualPoint.X) || !double.IsFinite(visualPoint.Y) ||
            !double.IsFinite(visualPoint.Z)) return false;
        var projection = petVisual.TransformToAncestor(viewport);
        if (!projection.TryTransform(visualPoint, out var projected) ||
            !double.IsFinite(projected.X) || !double.IsFinite(projected.Y)) return false;
        pointDip = projected;
        return true;
    }

    internal static bool TryGetSnowballBodyPhysical(Viewport3D viewport, ModelVisual3D model,
        PetRigHandle? rig, out Point position)
    {
        position = default;
        if (rig is null || rig.BodyBounds.IsEmpty) return false;
        var bounds = rig.BodyBounds;
        var center = new Point3D(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2);
        return TryProjectPhysical(viewport, model, rig.BodyTransform?.Transform(center) ?? center, out position);
    }

    internal static bool TryGetSnowballHandPhysical(Viewport3D viewport, ModelVisual3D model,
        PetRigHandle? rig, out Point position)
    {
        position = default;
        return rig is not null && rig.TryGetRightHandPosition(out var hand)
            && TryProjectPhysical(viewport, model, hand, out position);
    }

    /// <summary>
    /// 3D 펫 몸통/머리 상단 곡선(좌·중앙·우 상단 점)을 화면 물리 픽셀 사각형(Left, Top, Width, ArchHeight)으로 투영한다.
    /// </summary>
    internal static bool TryGetPetHeadTopPhysical(Viewport3D viewport, ModelVisual3D model,
        PetRigHandle? rig, out Rect headTopPhysical)
    {
        headTopPhysical = Rect.Empty;
        if (rig is null || rig.BodyBounds.IsEmpty)
        {
            return false;
        }

        var bounds = rig.BodyBounds;
        var centerX = bounds.X + bounds.SizeX * 0.5;
        var centerZ = bounds.Z + bounds.SizeZ * 0.5;
        var topY = bounds.Y + bounds.SizeY;
        var sideHalfX = bounds.SizeX * 0.34;
        var shoulderY = topY - bounds.SizeY * 0.10;

        var topCenter3D = new Point3D(centerX, topY, centerZ);
        var topLeft3D = new Point3D(centerX - sideHalfX, shoulderY, centerZ);
        var topRight3D = new Point3D(centerX + sideHalfX, shoulderY, centerZ);

        if (rig.BodyTransform is { } transform)
        {
            topCenter3D = transform.Transform(topCenter3D);
            topLeft3D = transform.Transform(topLeft3D);
            topRight3D = transform.Transform(topRight3D);
        }

        if (!TryProjectPhysical(viewport, model, topCenter3D, out var topCenter)
            || !TryProjectPhysical(viewport, model, topLeft3D, out var topLeft)
            || !TryProjectPhysical(viewport, model, topRight3D, out var topRight))
        {
            return false;
        }

        var left = Math.Min(topLeft.X, topRight.X);
        var right = Math.Max(topLeft.X, topRight.X);
        var width = right - left;
        if (width < 12.0)
        {
            return false;
        }

        var edgeY = Math.Max(topLeft.Y, topRight.Y);
        var crownY = Math.Min(topCenter.Y, edgeY);
        var archHeight = Math.Clamp(edgeY - crownY, 4.0, 24.0);
        headTopPhysical = new Rect(left, crownY, width, archHeight);
        return true;
    }

    private static bool TryProjectPhysical(Viewport3D viewport, ModelVisual3D model, Point3D point, out Point position)
    {
        position = default;
        if (PresentationSource.FromVisual(viewport) is null
            || !TryProjectPointToViewport(viewport, model, point, out var local)) return false;
        position = viewport.PointToScreen(local);
        return double.IsFinite(position.X) && double.IsFinite(position.Y);
    }

    public static bool TryComputeNameplateOffsetY(
        Viewport3D viewport,
        ModelVisual3D petVisual,
        Point3D nameplateAnchor,
        out double offsetDip)
    {
        offsetDip = 0;
        if (viewport.ActualHeight <= 0 || petVisual.Content is null)
        {
            return false;
        }

        var transform = petVisual.TransformToAncestor(viewport);
        if (!transform.TryTransform(nameplateAnchor, out var bodyAnchor))
        {
            return false;
        }

        var lowestY = bodyAnchor.Y;
        if (transform.TryTransform(KeyboardAuraAnchor, out var effectAnchor))
        {
            lowestY = Math.Max(lowestY, effectAnchor.Y);
        }

        offsetDip = Math.Min(0, lowestY + NameplateGap - viewport.ActualHeight);
        return true;
    }
}
