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
    private const uint GwHwndPrev = 3;
    private const int MaxFastWalkSteps = 64;
    private const uint NoMoveSizeActivateOwner = 0x0001 | 0x0002 | 0x0010 | 0x0200;
    internal static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(1000);
    private static readonly uint CurrentProcessId = (uint)Environment.ProcessId;
    private static readonly HashSet<Window> Pets = [];
    // UI 스레드 전용 재사용 버퍼로 주기 폴링 시 GC 할당을 제거한다.
    private static readonly HashSet<IntPtr> VisiblePetHandlesBuffer = [];
    private static readonly List<IntPtr> RepairGroupBuffer = new(16);
    private static readonly EnumWindowsCallback StaticEnumCallback = OnEnumWindow;
    private static bool _enumForeignTopmostSeen;
    private static bool _enumNeedsRepair;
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
            Interval = PollInterval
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
        VisiblePetHandlesBuffer.Clear();
        foreach (var pet in Pets)
        {
            if (!pet.IsVisible || pet.WindowState == WindowState.Minimized) continue;
            var handle = new WindowInteropHelper(pet).Handle;
            if (handle != IntPtr.Zero) VisiblePetHandlesBuffer.Add(handle);
        }

        if (VisiblePetHandlesBuffer.Count == 0) return;

        // 빠른 경로: 펫이 Topmost를 유지 중이고 펫 위쪽 Z-order에 타 프로세스 Topmost 창이 없으면 전체 EnumWindows를 생략한다.
        if (!DetectNeedsRepairFast())
        {
            return;
        }

        // EnumWindows 순서(앞→뒤)를 보존해 입력창·말풍선을 펫 뒤로 보내지 않는다.
        RepairGroupBuffer.Clear();
        _enumForeignTopmostSeen = false;
        _enumNeedsRepair = false;
        if (!EnumWindows(StaticEnumCallback, IntPtr.Zero) || !_enumNeedsRepair) return;
        for (var i = RepairGroupBuffer.Count - 1; i >= 0; i--)
        {
            if (!SetWindowPos(RepairGroupBuffer[i], new IntPtr(-1), 0, 0, 0, 0, NoMoveSizeActivateOwner))
                System.Diagnostics.Debug.WriteLine($"펫 최상위 복구 실패: {Marshal.GetLastWin32Error()}");
        }
    }

    private static bool DetectNeedsRepairFast()
    {
        foreach (var petHandle in VisiblePetHandlesBuffer)
        {
            if ((GetWindowLong(petHandle, ExStyle) & TopmostStyle) == 0)
            {
                return true;
            }

            // 현재 펫 창보다 Z-order 상위에 위치한 창만 역추적한다(정상 상태에서는 보통 0~수 개).
            var cursor = GetWindow(petHandle, GwHwndPrev);
            var steps = 0;
            while (cursor != IntPtr.Zero)
            {
                if (++steps > MaxFastWalkSteps)
                {
                    // 동시 Z-order 변경 등으로 순회가 길어지면 전체 EnumWindows 경로로 안전 폴백한다.
                    return true;
                }

                if (IsWindowVisible(cursor) && !IsIconic(cursor))
                {
                    var topmost = (GetWindowLong(cursor, ExStyle) & TopmostStyle) != 0;
                    if (topmost)
                    {
                        GetWindowThreadProcessId(cursor, out var ownerProcess);
                        if (ownerProcess != CurrentProcessId)
                        {
                            return true;
                        }
                    }
                }

                cursor = GetWindow(cursor, GwHwndPrev);
            }
        }

        return false;
    }

    private static bool OnEnumWindow(IntPtr handle, IntPtr parameter)
    {
        if (!IsWindowVisible(handle) || IsIconic(handle)) return true;
        var topmost = (GetWindowLong(handle, ExStyle) & TopmostStyle) != 0;
        GetWindowThreadProcessId(handle, out var ownerProcess);
        if (ownerProcess != CurrentProcessId)
        {
            _enumForeignTopmostSeen |= topmost;
            return true;
        }

        var isPet = VisiblePetHandlesBuffer.Contains(handle);
        if (isPet)
            _enumNeedsRepair |= !topmost || _enumForeignTopmostSeen;
        if (topmost || isPet) RepairGroupBuffer.Add(handle);
        return true;
    }

    private delegate bool EnumWindowsCallback(IntPtr handle, IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr handle, uint cmd);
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
