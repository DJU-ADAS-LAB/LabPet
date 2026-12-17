using System.Windows;
using LabPet.Client.Interop;
using LabPet.Client.Views;
using LabPet.Shared.Protocol;

namespace LabPet.Client.Rendering;

/// <summary>공용 루프에서 갱신하는 발신자 한 명의 투척 연출.</summary>
internal interface ISnowballActor : IDisposable
{
    SnowballOverlayWindow Overlay { get; }
    SnowballActorPhase Phase { get; }
    Rect OccupiedBounds { get; }
    ThrowProjectileKind CurrentProjectileKind => ThrowProjectileKind.Snowball;
    bool TryEnqueue(Guid eventId);
    bool TryEnqueue(Guid eventId, ThrowProjectileKind projectileKind) => TryEnqueue(eventId);
    void NotifyImpact(Guid eventId);
    void Advance(double seconds, double lookX, double lookY, Action<Guid, Point> launch);
}

internal interface ISnowballTarget
{
    bool TryGetSnowballTargetPhysical(out Point target);
    void TriggerSnowballHit();
    void TriggerProjectileHit(ThrowProjectileKind projectileKind) => TriggerSnowballHit();
}

/// <summary>임시 리그, 진입 위치, 투척 시간표를 연결한다.</summary>
internal sealed class SnowballTemporaryActor : ISnowballActor, ISnowballTarget
{
    private readonly SnowballOverlayWindow _overlay;
    private readonly SnowballPetVisual _visual;
    private readonly SnowballSpawnGeometry _spawn;
    private readonly SnowballActorTimeline _timeline;
    private bool _disposed;
    private int _countershots;
    private Rect _monitor = Rect.Empty;

    public SnowballOverlayWindow Overlay => _overlay;
    public SnowballActorPhase Phase => _timeline.Phase;
    public Rect OccupiedBounds => _spawn.VisibleBounds;
    public ThrowProjectileKind CurrentProjectileKind => _timeline.CurrentProjectileKind;

    public bool TryGetSnowballTargetPhysical(out Point target)
    {
        target = default;
        if (_disposed || Phase == SnowballActorPhase.Complete) return false;
        if (_monitor.IsEmpty && !Win32WindowHelper.TryGetWindowPhysicalBounds(_overlay, out _monitor)) return false;
        return _visual.TryGetVisibleBodyPhysical(_monitor, out target);
    }

    public void TriggerSnowballHit() => TriggerProjectileHit(ThrowProjectileKind.Snowball);

    public void TriggerProjectileHit(ThrowProjectileKind projectileKind)
    {
        if (!_disposed) _visual.Animator.TriggerProjectileHit(projectileKind);
    }

    internal void HoldForCountershot() { if (!_disposed) _countershots++; }
    internal void ReleaseCountershot() { if (_countershots > 0) _countershots--; }

    internal SnowballTemporaryActor(SnowballOverlayWindow overlay, SnowballPetVisual visual,
        SnowballSpawnGeometry spawn, Guid firstEventId,
        ThrowProjectileKind firstProjectileKind = ThrowProjectileKind.Snowball)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        ArgumentNullException.ThrowIfNull(visual);
        overlay.Dispatcher.VerifyAccess();
        visual.Dispatcher.VerifyAccess();
        if (visual.Parent is not null || spawn.VisibleBounds.IsEmpty
            || spawn.VisibleBounds.Width <= 0 || spawn.VisibleBounds.Height <= 0)
            throw new ArgumentException("An unattached visual and valid spawn are required.");
        _timeline = new SnowballActorTimeline(firstEventId, false, firstTargetPetId: null, firstProjectileKind);
        _overlay = overlay;
        _visual = visual;
        _spawn = spawn;
        _overlay.Scene.Children.Add(visual);
        if (!_visual.TryPlace(overlay, spawn.HiddenBounds))
        {
            _overlay.Scene.Children.Remove(visual);
            throw new InvalidOperationException("The snowball overlay is not ready for placement.");
        }
    }

    public bool TryEnqueue(Guid eventId) => TryEnqueue(eventId, ThrowProjectileKind.Snowball);

    public bool TryEnqueue(Guid eventId, ThrowProjectileKind projectileKind)
    {
        _overlay.Dispatcher.VerifyAccess();
        return !_disposed && _timeline.TryEnqueue(eventId, targetPetId: null, projectileKind);
    }

    public void NotifyImpact(Guid eventId)
    {
        _overlay.Dispatcher.VerifyAccess();
        if (!_disposed) _timeline.NotifyImpact(eventId);
    }

    /// <summary>launch는 물리 픽셀 손 위치를 받는다. 실패 시 예외를 상위 관리자가 기록하고 정리한다.</summary>
    public void Advance(double seconds, double lookX, double lookY, Action<Guid, Point> launch)
    {
        _overlay.Dispatcher.VerifyAccess();
        ArgumentNullException.ThrowIfNull(launch);
        if (_disposed || !double.IsFinite(lookX) || !double.IsFinite(lookY)) return;
        _timeline.Advance(seconds, id =>
        {
            if (!_visual.TryGetHandPhysical(out var hand))
                throw new InvalidOperationException("Cannot project the snowball release hand.");
            launch(id, hand);
        }, (phase, before, step) =>
        {
            _visual.Animator.SetSnowballLaughing(phase == SnowballActorPhase.Laughing);
            if (phase == SnowballActorPhase.Throwing && before == 0
                && !_visual.Animator.TryStartSnowballThrow())
                throw new InvalidOperationException("Cannot start the scheduled snowball throw.");
            _visual.Animator.SetSnowballPeek(_spawn.Inward.X, _spawn.Inward.Y,
                _timeline.VisibilityProgress);
            _visual.Advance(step, lookX, lookY);
            if (!_visual.TryPlace(_overlay, _spawn.BoundsAt(_timeline.VisibilityProgress)))
                throw new InvalidOperationException("Cannot place the active snowball actor.");
            _overlay.UpdateLayout();
            _visual.SetSnowballHeld(phase == SnowballActorPhase.Throwing
                && _timeline.ThrowElapsed < SnowballThrowPose.ReleaseSeconds,
                _timeline.CurrentProjectileKind);
        }, () => _countershots > 0 && TryGetSnowballTargetPhysical(out _));
        if (_timeline.Phase == SnowballActorPhase.Complete) Dispose();
    }

    internal SnowballActorTimeline TransferToVisitor()
    {
        _timeline.PromoteToVisitor();
        ReleaseVisual();
        return _timeline;
    }

    public void Dispose()
    {
        _overlay.Dispatcher.VerifyAccess();
        if (_disposed) return;
        _timeline.Cancel();
        ReleaseVisual();
    }

    private void ReleaseVisual()
    {
        _disposed = true;
        _countershots = 0;
        _overlay.Scene.Children.Remove(_visual);
        _visual.Dispose();
    }
}
