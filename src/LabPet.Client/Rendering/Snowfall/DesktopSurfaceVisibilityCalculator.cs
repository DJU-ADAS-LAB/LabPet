using System.Windows;

namespace LabPet.Client.Rendering.Snowfall;

/// <summary>
/// Z-Order로 정렬된 창 사각형 목록과 작업 영역, 펫 머리 좌표를 받아
/// 실제로 눈이 떨어져 쌓일 수 있는 비가림(Visible) 표면 구간을 계산하는 순수 기하 계산기.
/// </summary>
public static class DesktopSurfaceVisibilityCalculator
{
    public const double WindowCornerInsetDip = 6.0;
    public const double MinVisibleWindowSegmentDip = 80.0;
    public const double TopEdgeMaximizedMarginDip = 4.0;
    public const double TaskbarClearanceDip = 8.0;
    public const float TaskbarMaxSnowHeightDip = 22.0f;
    public const float WindowMaxSnowHeightDip = 12.0f;
    public const float PetHeadMaxSnowHeightDip = 10.0f;

    public readonly record struct WindowOcclusionRect(long HandleKey, Rect LocalRectDip);

    /// <summary>
    /// 모니터 로컬 DIP 좌표계에서 작업표시줄·노출된 창 상단 테두리·펫 머리 표면을 계산한다.
    /// </summary>
    public static IReadOnlyList<SnowSurfaceSpec> ComputeVisibleSurfaces(
        Rect sceneBoundsDip,
        Rect workAreaLocalDip,
        IReadOnlyList<WindowOcclusionRect> windowsTopToBottom,
        Rect? petHeadLocalDip)
    {
        var surfaces = new List<SnowSurfaceSpec>(16);
        if (sceneBoundsDip.IsEmpty || sceneBoundsDip.Width < 1.0 || sceneBoundsDip.Height < 1.0)
        {
            return surfaces;
        }

        // 1. 작업표시줄 상단(또는 화면 최하단) 기본 바닥 표면
        var clampedWorkBottom = Math.Clamp(workAreaLocalDip.Bottom, sceneBoundsDip.Top + 16.0, sceneBoundsDip.Bottom);
        var taskbarTopY = clampedWorkBottom < sceneBoundsDip.Bottom - 2.0
            ? clampedWorkBottom
            : sceneBoundsDip.Bottom;

        surfaces.Add(new SnowSurfaceSpec(
            Key: "taskbar",
            Kind: SnowSurfaceKind.Taskbar,
            LeftDip: sceneBoundsDip.Left,
            RightDip: sceneBoundsDip.Right,
            TopDip: taskbarTopY,
            MaxSnowHeightDip: TaskbarMaxSnowHeightDip));

        // 2. 열려 있는 일반 창 상단 테두리 (Z-Order 위→아래 가림 클리핑 적용)
        var occluders = new List<Rect>(windowsTopToBottom.Count);
        var segments = new List<(double Left, double Right)>(8);
        var nextSegments = new List<(double Left, double Right)>(8);

        foreach (var win in windowsTopToBottom)
        {
            var rect = win.LocalRectDip;
            if (rect.IsEmpty || rect.Width < MinVisibleWindowSegmentDip || rect.Height < 24.0)
            {
                continue;
            }

            var edgeY = rect.Top;
            var edgeLeft = Math.Max(sceneBoundsDip.Left, rect.Left + WindowCornerInsetDip);
            var edgeRight = Math.Min(sceneBoundsDip.Right, rect.Right - WindowCornerInsetDip);

            // 모니터 최상단에 붙은 최대화 창이나 작업표시줄 아래 창은 상단에 눈이 쌓일 공간이 없으므로 제외하되 가림 사각형으로는 유지
            var eligibleTopEdge = edgeY > sceneBoundsDip.Top + TopEdgeMaximizedMarginDip
                && edgeY < taskbarTopY - TaskbarClearanceDip
                && edgeRight - edgeLeft >= MinVisibleWindowSegmentDip;

            if (eligibleTopEdge)
            {
                segments.Clear();
                segments.Add((edgeLeft, edgeRight));

                foreach (var occ in occluders)
                {
                    if (occ.Top - 1.0 > edgeY || occ.Bottom < edgeY)
                    {
                        continue;
                    }

                    nextSegments.Clear();
                    foreach (var (segL, segR) in segments)
                    {
                        if (occ.Right <= segL || occ.Left >= segR)
                        {
                            nextSegments.Add((segL, segR));
                            continue;
                        }

                        if (occ.Left > segL)
                        {
                            nextSegments.Add((segL, occ.Left));
                        }

                        if (occ.Right < segR)
                        {
                            nextSegments.Add((occ.Right, segR));
                        }
                    }

                    (segments, nextSegments) = (nextSegments, segments);
                    if (segments.Count == 0)
                    {
                        break;
                    }
                }

                var segIndex = 0;
                foreach (var (segL, segR) in segments)
                {
                    if (segR - segL < MinVisibleWindowSegmentDip)
                    {
                        continue;
                    }

                    surfaces.Add(new SnowSurfaceSpec(
                        Key: $"hwnd:{win.HandleKey:X}:{segIndex}",
                        Kind: SnowSurfaceKind.WindowTopEdge,
                        LeftDip: segL,
                        RightDip: segR,
                        TopDip: edgeY,
                        MaxSnowHeightDip: WindowMaxSnowHeightDip));
                    segIndex++;
                }
            }

            occluders.Add(rect);
        }

        // 3. LabPet 펫 머리 위 아치 표면
        if (petHeadLocalDip is { IsEmpty: false } head)
        {
            var headLeft = Math.Max(sceneBoundsDip.Left, head.Left);
            var headRight = Math.Min(sceneBoundsDip.Right, head.Right);
            if (headRight - headLeft >= 24.0
                && head.Top > sceneBoundsDip.Top + 4.0
                && head.Top < sceneBoundsDip.Bottom - 8.0)
            {
                surfaces.Add(new SnowSurfaceSpec(
                    Key: "pet:local",
                    Kind: SnowSurfaceKind.PetHead,
                    LeftDip: headLeft,
                    RightDip: headRight,
                    TopDip: head.Top,
                    MaxSnowHeightDip: PetHeadMaxSnowHeightDip,
                    ArchDip: Math.Clamp(head.Height, 4.0, 14.0)));
            }
        }

        return surfaces;
    }
}
