using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabPet.Client.Diagnostics;
using LabPet.Client.Network;
using LabPet.Client.Rendering;
using LabPet.Shared.Models;
using LabPet.Shared.Protocol;
using LabPet.Shared.Transport;

namespace LabPet.Client.Social;

/// <summary>세 발신 위치의 대상별 쿨다운과 인증 전송을 공유한다.</summary>
public sealed class SnowballInteractionService : IDisposable
{
    private static readonly TimeSpan SendCooldown = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SendAttemptTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan MaxDisplayDelay = TimeSpan.FromSeconds(10);
    // 먼저 도착한 패킷의 양방향 허용 범위와 두 전송 경로 사이의 재시도 시간을 포함한다.
    private static readonly TimeSpan EventRetention = 2 * ControlReplayWindow.TimestampTolerance + SendAttemptTimeout;
    private const int MaxTrackedSenders = 256;
    private const int MaxRememberedEventsPerSender = 256;
    private readonly Dictionary<string, long> _lastSend = new(StringComparer.OrdinalIgnoreCase);
    private readonly ISocialTransport _transport;
    private readonly SocialCoordinatorService? _social;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, SnowballAction> _snowballActions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SnowballAction> _eggActions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, ReceivedWindow> _received = [];
    private readonly Dictionary<Guid, ReceivedWindow> _witnessReceived = [];
    private readonly object _receivedLock = new();
    private readonly object _watchLock = new();
    private List<string> _currentVisitorPetIds = [];
    private volatile bool _witnessEnabled = true;
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _stopping;
    private readonly TimeProvider _clock;
    private int _refreshQueued;
    private long _rejectedBeforeDispatcherCount;
    private volatile bool _disposed;

    internal long RejectedBeforeDispatcherCount => Interlocked.Read(ref _rejectedBeforeDispatcherCount);
    internal bool IsWitnessEnabled => _witnessEnabled;

    internal event EventHandler<SnowballReceivedEventArgs>? Received;
    internal event EventHandler<SnowballWitnessReceivedEventArgs>? WitnessReceived;
    internal event EventHandler? OutgoingReady;
    internal SnowballOutgoingQueue Outgoing { get; }
    public event EventHandler<string>? InteractionRejected;

    public SnowballInteractionService(ISocialTransport transport, SocialCoordinatorService? social = null)
        : this(transport, Dispatcher.CurrentDispatcher, TimeProvider.System, social)
    {
    }

    internal SnowballInteractionService(ISocialTransport transport, Dispatcher dispatcher, TimeProvider clock, SocialCoordinatorService? social = null)
    {
        _transport = transport;
        _social = social;
        _dispatcher = dispatcher;
        _clock = clock;
        Outgoing = new SnowballOutgoingQueue(clock);
        _stopping = _stop.Token;
        _transport.PeersChanged += OnPeersChanged;
        _transport.SnowballReceived += OnReceived;
        _transport.SnowballWitnessReceived += OnWitnessReceived;
        if (_social is not null)
        {
            _social.StateChanged += OnSocialStateChanged;
        }
    }

    public SnowballAction ForFriend(FriendEntry friend)
        => ForFriend(friend, ThrowProjectileKind.Snowball);

    public SnowballAction ForFriend(FriendEntry friend, ThrowProjectileKind projectileKind)
    {
        _dispatcher.VerifyAccess();
        var map = projectileKind == ThrowProjectileKind.Egg ? _eggActions : _snowballActions;
        if (!map.TryGetValue(friend.PetId, out var action))
            map.Add(friend.PetId, action = new SnowballAction(this, friend, projectileKind));
        action.UpdateFriend(friend);
        return action;
    }

    internal SnowballPeerStatus GetStatus(string petId, ThrowProjectileKind projectileKind = ThrowProjectileKind.Snowball) => _disposed
        ? SnowballPeerStatus.Offline
        : projectileKind == ThrowProjectileKind.Snowball
            ? _transport.GetSnowballPeerStatus(petId)
            : _transport.GetProjectilePeerStatus(petId, projectileKind);

    internal bool IsBlockedByPomodoroFocus(string petId)
    {
        if (_disposed)
        {
            return false;
        }

        if (_social?.IsLocalFocusing == true)
        {
            return true;
        }

        return _transport.GetDiscoveredPeers().Any(p =>
            string.Equals(p.PetId, petId, StringComparison.OrdinalIgnoreCase) && p.IsFocusing);
    }

