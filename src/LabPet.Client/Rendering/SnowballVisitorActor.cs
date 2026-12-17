using System.Windows;
using System.Windows.Controls;
using LabPet.Client.Interop;
using LabPet.Client.Views;
using LabPet.Shared.Protocol;

namespace LabPet.Client.Rendering;

/// <summary>이미 떠 있는 방문 펫의 리그에서 투척하고 팝업·입력 상태를 유지한다.</summary>
internal sealed class SnowballVisitorActor : ISnowballActor
{
    private readonly VisitorPetWindow _visitor;
    private readonly SnowballActorTimeline _timeline;
    private readonly Func<Guid, VisitorPetWindow?>? _findVisitor;
    private readonly Func<Point, Rect?, SnowballFlightPlacement?>? _placeFlight;
    private FrameworkElement? _held;
    private ThrowProjectileKind _heldKind = ThrowProjectileKind.Snowball;
    private Canvas? _heldCanvas;
    private bool _disposed;
    private bool _resumeThrow;

    public SnowballOverlayWindow Overlay { get; }
    public SnowballActorPhase Phase => _timeline.Phase;
    public ThrowProjectileKind CurrentProjectileKind => _timeline.CurrentProjectileKind;
    internal Guid? CurrentTargetPetId => _timeline.CurrentTargetPetId;
    public Rect OccupiedBounds => Win32WindowHelper.TryGetWindowPhysicalBounds(_visitor, out var bounds)
        ? bounds : Rect.Empty;

    internal SnowballVisitorActor(
        SnowballOverlayWindow overlay,
        VisitorPetWindow visitor,
        Guid eventId,
        Guid? targetPetId = null,
        Func<Guid, VisitorPetWindow?>? findVisitor = null,
        Func<Point, Rect?, SnowballFlightPlacement?>? placeFlight = null,
        ThrowProjectileKind firstProjectileKind = ThrowProjectileKind.Snowball)
        : this(overlay, visitor, new SnowballActorTimeline(eventId, isVisitor: true, firstTargetPetId: targetPetId, firstProjectileKind), findVisitor, placeFlight)
    {
    }

    internal SnowballVisitorActor(
        SnowballOverlayWindow overlay,
        VisitorPetWindow visitor,
        SnowballActorTimeline timeline,
        Func<Guid, VisitorPetWindow?>? findVisitor = null,
        Func<Point, Rect?, SnowballFlightPlacement?>? placeFlight = null)
    {
        Overlay = overlay;
        _visitor = visitor;
        _timeline = timeline;
        _findVisitor = findVisitor;
        _placeFlight = placeFlight;
        _resumeThrow = timeline.ThrowElapsed > 0;
        if (!visitor.TryUseSnowballPose())
            throw new InvalidOperationException("방문 펫의 투척 자세를 시작할 수 없습니다.");
    }

    public bool TryEnqueue(Guid eventId) => TryEnqueue(eventId, targetPetId: null, ThrowProjectileKind.Snowball);
    public bool TryEnqueue(Guid eventId, ThrowProjectileKind projectileKind) => TryEnqueue(eventId, targetPetId: null, projectileKind);
    internal bool TryEnqueue(Guid eventId, Guid? targetPetId, ThrowProjectileKind projectileKind = ThrowProjectileKind.Snowball)
        => !_disposed && _timeline.TryEnqueue(eventId, targetPetId, projectileKind);
    internal void ClearWitnessPending() => _timeline.ClearWitnessPending();
    public void NotifyImpact(Guid eventId) => _timeline.NotifyImpact(eventId);

    internal bool TryGetCurrentTargetPhysical(out Point targetPhysical)
    {
        targetPhysical = default;
        if (_disposed || _timeline.CurrentTargetPetId is not { } targetId) return false;
        return _findVisitor?.Invoke(targetId) is { IsAvailableForMessages: true } targetVisitor
            && targetVisitor.TryGetSnowballTargetPhysical(out targetPhysical);
    }

    public void Advance(double seconds, double lookX, double lookY, Action<Guid, Point> launch)
    {
        if (_disposed) return;
        if (_visitor.IsSnowballThrowBlocked)
        {
            HideHeld();
            if (!_visitor.AdvanceSnowballPose(SnowballActorPhase.Throwing, null, seconds, lookX, lookY))
                throw new InvalidOperationException("방문 펫의 대기 자세를 갱신할 수 없습니다.");
            return;
        }
        _timeline.Advance(seconds, id =>
        {
            HideHeld();
            if (!_visitor.TryGetSnowballHandPhysical(out var hand))
                throw new InvalidOperationException("방문 펫 손의 화면 위치를 확인할 수 없습니다.");
            launch(id, hand);
        }, (phase, before, step) =>
        {
            double? startFrom = phase == SnowballActorPhase.Throwing && (before == 0 || _resumeThrow) ? before : null;
            if (!_visitor.AdvanceSnowballPose(phase, startFrom, step, lookX, lookY))
                throw new InvalidOperationException("방문 펫의 투척 자세를 갱신할 수 없습니다.");
            _resumeThrow = false;

            if (phase == SnowballActorPhase.Throwing && _timeline.ThrowElapsed < SnowballThrowPose.ReleaseSeconds
                && _visitor.TryGetSnowballHandPhysical(out var hand)
                && TryResolveHeldPlacement(hand, out var canvas, out var local))
            {
                var kind = _timeline.CurrentProjectileKind;
                if (_held is null || _heldKind != kind)
                {
                    if (_held is not null) _heldCanvas?.Children.Remove(_held);
                    _heldCanvas = null;
                    _heldKind = kind;
                    _held = ProjectileVisualFactory.CreateProjectileVisual(kind, baseDiameterDip: 14, forFlight: false);
                }

                if (!ReferenceEquals(_heldCanvas, canvas))
                {
                    _heldCanvas?.Children.Remove(_held);
                    canvas.Children.Add(_held);
                    _heldCanvas = canvas;
                }

                Canvas.SetLeft(_held, local.X - _held.Width / 2);
                Canvas.SetTop(_held, local.Y - _held.Height / 2);
                _held.Visibility = Visibility.Visible;
            }
            else
            {
                HideHeld();
            }
        });
    }

    private bool TryResolveHeldPlacement(Point handPhysical, out Canvas canvas, out Point localDip)
    {
        if (_placeFlight is not null && _placeFlight(handPhysical, null) is { } placed)
        {
            canvas = placed.Canvas;
            localDip = placed.Local;
            return true;
        }

        if (Overlay.TryScreenPhysicalToSceneDip(handPhysical, out localDip))
        {
            canvas = Overlay.Scene;
            return true;
        }

        canvas = Overlay.Scene;
        return false;
    }

    private void HideHeld()
    {
        if (_held is not null)
        {
            _held.Visibility = Visibility.Collapsed;
            _heldCanvas?.Children.Remove(_held);
            _heldCanvas = null;
        }
    }

    public void Dispose()
    {
        Overlay.Dispatcher.VerifyAccess();
        if (_disposed) return;
        _disposed = true;
        _timeline.Cancel();
        HideHeld();
        _visitor.ReleaseSnowballPose();
    }
}
