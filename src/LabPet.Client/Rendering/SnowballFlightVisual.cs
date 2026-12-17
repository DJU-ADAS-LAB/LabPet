using System.Windows;
using System.Windows.Controls;
using LabPet.Shared.Protocol;

namespace LabPet.Client.Rendering;

internal readonly record struct SnowballFlightPlacement(Canvas Canvas, Point Local);

/// <summary>공용 오버레이의 로컬 DIP에서 비행과 명중 효과를 연결한다. 자체 타이머 없음.</summary>
internal sealed class SnowballFlightVisual : Canvas, IDisposable
{
    private readonly SnowballTrajectory _trajectory;
    private readonly FrameworkElement _projectile;
    private readonly Func<Point, SnowballFlightPlacement?>? _placePhysical;
    private readonly Func<Point, bool>? _escaped;
    private readonly bool _spinClockwise;
    private IProjectileImpactVisual? _impact;
    private Point? _impactPhysicalAnchor;
    private double _flightElapsed;
    private bool _disposed;
    private bool _finishedWithoutImpact;
    private bool _extendedForMovingTarget;
    internal ThrowProjectileKind ProjectileKind { get; }
    internal bool IsComplete => _disposed || _finishedWithoutImpact || (_impact?.IsComplete ?? false);
    internal bool IsPhysical => _placePhysical is not null;
    internal bool IsFlying => !IsComplete && !_trajectory.IsComplete;
    internal Point Position => _trajectory.Position;

    internal SnowballFlightVisual(Point start, Point target, double durationSeconds, double arcHeight,
        Func<Point, SnowballFlightPlacement?>? placePhysical = null, Func<Point, bool>? escaped = null,
        ThrowProjectileKind projectileKind = ThrowProjectileKind.Snowball)
    {
        ProjectileKind = projectileKind;
        _spinClockwise = target.X >= start.X;
        _trajectory = new SnowballTrajectory(start, target, durationSeconds, arcHeight);
        _placePhysical = placePhysical;
        _escaped = escaped;
        IsHitTestVisible = false;
        Focusable = false;
        _projectile = ProjectileVisualFactory.CreateProjectileVisual(projectileKind, baseDiameterDip: 14, forFlight: true);
        Children.Add(_projectile);
        PlaceBall();
    }

    internal bool TryRetarget(Point target)
    {
        Dispatcher.VerifyAccess();
        return !_disposed && _impact is null && _trajectory.TryRetarget(target);
    }

    internal void TrackPhysicalTarget(Point target)
    {
        if (!IsFlying || TryRetarget(target) || _extendedForMovingTarget
            || (target - _trajectory.Destination).Length <= 12) return;
        _extendedForMovingTarget = true;
        _trajectory.Redirect(target, 0.12);
    }

    internal void TrackImpactPhysical(Point target)
    {
        if (_disposed || _impact is null) return;
        _impactPhysicalAnchor = target;
    }

    internal void RedirectOutside(Point target, double seconds)
    {
        if (IsFlying) _trajectory.Redirect(target, seconds);
    }

    /// <summary>명중한 호출에서만 true. 소유자는 피격 반응·타임라인 통지를 한 번 처리한다.</summary>
    internal bool Advance(double deltaSeconds, bool canImpact = true, Point? impactTargetDip = null)
    {
        Dispatcher.VerifyAccess();
        if (IsComplete || !double.IsFinite(deltaSeconds) || deltaSeconds <= 0) return false;
        if (_impact is { } impact)
        {
            if (_placePhysical is not null)
            {
                if (PlaceAt(_impactPhysicalAnchor ?? Position) is { } effectCenter)
                {
                    SetLeft(impact.Element, effectCenter.X - impact.HalfExtentDip);
                    SetTop(impact.Element, effectCenter.Y - impact.HalfExtentDip);
                }
            }
            else if (impactTargetDip is { } followDip && double.IsFinite(followDip.X) && double.IsFinite(followDip.Y))
            {
                // 달걀 등 명중 잔여 연출이 내 펫 드래그 이동을 자연스럽게 따라붙는다.
                SetLeft(impact.Element, followDip.X - impact.HalfExtentDip);
                SetTop(impact.Element, followDip.Y - impact.HalfExtentDip);
            }
            impact.Advance(deltaSeconds);
            return false;
        }
        var remaining = _trajectory.RemainingSeconds;
        var hit = _trajectory.Advance(deltaSeconds);
        _flightElapsed += deltaSeconds;
        ProjectileVisualFactory.UpdateFlightSpin(_projectile, ProjectileKind, _flightElapsed, _spinClockwise);
        if (_escaped?.Invoke(Position) == true || (hit && !canImpact))
        {
            _finishedWithoutImpact = true;
            return false;
        }
        var local = PlaceBall();
        if (!hit) return false;
        if (local is not { } impactCenter)
        {
            _finishedWithoutImpact = true;
            return false;
        }
        Children.Remove(_projectile);
        _impactPhysicalAnchor = Position;
        _impact = ProjectileVisualFactory.CreateImpactVisual(ProjectileKind);
        SetLeft(_impact.Element, impactCenter.X - _impact.HalfExtentDip);
        SetTop(_impact.Element, impactCenter.Y - _impact.HalfExtentDip);
        Children.Add(_impact.Element);
        _impact.Advance(Math.Max(0, deltaSeconds - remaining));
        return true;
    }

    private Point? PlaceBall() => PlaceAt(Position);

    private Point? PlaceAt(Point position)
    {
        var local = position;
        if (_placePhysical is not null)
        {
            var placement = _placePhysical(position);
            var parent = Parent as Canvas;
            if (!ReferenceEquals(parent, placement?.Canvas))
            {
                parent?.Children.Remove(this);
                placement?.Canvas.Children.Add(this);
            }
            if (placement is not { } placed) return null;
            local = placed.Local;
        }
        SetLeft(_projectile, local.X - _projectile.Width / 2);
        SetTop(_projectile, local.Y - _projectile.Height / 2);
        return local;
    }

    public void Dispose()
    {
        Dispatcher.VerifyAccess();
        if (_disposed) return;
        _disposed = true;
        if (Parent is Canvas canvas) canvas.Children.Remove(this);
        Children.Clear();
        _impact = null;
    }
}
