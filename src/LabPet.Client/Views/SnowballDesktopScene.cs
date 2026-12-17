using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using LabPet.Client.Diagnostics;
using LabPet.Client.Interop;
using LabPet.Client.Rendering;
using LabPet.Shared.Models;
using LabPet.Shared.Protocol;

namespace LabPet.Client.Views;

/// <summary>인증된 수신 이벤트를 현재 데스크톱 펫과 모니터의 공용 장면에 적용한다.</summary>
internal sealed class SnowballDesktopScene : IDisposable
{
    private readonly PetWindow _pet;
    private readonly IPetMeshFactory _factory;
    private readonly Func<string, VisitorPetWindow?> _findVisitor;
    private readonly SnowballOutgoingQueue? _outgoingQueue;
    private readonly Dictionary<Rect, SnowballOverlayWindow> _otherOverlays = [];
    private SnowballOverlayWindow? _overlay;
    private SnowballSceneController? _scene;
    private Rect _monitor;
    private bool _disposed;
    private bool _wakeQueued;

    internal SnowballDesktopScene(PetWindow pet, IPetMeshFactory factory, Func<string, VisitorPetWindow?> findVisitor,
        SnowballOutgoingQueue? outgoingQueue = null)
    {
        _pet = pet;
        _factory = factory;
        _findVisitor = findVisitor;
        _outgoingQueue = outgoingQueue;
        pet.IsVisibleChanged += OnPetVisibilityChanged;
        pet.Closing += OnPetClosing;
    }

    internal bool TryReceive(Guid senderId, Guid eventId, PetAppearance appearance,
        ThrowProjectileKind projectileKind = ThrowProjectileKind.Snowball)
    {
        _pet.Dispatcher.VerifyAccess();
        if (_disposed || senderId == Guid.Empty || eventId == Guid.Empty || !_pet.IsAvailableForMessages
            || _pet.Dispatcher.HasShutdownStarted || !_pet.TryGetSnowballTargetPhysical(out _)
            || !Win32WindowHelper.TryGetNearestMonitorBounds(_pet, out var monitor)) return false;
        try
        {
            if (!TryUseMonitor(monitor)) return false;
            var scene = _scene!;
            var snapshot = appearance.Clone();
            var accepted = scene.TryReceive(senderId, eventId, id => CreateActor(senderId, id, snapshot, projectileKind), projectileKind);
            if (ReferenceEquals(_scene, scene) && !scene.HasWork) Reset();
            return accepted;
        }
        catch (Exception ex)
        {
            CrashLogWriter.Write("SnowballDesktopScene.Receive", ex);
            if (_scene?.HasWork != true) Reset();
            return false;
        }
    }

    internal bool TryReceiveWitness(Guid senderId, Guid targetId, Guid eventId,
        ThrowProjectileKind projectileKind = ThrowProjectileKind.Snowball)
    {
        _pet.Dispatcher.VerifyAccess();
        if (_disposed || senderId == Guid.Empty || targetId == Guid.Empty || senderId == targetId
            || eventId == Guid.Empty || !_pet.IsAvailableForMessages
            || _pet.Dispatcher.HasShutdownStarted || !_pet.TryGetSnowballTargetPhysical(out _)
            || !Win32WindowHelper.TryGetNearestMonitorBounds(_pet, out var monitor))
            return false;

        // 던진 친구와 맞은 친구가 둘 다 현재 내 바탕화면에 데려와져 있는 방문 펫일 때만 관전 연출을 시작한다.
        if (_findVisitor(senderId.ToString("D")) is not { IsAvailableForMessages: true } senderVisitor
            || _findVisitor(targetId.ToString("D")) is not { IsAvailableForMessages: true } targetVisitor
            || !targetVisitor.TryGetSnowballTargetPhysical(out _))
            return false;

        try
        {
            if (!TryUseMonitor(monitor)) return false;
            var scene = _scene!;
            var accepted = scene.TryReceiveWitness(
                senderId,
                targetId,
                eventId,
                id => new SnowballVisitorActor(_overlay!, senderVisitor, id, targetId, ResolveVisitor, PlaceFlight, projectileKind),
                projectileKind);
            if (ReferenceEquals(_scene, scene) && !scene.HasWork) Reset();
            return accepted;
        }
        catch (Exception ex)
        {
            CrashLogWriter.Write("SnowballDesktopScene.ReceiveWitness", ex);
            if (_scene?.HasWork != true) Reset();
            return false;
        }
    }

    internal void CancelWitnessThrows()
    {
        _pet.Dispatcher.VerifyAccess();
        if (_scene is not { } scene) return;
        scene.CancelWitnessThrows();
        if (!scene.HasWork) Reset();
    }

