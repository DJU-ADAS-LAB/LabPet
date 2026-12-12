using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace LabPet.Client.Interop;

/// <summary>
/// Z-Order 순서대로 수집된 일반 데스크톱 창의 물리 픽셀 외곽 정보.
/// </summary>
internal readonly record struct ScannedWindowRect(long HandleKey, Rect BoundsPhysical, bool IsStandardMaximized = false);

/// <summary>
/// 특정 모니터에 매핑된 가시 창 목록 및 전체화면 점유 여부 스냅샷.
/// </summary>
internal readonly record struct MonitorDesktopSnapshot(
    DisplayMonitorInfo Monitor,
    IReadOnlyList<ScannedWindowRect> WindowsTopToBottom,
    bool HasFullscreenWindow);

/// <summary>
/// Win32 EnumWindows + DWM 확장 프레임 경계로 실제로 화면에 보이는 일반 데스크톱 창 목록을 수집한다.
/// 자체 LabPet 창, 숨김/클로크 창, 툴팁·오버레이, Shell 바탕화면 창은 제외한다.
/// </summary>
internal static class DesktopWindowSurfaceScanner
{
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const int WsCaption = 0x00C00000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTransparent = 0x00000020;
    private const int WsExNoActivate = 0x08000000;
    private const int DwmwaExtendedFrameBounds = 9;
    private const int DwmwaCloaked = 14;
    private const int MaxScannedWindows = 128;
    private const double MinWindowWidthPhysical = 80.0;
    private const double MinWindowHeightPhysical = 40.0;
    private const double FullscreenEdgeTolerancePhysical = 2.0;

    private static readonly HashSet<string> ExcludedClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "DV2ControlHost",
        "Windows.UI.Core.CoreWindow",
        "ApplicationFrameInputSinkWindow",
        "Xaml_WindowedPopupClass",
        "EdgeUiInputTopWndClass",
        "ForegroundStaging",
        "MultitaskingViewFrame",
        "TaskListThumbnailWnd"
    };

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out NativeRect pvAttribute, int cbAttribute);

    /// <summary>
    /// 모든 활성 모니터에 대해 현재 보이는 일반 창 목록(Z-Order 최상위→최하위)을 수집한다.
    /// </summary>
    internal static IReadOnlyList<MonitorDesktopSnapshot> CaptureSnapshots(IReadOnlyList<DisplayMonitorInfo> monitors)
    {
        if (monitors.Count == 0)
        {
            return Array.Empty<MonitorDesktopSnapshot>();
        }

        var currentPid = (uint)Environment.ProcessId;
        var allVisibleWindows = new List<ScannedWindowRect>(32);
        var classBuffer = new StringBuilder(128);

        bool VisitWindow(IntPtr hWnd, IntPtr lParam)
        {
            if (allVisibleWindows.Count >= MaxScannedWindows)
            {
                return false;
            }

            if (hWnd == IntPtr.Zero || !IsWindowVisible(hWnd) || IsIconic(hWnd))
            {
                return true;
            }

            _ = GetWindowThreadProcessId(hWnd, out var pid);
            if (pid == currentPid)
            {
                return true;
            }

            var exStyle = GetWindowLong(hWnd, GwlExStyle);
            if ((exStyle & (WsExToolWindow | WsExTransparent | WsExNoActivate)) != 0)
            {
                return true;
            }

            if (IsWindowCloaked(hWnd))
            {
                return true;
            }

            classBuffer.Clear();
            var classLen = GetClassName(hWnd, classBuffer, classBuffer.Capacity);
            if (classLen > 0 && ExcludedClassNames.Contains(classBuffer.ToString(0, classLen)))
            {
                return true;
            }

            if (!TryGetVisualBounds(hWnd, out var bounds))
            {
                return true;
            }

            if (bounds.Width < MinWindowWidthPhysical || bounds.Height < MinWindowHeightPhysical)
            {
                return true;
            }

            var style = GetWindowLong(hWnd, GwlStyle);
            var isStandardMaximized = IsZoomed(hWnd) && (style & WsCaption) == WsCaption;

            allVisibleWindows.Add(new ScannedWindowRect(hWnd.ToInt64(), bounds, isStandardMaximized));
            return true;
        }

        _ = EnumWindows(VisitWindow, IntPtr.Zero);

        var snapshots = new List<MonitorDesktopSnapshot>(monitors.Count);
        foreach (var monitor in monitors)
        {
            var monRect = monitor.MonitorBounds;
            var monWindows = new List<ScannedWindowRect>();
            var hasFullscreen = false;

            foreach (var win in allVisibleWindows)
            {
                var intersection = Rect.Intersect(monRect, win.BoundsPhysical);
                if (intersection.IsEmpty || intersection.Width < 1.0 || intersection.Height < 1.0)
                {
                    continue;
                }

                monWindows.Add(win);

                // 제목 표시줄이 있는 일반 최대화(크게보기) 창은 작업표시줄 자동 숨김 환경에서도 전체화면 억제로 오판하지 않는다.
                if (IsFullscreenCoveringMonitor(win, monRect))
                {
                    hasFullscreen = true;
                }
            }

            snapshots.Add(new MonitorDesktopSnapshot(monitor, monWindows, hasFullscreen));
        }

        return snapshots;
    }

    internal static bool IsFullscreenCoveringMonitor(ScannedWindowRect win, Rect monRect)
        => !win.IsStandardMaximized
           && win.BoundsPhysical.Left <= monRect.Left + FullscreenEdgeTolerancePhysical
           && win.BoundsPhysical.Top <= monRect.Top + FullscreenEdgeTolerancePhysical
           && win.BoundsPhysical.Right >= monRect.Right - FullscreenEdgeTolerancePhysical
           && win.BoundsPhysical.Bottom >= monRect.Bottom - FullscreenEdgeTolerancePhysical;

    private static bool IsWindowCloaked(IntPtr hWnd)
    {
        try
        {
            return DwmGetWindowAttribute(hWnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetVisualBounds(IntPtr hWnd, out Rect bounds)
    {
        bounds = Rect.Empty;
        NativeRect nativeRect;
        var hasExtended = false;
        try
        {
            hasExtended = DwmGetWindowAttribute(hWnd, DwmwaExtendedFrameBounds, out nativeRect, Marshal.SizeOf<NativeRect>()) == 0;
        }
        catch
        {
            nativeRect = default;
        }

        if (!hasExtended && !GetWindowRect(hWnd, out nativeRect))
        {
            return false;
        }

        var width = (double)nativeRect.Right - nativeRect.Left;
        var height = (double)nativeRect.Bottom - nativeRect.Top;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        bounds = new Rect(nativeRect.Left, nativeRect.Top, width, height);
        return true;
    }
}
