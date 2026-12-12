using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LabPet.Client.Interop;
using LabPet.Client.Rendering.Snowfall;

namespace LabPet.Client.Views;

/// <summary>
/// 모니터 1대 전체를 덮는 완전 클릭 투과(WS_EX_TRANSPARENT)·비활성 투명 눈 오버레이 창.
/// 자체 타이머를 두지 않고 DesktopSnowCoordinator가 일괄 갱신한다.
/// </summary>
internal sealed class DesktopSnowOverlayWindow : Window, IDisposable
{
    private const int WmMouseActivate = 0x0021;
    private const int WmNcHitTest = 0x0084;
    private const int MaNoActivate = 3;
    private const int HtTransparent = -1;

    private readonly DesktopSnowVisualHost _visualHost = new();
    private HwndSource? _source;
    private bool _closed;

    internal DesktopSnowOverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Topmost = true;
        SizeToContent = SizeToContent.Manual;
        Width = Height = 1;
        Content = _visualHost;
    }

    internal void BindSimulation(DesktopSnowSimulation simulation)
    {
        Dispatcher.VerifyAccess();
        if (!_closed)
        {
            _visualHost.Bind(simulation);
        }
    }

    internal void RequestRedraw()
    {
        Dispatcher.VerifyAccess();
        if (!_closed && IsVisible)
        {
            _visualHost.RequestRedraw();
        }
    }

    internal bool TryShowForMonitor(Rect monitorPhysical)
    {
        Dispatcher.VerifyAccess();
        if (_closed || monitorPhysical.IsEmpty || monitorPhysical.Width < 1 || monitorPhysical.Height < 1)
        {
            return false;
        }

        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (!Win32WindowHelper.IsValidWindowHandle(handle))
        {
            return false;
        }

        Win32WindowHelper.ApplyNonActivatingToolWindowStyle(this);
        Win32WindowHelper.SetClickThrough(this, true);

        if (!Win32WindowHelper.TrySetOverlayPhysicalBounds(this, monitorPhysical))
        {
            return false;
        }

        Show();
        if (Win32WindowHelper.TrySetOverlayPhysicalBounds(this, monitorPhysical))
        {
            return true;
        }

        Hide();
        return false;
    }

    internal bool TryGetSceneSizeDip(out Size sizeDip)
    {
        Dispatcher.VerifyAccess();
        sizeDip = default;
        if (_closed || !IsVisible)
        {
            return false;
        }

        var w = _visualHost.ActualWidth > 0 ? _visualHost.ActualWidth : ActualWidth;
        var h = _visualHost.ActualHeight > 0 ? _visualHost.ActualHeight : ActualHeight;
        if (!double.IsFinite(w) || !double.IsFinite(h) || w < 1.0 || h < 1.0)
        {
            return false;
        }

        sizeDip = new Size(w, h);
        return true;
    }

    internal bool TryScreenPhysicalToLocalDip(Point physicalPoint, out Point localDip)
    {
        Dispatcher.VerifyAccess();
        localDip = default;
        if (_closed || !IsVisible
            || !double.IsFinite(physicalPoint.X) || !double.IsFinite(physicalPoint.Y)
            || _source is not { IsDisposed: false }
            || !Win32WindowHelper.IsValidWindowHandle(_source.Handle))
        {
            return false;
        }

        var mapped = _visualHost.PointFromScreen(physicalPoint);
        if (!double.IsFinite(mapped.X) || !double.IsFinite(mapped.Y))
        {
            return false;
        }

        localDip = mapped;
        return true;
    }

    internal bool TryScreenPhysicalRectToLocalDip(Rect physicalRect, out Rect localDip)
    {
        localDip = Rect.Empty;
        if (physicalRect.IsEmpty || physicalRect.Width <= 0 || physicalRect.Height <= 0)
        {
            return false;
        }

        if (!TryScreenPhysicalToLocalDip(physicalRect.TopLeft, out var tl)
            || !TryScreenPhysicalToLocalDip(physicalRect.BottomRight, out var br))
        {
            return false;
        }

        var w = br.X - tl.X;
        var h = br.Y - tl.Y;
        if (w <= 0 || h <= 0)
        {
            return false;
        }

        localDip = new Rect(tl.X, tl.Y, w, h);
        return true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _source?.AddHook(WindowHook);
    }

    private static IntPtr WindowHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmMouseActivate)
        {
            handled = true;
            return new IntPtr(MaNoActivate);
        }

        if (message == WmNcHitTest)
        {
            handled = true;
            return new IntPtr(HtTransparent);
        }

        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _visualHost.Bind(null);
        if (_source is { IsDisposed: false })
        {
            _source.RemoveHook(WindowHook);
        }

        _source = null;
        Content = null;
        base.OnClosed(e);
    }

    public void Dispose()
    {
        Dispatcher.VerifyAccess();
        if (!_closed)
        {
            Close();
        }
    }
}