    internal void WakeOutgoing()
    {
        _pet.Dispatcher.VerifyAccess();
        if (_disposed || _wakeQueued || _pet.Dispatcher.HasShutdownStarted) return;
        _wakeQueued = true;
        _pet.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _wakeQueued = false;
            if (_disposed || _outgoingQueue is not { Count: > 0 }) return;
            try
            {
                if (_pet.TryGetSnowballTargetPhysical(out _) && Win32WindowHelper.TryGetNearestMonitorBounds(_pet, out var monitor)
                    && TryUseMonitor(monitor))
                {
                    _scene!.WakeOutgoing();
                    return;
                }
            }
            catch (Exception ex)
            {
                CrashLogWriter.Write("SnowballDesktopScene.Outgoing", ex);
            }
            _outgoingQueue.Clear();
            if (_scene?.HasWork != true) Reset();
        }));
    }

    internal void RemoveVisitor(string petId)
    {
        if (Guid.TryParse(petId, out var id)) _scene?.RemoveVisitor(id);
    }

    internal void PromoteVisitor(string petId, VisitorPetWindow visitor)
    {
        if (Guid.TryParse(petId, out var id)) _scene?.PromoteVisitor(id, visitor);
    }

    internal void RemoveOfflineSenders(IEnumerable<string> onlinePetIds)
    {
        _pet.Dispatcher.VerifyAccess();
        if (_scene is not { } scene) return;
        var online = new HashSet<Guid>();
        foreach (var petId in onlinePetIds)
            if (Guid.TryParse(petId, out var id)) online.Add(id);
        scene.RemoveOfflineSenders(online);
        if (!scene.HasWork) Reset();
    }

    private bool TryOpen(Rect monitor)
    {
        _overlay = new SnowballOverlayWindow();
        if (!_overlay.TryShowWithinMonitor(monitor, monitor))
        {
            Reset();
            return false;
        }
        _monitor = monitor;
        _scene = new SnowballSceneController(_overlay);
        _scene.AttachWitnessSupport(ResolveVisitor, PlaceFlight, LaunchWitnessFlight);
        if (_outgoingQueue is { } queue)
            _scene.AttachOutgoing(new SnowballOutgoingActor(_pet, queue, _overlay, () => _monitor,
                ResolveVisitor, _scene.FindTemporary, PlaceFlight));
        var activeScene = _scene;
        _ = new SnowballSceneLoop(_overlay, _scene, GetTarget, _ => _pet.TryTriggerProjectileHit(activeScene.LastImpactedProjectileKind),
            () =>
            {
                Reset();
                // 장면 종료와 같은 프레임에 전송이 완료된 경우 다시 시작한다.
                if (_outgoingQueue is { Count: > 0 }) WakeOutgoing();
            });
        return true;
    }

    private bool TryUseMonitor(Rect monitor)
    {
        if (_scene is null) return TryOpen(monitor);
        if (monitor == _monitor) return true;
        _scene.CancelReceiving();
        if (!_overlay!.TryShowWithinMonitor(monitor, monitor)) return false;
        if (_otherOverlays.Remove(monitor, out var duplicate)) duplicate.Dispose();
        _monitor = monitor;
        return true;
    }

    private SnowballFlightPlacement? PlaceFlight(Point point, Rect? lockedMonitor)
    {
        var probe = lockedMonitor is { } clip
            ? new Point(clip.Left + clip.Width / 2, clip.Top + clip.Height / 2) : point;
        if (!Win32WindowHelper.TryGetMonitorBoundsAt(probe, out var monitor)
            || (lockedMonitor is { } locked && locked != monitor)) return null;
        var overlay = _overlay!;
        if (monitor != _monitor && !_otherOverlays.TryGetValue(monitor, out overlay!))
        {
            overlay = new SnowballOverlayWindow();
            if (!overlay.TryShowWithinMonitor(monitor, monitor))
            {
                overlay.Dispose();
                return null;
            }
            _otherOverlays.Add(monitor, overlay);
        }
        return overlay.TryScreenPhysicalToSceneDip(point, out var local) ? new(overlay.Scene, local) : null;
    }

    private VisitorPetWindow? ResolveVisitor(Guid petId)
        => _findVisitor(petId.ToString("D"));

    private void LaunchWitnessFlight(Guid senderId, Guid targetId, Guid eventId, Point hand,
        ThrowProjectileKind projectileKind, Action onTravelEnd)
    {
        if (_disposed || _overlay is not { } overlay)
        {
            onTravelEnd();
            return;
        }

        var live = ResolveVisitor(targetId);
        if (live is not { IsAvailableForMessages: true } || !live.TryGetSnowballTargetPhysical(out var target))
        {
            onTravelEnd();
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(overlay);
        var radius = 7 * Math.Max(dpi.DpiScaleX, dpi.DpiScaleY);
        var lastTarget = target;
        Rect? clipMonitor = null;
        var expanded = Rect.Empty;
        var enteredEscapeMonitor = false;

        void SetEscapeBounds(Rect bounds)
        {
            clipMonitor = expanded = bounds;
            expanded.Inflate(radius, radius);
        }

        Point? FollowTarget()
        {
            var currentVisitor = ResolveVisitor(targetId);
            if (currentVisitor is { IsAvailableForMessages: true } && currentVisitor.TryGetSnowballTargetPhysical(out var point))
            {
                live = currentVisitor;
                return lastTarget = point;
            }

            return null;
        }

        (Point Destination, double Seconds) Escape()
        {
            if (!Win32WindowHelper.TryGetMonitorBoundsAt(lastTarget, out var bounds)) bounds = _monitor;
            SetEscapeBounds(bounds);
            var outside = SnowballSpawnGeometry.BeyondMonitor(bounds, hand, lastTarget, radius * 2 + 4);
            return (outside, Math.Clamp((outside - lastTarget).Length / 900, 0.20, 0.60));
        }

        bool HasEscaped(Point point)
        {
            if (clipMonitor is null) return false;
            var stillVisible = expanded.Contains(point);
            if (enteredEscapeMonitor) return !stillVisible;
            enteredEscapeMonitor = stillVisible;
            return false;
        }

        var launched = overlay.Flights.TryLaunchPhysical(
            eventId,
            hand,
            target,
            duration: 0.6,
            height: 80.0,
            place: point => PlaceFlight(point, enteredEscapeMonitor ? clipMonitor : null),
            resolveTarget: FollowTarget,
            onImpact: () => live?.TriggerProjectileHit(projectileKind),
            escaped: HasEscaped,
            escapeWhenLost: Escape,
            endTravel: onTravelEnd,
            senderId: senderId,
            projectileKind: projectileKind);

        if (!launched)
        {
            onTravelEnd();
        }
    }

    private ISnowballActor CreateActor(Guid senderId, Guid eventId, PetAppearance appearance,
        ThrowProjectileKind projectileKind = ThrowProjectileKind.Snowball)
    {
        if (_findVisitor(senderId.ToString("D")) is { IsAvailableForMessages: true } visitor)
            return new SnowballVisitorActor(_overlay!, visitor, eventId, targetPetId: null, ResolveVisitor, PlaceFlight, projectileKind);

        var scale = _pet.SnowballPetScale;
        var size = PetDisplayLayoutHelper.ComputeViewportSize(scale);
        var dpi = VisualTreeHelper.GetDpi(_overlay!);
        var sizePhysical = new Size(size.Width * dpi.DpiScaleX, size.Height * dpi.DpiScaleY);
        if (!_scene!.TrySelectSpawn(_monitor, sizePhysical, out var spawn))
            throw new InvalidOperationException("임시 펫의 등장 위치를 확보할 수 없습니다.");
        var visual = new SnowballPetVisual(_factory, appearance, scale);
        try
        {
            return new SnowballTemporaryActor(_overlay!, visual, spawn, eventId, projectileKind);
        }
        catch
        {
            visual.Dispose();
            throw;
        }
    }

    private Point? GetTarget()
    {
        if (!_pet.TryGetSnowballTargetPhysical(out var target)
            || !Win32WindowHelper.TryGetNearestMonitorBounds(_pet, out var monitor)
            || !TryUseMonitor(monitor)) return null;
        if (_otherOverlays.Count > 0 && _scene is { ActorCount: 0 })
        {
            foreach (var pair in _otherOverlays.ToArray())
            {
                if (pair.Value.Scene.Children.Count > 0) continue;
                _otherOverlays.Remove(pair.Key);
                pair.Value.Dispose();
            }
        }
        return target;
    }

    private void OnPetVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!_pet.IsVisible)
        {
            _outgoingQueue?.Clear();
            Reset();
        }
    }

    private void OnPetClosing(object? sender, System.ComponentModel.CancelEventArgs e) => Dispose();

    private void Reset()
    {
        var overlay = _overlay;
        var scene = _scene;
        _overlay = null;
        _scene = null;
        _monitor = Rect.Empty;
        scene?.Dispose();
        overlay?.Dispose();
        foreach (var spare in _otherOverlays.Values) spare.Dispose();
        _otherOverlays.Clear();
    }

    public void Dispose()
    {
        _pet.Dispatcher.VerifyAccess();
        if (_disposed) return;
        _disposed = true;
        _pet.IsVisibleChanged -= OnPetVisibilityChanged;
        _pet.Closing -= OnPetClosing;
        _outgoingQueue?.Clear();
        Reset();
    }
}
