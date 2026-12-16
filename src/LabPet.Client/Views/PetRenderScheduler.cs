using System.Diagnostics;
using System.Windows.Threading;
using LabPet.Client.Interop;
using LabPet.Client.Solo;

namespace LabPet.Client.Views;

/// <summary>
/// 펫 창의 현재 애니메이션 요구 등급.
/// </summary>
internal enum PetRenderTier
{
    Paused = 0,
    Sleeping = 1,
    Idle = 2,
    Active = 3
}

/// <summary>
/// 공용 펫 렌더링 클럭에 참여하는 창(내 펫 · 방문 펫) 계약.
/// </summary>
internal interface IPetRenderParticipant
{
    /// <summary>
    /// 틱마다 경량 상태 점검(오디오/유휴 상태 등)을 수행하고 현재 요구 렌더링 등급을 반환한다.
    /// </summary>
    PetRenderTier PrepareRenderTick(double nowSeconds, bool isRenderPaused);

    /// <summary>
    /// 실제 3D 프레임 애니메이션을 갱신한다. 일시정지 상태이거나 개별 쓰로틀 간격 미만이면 호출되지 않는다.
    /// </summary>
    void RenderFrame(double dtSeconds);

    /// <summary>
    /// 화면 잠금·절전·독점 전체화면 등으로 인한 전역 렌더링 일시정지 상태 변경을 통지받는다.
    /// </summary>
    void OnRenderPauseChanged(bool isPaused);
}

/// <summary>
/// 내 펫 창과 모든 방문 펫 창을 단일 WPF DispatcherTimer 클럭에 동기화하는 공용 렌더링 스케줄러.
/// - 활성(음악 반응·타이핑·드래그·상호작용): 60fps(16ms) 유지
/// - 일반 대기(Idle): 15fps(66ms)
/// - 수면(zzz): 10fps(100ms)
/// - 화면 잠금·절전·독점 전체화면/발표 모드: 3D 렌더링 일시정지(1초 복구 감시만 유지)
/// </summary>
internal sealed class PetRenderScheduler : IDisposable
{
    internal static readonly TimeSpan ActiveInterval = TimeSpan.FromMilliseconds(16);
    internal static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(66);
    internal static readonly TimeSpan SleepingInterval = TimeSpan.FromMilliseconds(100);
    internal static readonly TimeSpan PausedProbeInterval = TimeSpan.FromMilliseconds(1000);

    private const double IdleMinDeltaSeconds = 0.060;
    private const double SleepingMinDeltaSeconds = 0.094;
    private const double FullscreenProbeIntervalSeconds = 1.0;

    private sealed class ParticipantEntry(IPetRenderParticipant participant)
    {
        public IPetRenderParticipant Participant { get; } = participant;
        public double LastRenderSeconds { get; set; } = -1.0;
        public PetRenderTier LastTier { get; set; } = PetRenderTier.Idle;
    }

    private readonly Dispatcher _dispatcher;
    private readonly ISystemActivityStateProvider _activityState;
    private readonly Func<bool> _fullscreenProbe;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<ParticipantEntry> _participants = [];

    private double _lastFullscreenProbeSeconds = -10.0;
    private bool _cachedFullscreenSuppressed;
    private volatile bool _isGloballyPaused;
    private volatile int _currentTierValue = (int)PetRenderTier.Paused;
    private int _activeBoostQueued;
    private bool _disposed;

    internal TimeSpan CurrentInterval => _timer.Interval;
    internal bool IsRunning => _timer.IsEnabled;
    internal bool IsGloballyPaused => _isGloballyPaused;
    internal PetRenderTier CurrentTier => (PetRenderTier)_currentTierValue;
    internal int ParticipantCount => _participants.Count;

    internal PetRenderScheduler(
        Dispatcher dispatcher,
        ISystemActivityStateProvider activityState,
        Func<bool>? fullscreenProbe = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _activityState = activityState ?? throw new ArgumentNullException(nameof(activityState));
        _fullscreenProbe = fullscreenProbe ?? Win32WindowHelper.IsFullscreenOrPresentationActive;

        _timer = new DispatcherTimer(DispatcherPriority.Render, _dispatcher)
        {
            Interval = IdleInterval
        };
        _timer.Tick += OnTimerTick;
    }

    internal void Register(IPetRenderParticipant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);
        _dispatcher.VerifyAccess();
        if (_disposed)
        {
            return;
        }

        for (var i = 0; i < _participants.Count; i++)
        {
            if (ReferenceEquals(_participants[i].Participant, participant))
            {
                return;
            }
        }

        var entry = new ParticipantEntry(participant);
        _participants.Add(entry);
        if (_isGloballyPaused)
        {
            participant.OnRenderPauseChanged(true);
        }