    internal async Task<bool> SendAsync(FriendEntry friend, ThrowProjectileKind projectileKind = ThrowProjectileKind.Snowball)
        => (await SendDetailedAsync(friend, projectileKind)).Succeeded;

    internal Task<TransportSendResult> SendDetailedAsync(FriendEntry friend, Guid? requestId = null)
        => SendDetailedAsync(friend, ThrowProjectileKind.Snowball, requestId);

    internal async Task<TransportSendResult> SendDetailedAsync(
        FriendEntry friend,
        ThrowProjectileKind projectileKind,
        Guid? requestId = null)
    {
        _dispatcher.VerifyAccess();
        if (_disposed || string.IsNullOrWhiteSpace(friend.PairSecretBase64))
            return TransportSendResult.Fail();
        if (IsBlockedByPomodoroFocus(friend.PetId))
        {
            InteractionRejected?.Invoke(this, FriendOperationErrorCodes.PomodoroFocusMessage);
            return TransportSendResult.Fail(FriendOperationErrorCodes.PomodoroFocusBlocked);
        }
        if (GetCooldownRemaining(friend.PetId) > TimeSpan.Zero
            || GetStatus(friend.PetId, projectileKind) != SnowballPeerStatus.Available
            || !Guid.TryParse(friend.PetId, out var targetId) || targetId == Guid.Empty)
            return TransportSendResult.Fail();
        var id = requestId ?? Guid.NewGuid();
        if (id == Guid.Empty) return TransportSendResult.Fail();
        if (!Outgoing.TryReserve(id))
        {
            var queueMessage = projectileKind == ThrowProjectileKind.Egg
                ? "달걀 투척이 너무 많이 대기 중입니다. 잠시 후 다시 시도해 주세요."
                : "눈덩이 투척이 너무 많이 대기 중입니다. 잠시 후 다시 시도해 주세요.";
            InteractionRejected?.Invoke(this, queueMessage);
            return TransportSendResult.Fail();
        }
        var sentAt = Timestamp;
        _lastSend[friend.PetId] = sentAt;
        // 눈덩이와 달걀이 대상별 1초 쿨다운을 공유하므로 두 액션을 동시에 갱신한다.
        _ = RefreshAfterCooldownAsync(friend.PetId, sentAt);
        RefreshFriendActions(friend.PetId);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(_stopping);
        attempt.CancelAfter(SendAttemptTimeout);
        try
        {
            var result = projectileKind == ThrowProjectileKind.Snowball
                ? await _transport.SendSnowballDetailedAsync(friend, id, attempt.Token)
                : await _transport.SendProjectileDetailedAsync(friend, id, projectileKind, attempt.Token);
            if (result.IsPomodoroFocusBlocked)
            {
                InteractionRejected?.Invoke(this, FriendOperationErrorCodes.PomodoroFocusMessage);
            }

            if (!_disposed && result.Succeeded)
            {
                Outgoing.Complete(id, targetId, sentAt, projectileKind);
                _ = NotifyWitnessAfterSendAsync(friend, id, projectileKind);
            }
            return result;
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested)
        {
            return TransportSendResult.Fail();
        }
        catch (Exception ex)
        {
            CrashLogWriter.Write("SnowballInteraction.Send", ex);
            return TransportSendResult.Fail();
        }
        finally
        {
            Outgoing.Release(id);
            if (!_disposed && Outgoing.Count > 0)
            {
                try { OutgoingReady?.Invoke(this, EventArgs.Empty); }
                catch (Exception ex) { CrashLogWriter.Write("SnowballInteraction.Outgoing", ex); }
            }
        }
    }

    private void RefreshFriendActions(string petId)
    {
        if (_snowballActions.TryGetValue(petId, out var snowball)) snowball.Refresh();
        if (_eggActions.TryGetValue(petId, out var egg)) egg.Refresh();
    }

    private async Task RefreshAfterCooldownAsync(string petId, long sentAt)
    {
        try
        {
            // UI별 타이머 대신 서비스의 단조 증가 시계로 실제 만료를 확인한다.
            while (!_disposed && _lastSend.TryGetValue(petId, out var latest) && latest == sentAt)
            {
                var remaining = GetCooldownRemaining(petId);
                if (remaining <= TimeSpan.Zero)
                {
                    RefreshFriendActions(petId);
                    return;
                }
                // 타이머 해상도로 일찍 깨어나도 남은 시간을 재확인한다.
                var delay = TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling(remaining.TotalMilliseconds)));
                await Task.Delay(delay, _clock, _stopping);
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
        catch (Exception ex) { CrashLogWriter.Write("SnowballInteraction.Cooldown", ex); }
    }

