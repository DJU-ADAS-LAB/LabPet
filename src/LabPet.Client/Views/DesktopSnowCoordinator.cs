using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using LabPet.Client.Diagnostics;
using LabPet.Client.Interop;
using LabPet.Client.Rendering.Snowfall;
using LabPet.Client.Solo;
using Microsoft.Win32;

namespace LabPet.Client.Views;

/// <summary>
/// 모든 연결 모니터의 자리비움 눈 내림·적설 오버레이 생명주기, 표면 스캔, 마우스 흩날림 및 절전 억제를 통합 관리한다.
/// 유휴가 아닐 때(Inactive)는 오버레이 창과 타이머를 완전히 해제해 백그라운드 부하를 남기지 않는다.
/// </summary>
internal sealed class DesktopSnowCoordinator : IDisposable
{
    private static readonly TimeSpan SnowingFrameInterval = TimeSpan.FromMilliseconds(33); // 약 30fps
    private static readonly TimeSpan MeltingFrameInterval = TimeSpan.FromMilliseconds(16); // 약 60fps (마우스 흩날림 반응성)
    private static readonly TimeSpan SuppressedRetryInterval = TimeSpan.FromSeconds(1.5); // 일시 억제 해제 감지용 저부하 폴링(수면 중 세션 없을 때만 가동)
    private const double SnowingSurfaceScanIntervalSeconds = 0.50;
    private const double MeltingSurfaceScanIntervalSeconds = 0.20;

    private sealed class MonitorSession : IDisposable
    {
        public required string DeviceKey { get; init; }
        public required Rect MonitorBoundsPhysical { get; set; }
        public required DesktopSnowOverlayWindow Overlay { get; init; }
        public required DesktopSnowSimulation Simulation { get; init; }

        public void Dispose()
        {
            Simulation.StopImmediately();
            Overlay.Dispose();
        }
    }

    private readonly PetWindow _petWindow;
    private readonly ISystemActivityStateProvider _activityState;
    private readonly DispatcherTimer _frameTimer;
    private readonly DispatcherTimer _retryTimer;
    private readonly Dictionary<string, MonitorSession> _sessions = new(StringComparer.OrdinalIgnoreCase);

    private bool _isEnabled = true;
    private bool _isSleeping;
    private bool _isPomodoroFocusing;
    private bool _disposed;
    private long _lastTickTimestamp;
    private double _secondsSinceSurfaceScan;

    internal DesktopSnowCoordinator(
        PetWindow petWindow,
        ISystemActivityStateProvider activityState,
        bool initiallyEnabled,
        bool initiallyFocusing)
    {
        _petWindow = petWindow;
        _activityState = activityState;
        _isEnabled = initiallyEnabled;
        _isPomodoroFocusing = initiallyFocusing;

        _frameTimer = new DispatcherTimer(DispatcherPriority.Render, _petWindow.Dispatcher)
        {
            Interval = SnowingFrameInterval
        };
        _frameTimer.Tick += OnFrameTick;

        _retryTimer = new DispatcherTimer(DispatcherPriority.Background, _petWindow.Dispatcher)
        {
            Interval = SuppressedRetryInterval
        };
        _retryTimer.Tick += OnRetryTick;

        _isSleeping = _petWindow.IsLocalSleeping;
        _petWindow.LocalSleepStateChanged += OnPetSleepStateChanged;
        _petWindow.Closing += OnPetWindowClosing;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        if (_isSleeping && _isEnabled && !_isPomodoroFocusing)
        {
            TryStartSnowing();
        }
    }

