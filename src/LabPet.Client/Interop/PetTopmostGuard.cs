using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace LabPet.Client.Interop;

/// <summary>포커스를 옮기지 않고 펫과 열린 최상위 팝업의 표시 순서를 함께 복구한다.</summary>
internal static class PetTopmostGuard
{
    private const int ExStyle = -20;
    private const int TopmostStyle = 0x00000008;
    private const uint NoMoveSizeActivateOwner = 0x0001 | 0x0002 | 0x0010 | 0x0200;
    private static readonly HashSet<Window> Pets = [];
    private static DispatcherTimer? _timer;

    internal static int AttachedCount => Pets.Count;
    internal static bool IsMonitoring => _timer?.IsEnabled == true;

    internal static void Attach(Window window)
    {
        window.Dispatcher.VerifyAccess();
        if (!Pets.Add(window)) return;
        window.Topmost = true;
        window.Loaded += OnVisible;
        window.IsVisibleChanged += OnVisibilityChanged;
        window.Closed += OnClosed;
        _timer ??= CreateTimer(window.Dispatcher);
        _timer.Start();
    }

    private static DispatcherTimer CreateTimer(Dispatcher dispatcher)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        timer.Tick += (_, _) => Refresh();
        return timer;
    }

    private static void OnVisible(object sender, RoutedEventArgs e) => Refresh();
    private static void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // IsVisibleChanged는 네이티브 ShowWindow보다 먼저 올 수 있다.
        if (sender is Window window && window.IsVisible)
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Refresh));
    }

    private static void OnClosed(object? sender, EventArgs e)
    {
        if (sender is not Window window) return;
        window.Loaded -= OnVisible;
        window.IsVisibleChanged -= OnVisibilityChanged;
        window.Closed -= OnClosed;
        Pets.Remove(window);
        if (Pets.Count == 0)
        {
            _timer?.Stop();
            _timer = null;
        }
    }

    internal static void Refresh()
    {
        var petHandles = Pets.Where(p => p.IsVisible && p.WindowState != WindowState.Minimized)
            .Select(p => new WindowInteropHelper(p).Handle).Where(h => h != IntPtr.Zero).ToHashSet();
        if (petHandles.Count == 0) return;

        // EnumWindows 순서(앞→뒤)를 보존해 입력창·말풍선을 펫 뒤로 보내지 않는다.
        var group = new List<IntPtr>();
        var foreignTopmostSeen = false;
        var needsRepair = false;
        var processId = (uint)Environment.ProcessId;
        EnumWindowsCallback callback = (handle, _) =>
        {
            if (!IsWindowVisible(handle) || IsIconic(handle)) return true;
            var topmost = (GetWindowLong(handle, ExStyle) & TopmostStyle) != 0;
            GetWindowThreadProcessId(handle, out var ownerProcess);
            if (ownerProcess != processId)
            {
                foreignTopmostSeen |= topmost;
                return true;
            }
            if (petHandles.Contains(handle))
                needsRepair |= !topmost || foreignTopmostSeen;
            if (topmost || petHandles.Contains(handle)) group.Add(handle);
            return true;
        };
        if (!EnumWindows(callback, IntPtr.Zero) || !needsRepair) return;
        for (var i = group.Count - 1; i >= 0; i--)
        {
            if (!SetWindowPos(group[i], new IntPtr(-1), 0, 0, 0, 0, NoMoveSizeActivateOwner))
                System.Diagnostics.Debug.WriteLine($"펫 최상위 복구 실패: {Marshal.GetLastWin32Error()}");
        }
        GC.KeepAlive(callback);
    }

    private delegate bool EnumWindowsCallback(IntPtr handle, IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr handle, int index);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);
}