        if (!_timer.IsEnabled)
        {
            _timer.Interval = IdleInterval;
            _currentTierValue = (int)PetRenderTier.Idle;
            _timer.Start();
        }
    }

    internal void Unregister(IPetRenderParticipant participant)
    {
        _dispatcher.VerifyAccess();
        for (var i = _participants.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_participants[i].Participant, participant))
            {
                _participants.RemoveAt(i);
                break;
            }
        }

        if (_participants.Count == 0)
        {
            _timer.Stop();
            _currentTierValue = (int)PetRenderTier.Paused;
        }
    }

    /// <summary>
    /// 전역 키 입력·마우스 진입·반응 트리거 시 15fps/10fps 대기 중이던 타이머를 즉시 60fps로 승격한다.
    /// 이미 Active 상태이거나 일시정지 상태라면 할당 없이 즉시 반환한다.
    /// </summary>
    internal void RequestActiveBoost()
    {
        if (_disposed || _isGloballyPaused || _currentTierValue == (int)PetRenderTier.Active)
        {
            return;
        }

        if (Interlocked.Exchange(ref _activeBoostQueued, 1) != 0)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            ApplyActiveBoostOnDispatcher();
        }
        else if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(ApplyActiveBoostOnDispatcher));
        }
        else
        {
            Interlocked.Exchange(ref _activeBoostQueued, 0);
        }
    }

    /// <summary>
    /// 테스트 및 수동 검증용 단일 틱 실행 진입점.
    /// </summary>
    internal void StepAt(double nowSeconds)
    {
        _dispatcher.VerifyAccess();
        if (_disposed || _participants.Count == 0)
        {
            _timer.Stop();
            _currentTierValue = (int)PetRenderTier.Paused;
            return;
        }

        if (nowSeconds - _lastFullscreenProbeSeconds >= FullscreenProbeIntervalSeconds)
        {
            _lastFullscreenProbeSeconds = nowSeconds;
            _cachedFullscreenSuppressed = SafeProbeFullscreen();
        }

        var paused = _activityState.IsSessionLocked
            || _activityState.IsSystemSuspended
            || _cachedFullscreenSuppressed;

        if (paused != _isGloballyPaused)
        {
            _isGloballyPaused = paused;
            for (var i = 0; i < _participants.Count; i++)
            {
                var entry = _participants[i];
                entry.Participant.OnRenderPauseChanged(paused);
                if (!paused)
                {
                    // 일시정지 해제 시 긴 dt 점프가 발생하지 않도록 기준 시각을 재설정한다.
                    entry.LastRenderSeconds = nowSeconds;
                }
            }
        }

        var highestTier = PetRenderTier.Paused;
        var count = _participants.Count;
        for (var i = 0; i < count && i < _participants.Count; i++)
        {
            var entry = _participants[i];
            var tier = entry.Participant.PrepareRenderTick(nowSeconds, paused);
            entry.LastTier = tier;
            if (tier > highestTier)
            {
                highestTier = tier;
            }

            if (paused || tier == PetRenderTier.Paused)
            {
                continue;
            }

            if (entry.LastRenderSeconds < 0)
            {
                entry.LastRenderSeconds = nowSeconds;
                entry.Participant.RenderFrame(0.016);
                continue;
            }

            var elapsed = nowSeconds - entry.LastRenderSeconds;
            var minDelta = tier switch
            {
                PetRenderTier.Active => 0.0,
                PetRenderTier.Idle => IdleMinDeltaSeconds,
                PetRenderTier.Sleeping => SleepingMinDeltaSeconds,
                _ => double.PositiveInfinity
            };

            if (elapsed >= minDelta)
            {
                entry.LastRenderSeconds = nowSeconds;
                entry.Participant.RenderFrame(Math.Clamp(elapsed, 0.0, 0.25));
            }
        }

        var effectiveTier = paused ? PetRenderTier.Paused : highestTier;
        _currentTierValue = (int)effectiveTier;

        var desiredInterval = effectiveTier switch
        {
            PetRenderTier.Active => ActiveInterval,
            PetRenderTier.Idle => IdleInterval,
            PetRenderTier.Sleeping => SleepingInterval,
            _ => PausedProbeInterval
        };

        if (_timer.Interval != desiredInterval)
        {
            _timer.Interval = desiredInterval;
        }
    }

    private void OnTimerTick(object? sender, EventArgs e)
        => StepAt(_clock.Elapsed.TotalSeconds);

    private void ApplyActiveBoostOnDispatcher()
    {
        Interlocked.Exchange(ref _activeBoostQueued, 0);
        if (_disposed || _isGloballyPaused || _participants.Count == 0)
        {
            return;
        }

        _currentTierValue = (int)PetRenderTier.Active;
        if (_timer.Interval != ActiveInterval)
        {
            _timer.Interval = ActiveInterval;
        }

        if (!_timer.IsEnabled)
        {
            _timer.Start();
        }
    }

    private bool SafeProbeFullscreen()
    {
        try
        {
            return _fullscreenProbe();
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTimerTick;
        _participants.Clear();
        _currentTierValue = (int)PetRenderTier.Paused;
    }
}