    internal void SetEnabled(bool enabled)
    {
        if (_disposed || _petWindow.Dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (!_petWindow.Dispatcher.CheckAccess())
        {
            _petWindow.Dispatcher.BeginInvoke(() => SetEnabled(enabled));
            return;
        }

        if (_isEnabled == enabled)
        {
            return;
        }

        _isEnabled = enabled;
        if (!_isEnabled)
        {
            StopAllImmediately();
        }
        else if (_isSleeping)
        {
            TryStartSnowing();
        }
    }

    internal void SetPomodoroFocusing(bool isFocusing)
    {
        if (_disposed || _petWindow.Dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (!_petWindow.Dispatcher.CheckAccess())
        {
            _petWindow.Dispatcher.BeginInvoke(() => SetPomodoroFocusing(isFocusing));
            return;
        }

        if (_isPomodoroFocusing == isFocusing)
        {
            return;
        }

        _isPomodoroFocusing = isFocusing;
        if (_isPomodoroFocusing)
        {
            StopAllImmediately();
        }
        else if (_isSleeping && _isEnabled)
        {
            TryStartSnowing();
        }
    }

    private void OnPetSleepStateChanged(object? sender, bool isSleeping)
    {
        if (_disposed || _petWindow.Dispatcher.HasShutdownStarted)
        {
            return;
        }

        _isSleeping = isSleeping;
        if (isSleeping)
        {
            TryStartSnowing();
        }
        else
        {
            BeginMeltingAll();
        }
    }

    private void TryStartSnowing()
    {
        if (_disposed || !_isEnabled || _isPomodoroFocusing || !_isSleeping)
        {
            _retryTimer.Stop();
            return;
        }

        if (!_petWindow.IsVisible
            || _activityState.IsSessionLocked
            || _activityState.IsSystemSuspended
            || Win32WindowHelper.IsFullscreenOrPresentationActive())
        {
            EnsureRetryTimerIfSleeping();
            return;
        }

        try
        {
            var monitors = Win32WindowHelper.GetAllMonitors();
            if (monitors.Count == 0)
            {
                EnsureRetryTimerIfSleeping();
                return;
            }

            var snapshots = DesktopWindowSurfaceScanner.CaptureSnapshots(monitors);
            Rect? petHeadPhysical = _petWindow.TryGetPetHeadSnowBoundsPhysical(out var headRect)
                ? headRect
                : null;

            foreach (var snapshot in snapshots)
            {
                if (snapshot.HasFullscreenWindow)
                {
                    RemoveSession(snapshot.Monitor.DeviceKey);
                    continue;
                }

                var session = GetOrCreateSession(snapshot.Monitor);
                if (session is null)
                {
                    continue;
                }

                session.Simulation.StartSnowing();
                ApplySnapshotToSession(session, snapshot, petHeadPhysical);
                session.Overlay.RequestRedraw();
            }

            if (_sessions.Count == 0)
            {
                EnsureRetryTimerIfSleeping();
                return;
            }

            _retryTimer.Stop();
            _lastTickTimestamp = Stopwatch.GetTimestamp();
            _secondsSinceSurfaceScan = 0.0;
            _frameTimer.Interval = SnowingFrameInterval;
            if (!_frameTimer.IsEnabled)
            {
                _frameTimer.Start();
            }
        }
        catch (Exception ex)
        {
            CrashLogWriter.Write("DesktopSnowCoordinator.Start", ex);
            StopAllImmediately(allowRetryWhileSleeping: false);
        }
    }

    private void BeginMeltingAll()
    {
        _retryTimer.Stop();
        if (_sessions.Count == 0)
        {
            return;
        }

        foreach (var session in _sessions.Values)
        {
            session.Simulation.BeginMelting();
        }

        _frameTimer.Interval = MeltingFrameInterval;
        _secondsSinceSurfaceScan = MeltingSurfaceScanIntervalSeconds;
        if (!_frameTimer.IsEnabled)
        {
            _lastTickTimestamp = Stopwatch.GetTimestamp();
            _frameTimer.Start();
        }
    }

    private void OnRetryTick(object? sender, EventArgs e)
    {
        if (_disposed || !_isSleeping || !_isEnabled || _isPomodoroFocusing || _sessions.Count > 0)
        {
            _retryTimer.Stop();
            return;
        }

        TryStartSnowing();
    }

    private void EnsureRetryTimerIfSleeping()
    {
        if (!_disposed && _isSleeping && _isEnabled && !_isPomodoroFocusing && _sessions.Count == 0)
        {
            if (!_retryTimer.IsEnabled)
            {
                _retryTimer.Start();
            }
        }
        else
        {
            _retryTimer.Stop();
        }
    }

    private void OnFrameTick(object? sender, EventArgs e)
    {
        if (_disposed || _sessions.Count == 0)
        {
            StopAllImmediately(allowRetryWhileSleeping: _isSleeping);
            return;
        }

        if (!_isEnabled || _isPomodoroFocusing)
        {
            StopAllImmediately(allowRetryWhileSleeping: false);
            return;
        }

        if (_activityState.IsSessionLocked || _activityState.IsSystemSuspended)
        {
            StopAllImmediately(allowRetryWhileSleeping: _isSleeping);
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var dt = _lastTickTimestamp == 0
            ? 0.016
            : Math.Clamp(Stopwatch.GetElapsedTime(_lastTickTimestamp, now).TotalSeconds, 0.001, 0.1);
        _lastTickTimestamp = now;

        try
        {
            var isAnyMelting = false;
            foreach (var s in _sessions.Values)
            {
                if (s.Simulation.Phase == DesktopSnowPhase.Melting)
                {
                    isAnyMelting = true;
                    break;
                }
            }

            var scanInterval = isAnyMelting ? MeltingSurfaceScanIntervalSeconds : SnowingSurfaceScanIntervalSeconds;
            _secondsSinceSurfaceScan += dt;
            if (_secondsSinceSurfaceScan >= scanInterval)
            {
                _secondsSinceSurfaceScan = 0.0;
                if (Win32WindowHelper.IsFullscreenOrPresentationActive())
                {
                    StopAllImmediately(allowRetryWhileSleeping: _isSleeping);
                    return;
                }

                RefreshAllMonitorSurfaces();
                if (_sessions.Count == 0)
                {
                    StopAllImmediately(allowRetryWhileSleeping: _isSleeping);
                    return;
                }
            }

            // 마우스 커서 이동에 따른 흩날림 반영 (Melting 중 및 복귀 직후)
            if (isAnyMelting && Win32WindowHelper.TryGetGlobalCursorPosition(out var cursorPhysical))
            {
                foreach (var session in _sessions.Values)
                {
                    if (session.MonitorBoundsPhysical.Contains(cursorPhysical)
                        && session.Overlay.TryScreenPhysicalToLocalDip(cursorPhysical, out var cursorDip))
                    {
                        session.Simulation.UpdatePointer(cursorDip, dt);
                    }
                }
            }

            var anyVisualWork = false;
            foreach (var session in _sessions.Values.ToArray())
            {
                session.Simulation.Advance(dt);
                if (session.Simulation.HasVisualWork)
                {
                    session.Overlay.RequestRedraw();
                    anyVisualWork = true;
                }
                else
                {
                    RemoveSession(session.DeviceKey);
                }
            }

            if (!anyVisualWork || _sessions.Count == 0)
            {
                StopAllImmediately();
            }
        }
        catch (Exception ex)
        {
            CrashLogWriter.Write("DesktopSnowCoordinator.Tick", ex);
            StopAllImmediately();
        }
    }

    private void RefreshAllMonitorSurfaces()
    {
        var monitors = Win32WindowHelper.GetAllMonitors();
        if (monitors.Count == 0)
        {
            StopAllImmediately(allowRetryWhileSleeping: _isSleeping);
            return;
        }

        var snapshots = DesktopWindowSurfaceScanner.CaptureSnapshots(monitors);
        var activeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Rect? petHeadPhysical = _petWindow.TryGetPetHeadSnowBoundsPhysical(out var headRect)
            ? headRect
            : null;

        foreach (var snapshot in snapshots)
        {
            if (snapshot.HasFullscreenWindow)
            {
                RemoveSession(snapshot.Monitor.DeviceKey);
                continue;
            }

            activeKeys.Add(snapshot.Monitor.DeviceKey);
            if (_sessions.TryGetValue(snapshot.Monitor.DeviceKey, out var existing))
            {
                if (existing.MonitorBoundsPhysical != snapshot.Monitor.MonitorBounds)
                {
                    existing.MonitorBoundsPhysical = snapshot.Monitor.MonitorBounds;
                    if (!existing.Overlay.TryShowForMonitor(snapshot.Monitor.MonitorBounds))
                    {
                        RemoveSession(snapshot.Monitor.DeviceKey);
                        continue;
                    }
                }

                ApplySnapshotToSession(existing, snapshot, petHeadPhysical);
            }
            else if (_isSleeping)
            {
                var created = GetOrCreateSession(snapshot.Monitor);
                if (created is not null)
                {
                    created.Simulation.StartSnowing();
                    ApplySnapshotToSession(created, snapshot, petHeadPhysical);
                }
            }
        }

        foreach (var staleKey in _sessions.Keys.Where(k => !activeKeys.Contains(k)).ToArray())
        {
            RemoveSession(staleKey);
        }
    }

    private MonitorSession? GetOrCreateSession(DisplayMonitorInfo monitor)
    {
        if (_sessions.TryGetValue(monitor.DeviceKey, out var existing))
        {
            return existing;
        }

        var overlay = new DesktopSnowOverlayWindow();
        if (!overlay.TryShowForMonitor(monitor.MonitorBounds))
        {
            overlay.Dispose();
            return null;
        }

        var sizeDip = overlay.TryGetSceneSizeDip(out var measured)
            ? measured
            : new Size(monitor.MonitorBounds.Width, monitor.MonitorBounds.Height);
        var simulation = new DesktopSnowSimulation(sizeDip.Width, sizeDip.Height);
        overlay.BindSimulation(simulation);

        var session = new MonitorSession
        {
            DeviceKey = monitor.DeviceKey,
            MonitorBoundsPhysical = monitor.MonitorBounds,
            Overlay = overlay,
            Simulation = simulation
        };
        _sessions[monitor.DeviceKey] = session;
        return session;
    }

    private static void ApplySnapshotToSession(
        MonitorSession session,
        MonitorDesktopSnapshot snapshot,
        Rect? petHeadPhysical)
    {
        if (!session.Overlay.TryGetSceneSizeDip(out var sceneSize))
        {
            return;
        }

        session.Simulation.Resize(sceneSize.Width, sceneSize.Height);
        var sceneBounds = new Rect(0, 0, sceneSize.Width, sceneSize.Height);
        var workAreaDip = session.Overlay.TryScreenPhysicalRectToLocalDip(snapshot.Monitor.WorkAreaBounds, out var mappedWork)
            ? mappedWork
            : sceneBounds;

        var localWindows = new List<DesktopSurfaceVisibilityCalculator.WindowOcclusionRect>(snapshot.WindowsTopToBottom.Count);
        foreach (var win in snapshot.WindowsTopToBottom)
        {
            if (session.Overlay.TryScreenPhysicalRectToLocalDip(win.BoundsPhysical, out var winDip))
            {
                localWindows.Add(new DesktopSurfaceVisibilityCalculator.WindowOcclusionRect(win.HandleKey, winDip));
            }
        }

        Rect? petHeadLocalDip = null;
        if (petHeadPhysical is { IsEmpty: false } headPhys
            && snapshot.Monitor.MonitorBounds.IntersectsWith(headPhys)
            && session.Overlay.TryScreenPhysicalRectToLocalDip(headPhys, out var mappedHead))
        {
            petHeadLocalDip = mappedHead;
        }

        var surfaces = DesktopSurfaceVisibilityCalculator.ComputeVisibleSurfaces(
            sceneBounds,
            workAreaDip,
            localWindows,
            petHeadLocalDip);
        session.Simulation.SyncSurfaces(surfaces);
    }

    private void RemoveSession(string deviceKey)
    {
        if (_sessions.Remove(deviceKey, out var session))
        {
            session.Dispose();
        }
    }

    private void StopAllImmediately(bool allowRetryWhileSleeping = false)
    {
        _frameTimer.Stop();
        _lastTickTimestamp = 0;
        _secondsSinceSurfaceScan = 0.0;

        if (_sessions.Count > 0)
        {
            foreach (var session in _sessions.Values)
            {
                session.Dispose();
            }

            _sessions.Clear();
        }

        if (allowRetryWhileSleeping)
        {
            EnsureRetryTimerIfSleeping();
        }
        else
        {
            _retryTimer.Stop();
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed || _petWindow.Dispatcher.HasShutdownStarted)
        {
            return;
        }

        _petWindow.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (_sessions.Count > 0)
            {
                RefreshAllMonitorSurfaces();
            }
            else if (_isSleeping && _isEnabled && !_isPomodoroFocusing)
            {
                TryStartSnowing();
            }
        });
    }

    private void OnPetWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e) => Dispose();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _frameTimer.Tick -= OnFrameTick;
        _retryTimer.Tick -= OnRetryTick;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _petWindow.LocalSleepStateChanged -= OnPetSleepStateChanged;
        _petWindow.Closing -= OnPetWindowClosing;

        if (_petWindow.Dispatcher.CheckAccess())
        {
            StopAllImmediately(allowRetryWhileSleeping: false);
        }
        else if (!_petWindow.Dispatcher.HasShutdownStarted)
        {
            _petWindow.Dispatcher.Invoke(() => StopAllImmediately(allowRetryWhileSleeping: false));
        }
    }
}