    private long Timestamp => _clock.GetTimestamp();

    internal TimeSpan GetCooldownRemaining(string petId)
    {
        _dispatcher.VerifyAccess();
        if (!_lastSend.TryGetValue(petId, out var previous)) return TimeSpan.Zero;
        var remaining = SendCooldown - _clock.GetElapsedTime(previous, Timestamp);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private void OnPeersChanged(object? sender, IReadOnlyList<PeerSnapshot> peers)
        => QueueRefreshActions();

    private void OnSocialStateChanged(object? sender, EventArgs e)
        => QueueRefreshActions();

    private void QueueRefreshActions()
    {
        if (_disposed || _dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _refreshQueued, 1) != 0)
            return;
        _dispatcher.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            if (_disposed) return;
            foreach (var action in _snowballActions.Values) action.Refresh();
            foreach (var action in _eggActions.Values) action.Refresh();
        });
    }

    [System.Reflection.Obfuscation(Exclude = false)]
    private void OnReceived(object? sender, SnowballReceivedEventArgs e)
    {
        if (_disposed || _dispatcher.HasShutdownStarted || _social?.IsLocalFocusing == true
            || !Guid.TryParse(e.SenderPetId, out var senderId)
            || senderId == Guid.Empty || e.EventId == Guid.Empty)
        {
            Interlocked.Increment(ref _rejectedBeforeDispatcherCount);
            return;
        }

        if (_social is not null && !_social.HasFriend(e.SenderPetId))
        {
            Interlocked.Increment(ref _rejectedBeforeDispatcherCount);
            return;
        }

        // 서명과 발신 시각 검증을 통과한 이벤트만 전송 계층에서 도착한다.
        // 화면 표시 시한은 수신 이후의 단조 시간으로 계산한다.
        var receivedAt = Timestamp;
        bool admitted;
        lock (_receivedLock)
        {
            // 두 전송 경로가 동시에 호출해도 중복 캐시와 토큰 갱신의 시각 순서를 유지한다.
            var nowTicks = Timestamp;
            if (!_received.TryGetValue(senderId, out var window))
            {
                if (_received.Count >= MaxTrackedSenders)
                {
                    foreach (var kv in _received.ToArray())
                    {
                        if (kv.Value.IsIdle(nowTicks, _clock))
                        {
                            _received.Remove(kv.Key);
                        }
                    }
                }
                if (_received.Count >= MaxTrackedSenders)
                {
                    Interlocked.Increment(ref _rejectedBeforeDispatcherCount);
                    return;
                }

                _received.Add(senderId, window = new ReceivedWindow(nowTicks));
            }

            admitted = window.TryAdmit(e.EventId, nowTicks, _clock);
        }

        if (!admitted)
        {
            Interlocked.Increment(ref _rejectedBeforeDispatcherCount);
            return;
        }

        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || _social?.IsLocalFocusing == true
                || _clock.GetElapsedTime(receivedAt, Timestamp) > MaxDisplayDelay)
                return;
            Received?.Invoke(this, e);
        });
    }

    internal void SetWitnessEnabled(bool enabled)
    {
        if (_disposed) return;
        var changed = _witnessEnabled != enabled;
        _witnessEnabled = enabled;
        if (!changed) return;

        IReadOnlyCollection<string> effective;
        lock (_watchLock)
        {
            effective = enabled ? [.. _currentVisitorPetIds] : [];
        }

        _ = SyncWatchTargetsQuietAsync(effective);
    }

    internal Task UpdateWatchTargetsAsync(IReadOnlyCollection<string> visitorPetIds)
    {
        if (_disposed) return Task.CompletedTask;
        List<string> snapshot;
        lock (_watchLock)
        {
            _currentVisitorPetIds = visitorPetIds is null ? [] : [.. visitorPetIds];
            snapshot = _witnessEnabled ? [.. _currentVisitorPetIds] : [];
        }

        return SyncWatchTargetsQuietAsync(snapshot);
    }

    private async Task SyncWatchTargetsQuietAsync(IReadOnlyCollection<string> targets)
    {
        try
        {
            await _transport.UpdateSnowballWatchTargetsAsync(targets, _stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
        catch (Exception ex)
        {
            CrashLogWriter.Write("SnowballInteraction.WatchTargets", ex);
        }
    }

    private async Task NotifyWitnessAfterSendAsync(FriendEntry targetFriend, Guid eventId, ThrowProjectileKind projectileKind)
    {
        try
        {
            if (projectileKind == ThrowProjectileKind.Snowball)
                await _transport.NotifySnowballWitnessAsync(targetFriend, eventId, _stopping).ConfigureAwait(false);
            else
                await _transport.NotifySnowballWitnessAsync(targetFriend, eventId, projectileKind, _stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
        catch (Exception ex)
        {
            CrashLogWriter.Write("SnowballInteraction.NotifyWitness", ex);
        }
    }

    private void OnWitnessReceived(object? sender, SnowballWitnessReceivedEventArgs e)
    {
        if (_disposed || !_witnessEnabled || _dispatcher.HasShutdownStarted || _social?.IsLocalFocusing == true
            || !Guid.TryParse(e.SenderPetId, out var senderId) || senderId == Guid.Empty
            || !Guid.TryParse(e.TargetPetId, out var targetId) || targetId == Guid.Empty
            || senderId == targetId
            || e.EventId == Guid.Empty)
        {
            Interlocked.Increment(ref _rejectedBeforeDispatcherCount);
            return;
        }

        if (_social is not null && (!_social.HasFriend(e.SenderPetId) || !_social.HasFriend(e.TargetPetId)))
        {
            Interlocked.Increment(ref _rejectedBeforeDispatcherCount);
            return;
        }

        var receivedAt = Timestamp;
        bool admitted;
        lock (_receivedLock)
        {
            var nowTicks = Timestamp;
            if (!_witnessReceived.TryGetValue(senderId, out var window))
            {
                if (_witnessReceived.Count >= MaxTrackedSenders)
                {
                    foreach (var kv in _witnessReceived.ToArray())
                    {
                        if (kv.Value.IsIdle(nowTicks, _clock))
                        {
                            _witnessReceived.Remove(kv.Key);
                        }
                    }
                }

                if (_witnessReceived.Count >= MaxTrackedSenders)
                {
                    Interlocked.Increment(ref _rejectedBeforeDispatcherCount);
                    return;
                }

                _witnessReceived.Add(senderId, window = new ReceivedWindow(nowTicks));
            }

            admitted = window.TryAdmit(e.EventId, nowTicks, _clock);
        }

        if (!admitted)
        {
            Interlocked.Increment(ref _rejectedBeforeDispatcherCount);
            return;
        }

        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !_witnessEnabled || _social?.IsLocalFocusing == true
                || _clock.GetElapsedTime(receivedAt, Timestamp) > MaxDisplayDelay)
                return;
            WitnessReceived?.Invoke(this, e);
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Outgoing.Clear();
        _transport.PeersChanged -= OnPeersChanged;
        _transport.SnowballReceived -= OnReceived;
        _transport.SnowballWitnessReceived -= OnWitnessReceived;
        if (_social is not null)
        {
            _social.StateChanged -= OnSocialStateChanged;
        }
        _stop.Cancel();
        _stop.Dispose();
    }

    // 1초마다 한 건을 보충한다. 최대 두 건의 버스트를 허용해 경로 전환의 지터를 흡수한다.
    private sealed class ReceivedWindow(long last)
    {
        private double _tokens = 2;
        private long _last = last;
        private readonly HashSet<Guid> _seen = [];
        private readonly Queue<(Guid EventId, long ReceivedAt)> _order = [];

        internal bool IsIdle(long now, TimeProvider clock)
        {
            ForgetExpired(now, clock);
            return _order.Count == 0;
        }

        internal bool TryAdmit(Guid eventId, long now, TimeProvider clock)
        {
            ForgetExpired(now, clock);
            if (_order.Count >= MaxRememberedEventsPerSender || !_seen.Add(eventId)) return false;
            _order.Enqueue((eventId, now));
            _tokens = Math.Min(2, _tokens + clock.GetElapsedTime(_last, now).TotalSeconds);
            _last = now;
            if (_tokens < 1) return false;
            _tokens--;
            return true;
        }

        private void ForgetExpired(long now, TimeProvider clock)
        {
            while (_order.TryPeek(out var entry) && clock.GetElapsedTime(entry.ReceivedAt, now) > EventRetention)
                _seen.Remove(_order.Dequeue().EventId);
        }
    }
}

public sealed class SnowballAction : ObservableObject
{
    private readonly SnowballInteractionService _service;
    private readonly ThrowProjectileKind _projectileKind;
    private FriendEntry _friend;
    // 네트워크 대기 상태를 저장하지 않고 대상별 공유 쿨다운만 확인한다.
    private bool _waiting => _service.GetCooldownRemaining(_friend.PetId) > TimeSpan.Zero;
    private Guid _latestRequestId;
    private bool _failed;
    private bool _rejectedByFocus;

    internal SnowballAction(
        SnowballInteractionService service,
        FriendEntry friend,
        ThrowProjectileKind projectileKind = ThrowProjectileKind.Snowball)
    {
        _service = service;
        _friend = friend;
        _projectileKind = projectileKind;
        // 중복 전송은 서비스의 대상별 공유 쿨다운으로 제한하고 응답 대기는 차단하지 않는다.
        Command = new AsyncRelayCommand(ExecuteAsync, CanSend, AsyncRelayCommandOptions.AllowConcurrentExecutions);
    }

    private string BaseIcon => _projectileKind == ThrowProjectileKind.Egg ? "🥚" : "❄";
    private string ActionLabel => _projectileKind == ThrowProjectileKind.Egg ? "달걀 던지기" : "눈던지기";

    public ThrowProjectileKind ProjectileKind => _projectileKind;
    public IAsyncRelayCommand Command { get; }
    public string Icon => _waiting ? "1초" : _failed ? "!" : BaseIcon;
    public string MenuText => _service.IsBlockedByPomodoroFocus(_friend.PetId)
        ? $"{BaseIcon}  {ActionLabel} · {FriendOperationErrorCodes.PomodoroFocusMessage}"
        : _waiting ? $"{BaseIcon}  {ActionLabel} · 대기"
        : _failed ? $"{BaseIcon}  {ActionLabel} · 전송 실패"
        : $"{BaseIcon}  {ActionLabel}";
    public string Tooltip => _service.IsBlockedByPomodoroFocus(_friend.PetId) || _rejectedByFocus
        ? FriendOperationErrorCodes.PomodoroFocusMessage
        : _service.GetStatus(_friend.PetId, _projectileKind) switch
        {
            SnowballPeerStatus.Offline => $"{ActionLabel} · 친구가 오프라인입니다.",
            SnowballPeerStatus.Unsupported => $"{ActionLabel} · 상대 앱 업데이트가 필요합니다.",
            _ when _waiting => $"{ActionLabel} · 잠시 후 다시 보낼 수 있습니다.",
            _ when _failed => $"{ActionLabel} · 전송에 실패했습니다.",
            _ => ActionLabel
        };

    internal void UpdateFriend(FriendEntry friend)
    {
        _friend = friend;
        Refresh();
    }

    internal void Refresh()
    {
        if (!_service.IsBlockedByPomodoroFocus(_friend.PetId) && !_waiting)
        {
            _rejectedByFocus = false;
        }

        OnPropertyChanged(nameof(Icon));
        OnPropertyChanged(nameof(MenuText));
        OnPropertyChanged(nameof(Tooltip));
        Command.NotifyCanExecuteChanged();
    }

    private bool CanSend() => !_waiting && !string.IsNullOrWhiteSpace(_friend.PairSecretBase64)
        && !_service.IsBlockedByPomodoroFocus(_friend.PetId)
        && _service.GetStatus(_friend.PetId, _projectileKind) == SnowballPeerStatus.Available
        && _service.GetCooldownRemaining(_friend.PetId) == TimeSpan.Zero;

    [System.Reflection.Obfuscation(Exclude = false)]
    private async Task ExecuteAsync()
    {
        if (!CanSend()) return;
        var friend = _friend;
        var requestId = Guid.NewGuid();
        _latestRequestId = requestId;
        _failed = false;
        _rejectedByFocus = false;
        Refresh();
        try
        {
            var result = await _service.SendDetailedAsync(friend, _projectileKind, requestId);
            // 이전 요청이 늦게 끝나더라도 최신 요청의 표시 상태는 바꾸지 않는다.
            if (_latestRequestId != requestId) return;
            _failed = !result.Succeeded;
            _rejectedByFocus = result.IsPomodoroFocusBlocked;
        }
        finally
        {
            if (_latestRequestId == requestId) Refresh();
        }
    }
}
