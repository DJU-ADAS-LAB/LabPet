using System.Windows;

namespace LabPet.Client.Rendering.Snowfall;

/// <summary>
/// 데스크톱 눈 내림 시뮬레이션 상태.
/// </summary>
public enum DesktopSnowPhase
{
    Inactive = 0,
    Snowing = 1,
    Melting = 2
}

/// <summary>
/// 풀링되는 낙하 눈송이 입자 구조체.
/// </summary>
public struct SnowFlakeParticle
{
    public bool Active;
    public double X;
    public double Y;
    public double Vx;
    public double Vy;
    public float Radius;
    public float Opacity;
    public double SwayPhase;
    public double SwaySpeed;
    public double SwayAmplitude;
    public byte DepthLayer; // 0: 원경, 1: 중경, 2: 전경
    public bool CanAccumulate;
}

/// <summary>
/// 마우스 쓸기 또는 창 이동/닫힘 시 쌓인 눈에서 흩날리는 눈가루 입자 구조체.
/// </summary>
public struct SheddingSnowParticle
{
    public bool Active;
    public double X;
    public double Y;
    public double Vx;
    public double Vy;
    public float Radius;
    public float LifeSeconds;
    public float MaxLifeSeconds;
}

/// <summary>
/// 단일 모니터의 눈송이 낙하·표면 적설·창 이동 털림·마우스 흩날림 및 서서히 녹기 시뮬레이션 코어.
/// 고정 크기 배열 풀을 재사용해 프레임당 GC 할당을 최소화한다.
/// </summary>
public sealed class DesktopSnowSimulation
{
    private const int MinActiveFlakes = 110;
    private const int MaxActiveFlakes = 200;
    private const int MaxSheddingParticles = 420;
    private const double RampUpDurationSeconds = 15.0;
    private const double SurfaceMoveThresholdDip = 4.0;
    private const double SurfaceWidthChangeThresholdDip = 10.0;
    private const float BaseMeltRateDipPerSec = 2.6f;
    private const float SnowDepositBaseAmount = 2.85f;
    private const double SheddingGravityDipPerSecSq = 250.0;

    private readonly Random _random;
    private readonly SnowFlakeParticle[] _flakes;
    private readonly SheddingSnowParticle[] _shedding;
    private readonly Dictionary<string, SnowDriftSurface> _surfacesByKey = new(StringComparer.Ordinal);
    private readonly List<SnowDriftSurface> _surfaceList = [];

    private double _sceneWidthDip;
    private double _sceneHeightDip;
    private double _elapsedSnowingSeconds;
    private double _windClockSeconds;
    private int _targetFlakeCount;
    private int _sheddingWriteCursor;
    private bool _hasLastCursor;
    private Point _lastCursorDip;

    public DesktopSnowPhase Phase { get; private set; } = DesktopSnowPhase.Inactive;
    public ReadOnlySpan<SnowFlakeParticle> Flakes => _flakes;
    public ReadOnlySpan<SheddingSnowParticle> SheddingParticles => _shedding;
    public IReadOnlyList<SnowDriftSurface> Surfaces => _surfaceList;

    public int ActiveFlakeCount { get; private set; }
    public int ActiveSheddingCount { get; private set; }
    public float MaxAccumulatedHeightDip { get; private set; }

    public bool HasVisualWork =>
        Phase == DesktopSnowPhase.Snowing
        || ActiveFlakeCount > 0
        || ActiveSheddingCount > 0
        || MaxAccumulatedHeightDip > 0.12f;

    public DesktopSnowSimulation(double sceneWidthDip, double sceneHeightDip, int? seed = null)
    {
        _random = seed is { } s ? new Random(s) : new Random();
        _flakes = new SnowFlakeParticle[MaxActiveFlakes];
        _shedding = new SheddingSnowParticle[MaxSheddingParticles];
        Resize(sceneWidthDip, sceneHeightDip);
    }

    public void Resize(double sceneWidthDip, double sceneHeightDip)
    {
        _sceneWidthDip = Math.Max(64.0, sceneWidthDip);
        _sceneHeightDip = Math.Max(64.0, sceneHeightDip);
        _targetFlakeCount = Math.Clamp((int)Math.Round(_sceneWidthDip / 10.0), MinActiveFlakes, MaxActiveFlakes);
    }

    public void StartSnowing()
    {
        if (Phase == DesktopSnowPhase.Snowing)
        {
            return;
        }

        Phase = DesktopSnowPhase.Snowing;
        _elapsedSnowingSeconds = 0.0;
        _hasLastCursor = false;
    }

    public void BeginMelting()
    {
        if (Phase != DesktopSnowPhase.Snowing)
        {
            return;
        }

        Phase = DesktopSnowPhase.Melting;
        _hasLastCursor = false;
    }

    public void StopImmediately()
    {
        Phase = DesktopSnowPhase.Inactive;
        Array.Clear(_flakes);
        Array.Clear(_shedding);
        _surfacesByKey.Clear();
        _surfaceList.Clear();
        ActiveFlakeCount = 0;
        ActiveSheddingCount = 0;
        MaxAccumulatedHeightDip = 0f;
        _hasLastCursor = false;
    }

    /// <summary>
    /// 최신 표면 목록을 반영한다. 창이 이동하거나 사라지면 쌓였던 눈을 흩날림 입자로 방출한다.
    /// </summary>
    public void SyncSurfaces(IReadOnlyList<SnowSurfaceSpec> latestSpecs)
    {
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var spec in latestSpecs)
        {
            if (string.IsNullOrWhiteSpace(spec.Key) || spec.WidthDip < 8.0)
            {
                continue;
            }

            seenKeys.Add(spec.Key);
            if (_surfacesByKey.TryGetValue(spec.Key, out var existing))
            {
                var movedSignificantly =
                    Math.Abs(existing.TopDip - spec.TopDip) >= SurfaceMoveThresholdDip
                    || Math.Abs(existing.LeftDip - spec.LeftDip) >= SurfaceWidthChangeThresholdDip
                    || Math.Abs(existing.RightDip - spec.RightDip) >= SurfaceWidthChangeThresholdDip;

                if (!movedSignificantly)
                {
                    existing.UpdateBoundsInPlace(spec);
                    continue;
                }

                // 창이 크게 이동·리사이즈된 경우 기존 쌓인 눈을 떨어뜨리고 새 위치에 생성
                existing.DrainAllToShedding((x, y, amount) => EmitSheddingBurst(x, y, 0.0, -25.0, amount));
                var replaced = new SnowDriftSurface(spec);
                _surfacesByKey[spec.Key] = replaced;
            }
            else
            {
                _surfacesByKey[spec.Key] = new SnowDriftSurface(spec);
            }
        }

        foreach (var key in _surfacesByKey.Keys.ToArray())
        {
            if (seenKeys.Contains(key))
            {
                continue;
            }

            var removed = _surfacesByKey[key];
            removed.DrainAllToShedding((x, y, amount) => EmitSheddingBurst(x, y, 0.0, -20.0, amount));
            _surfacesByKey.Remove(key);
        }

        _surfaceList.Clear();
        _surfaceList.AddRange(_surfacesByKey.Values);
        RecomputeMaxHeight();
    }

    /// <summary>
    /// 마우스 커서의 현재 로컬 DIP 위치를 전달해 근처 공중 눈송이 와류와 쌓인 눈 흩날림을 처리한다.
    /// </summary>
    public void UpdatePointer(Point cursorDip, double dtSeconds)
    {
        if (Phase == DesktopSnowPhase.Inactive || dtSeconds <= 0.0001
            || !double.IsFinite(cursorDip.X) || !double.IsFinite(cursorDip.Y))
        {
            return;
        }

        if (!_hasLastCursor)
        {
            _lastCursorDip = cursorDip;
            _hasLastCursor = true;
            return;
        }

        var dx = cursorDip.X - _lastCursorDip.X;
        var dy = cursorDip.Y - _lastCursorDip.Y;
        _lastCursorDip = cursorDip;

        var dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 1.0)
        {
            return;
        }

        var vx = Math.Clamp(dx / dtSeconds, -1600.0, 1600.0);
        var vy = Math.Clamp(dy / dtSeconds, -1600.0, 1600.0);
        var speed = Math.Sqrt(vx * vx + vy * vy);
        if (speed < 15.0)
        {
            return;
        }

        var brushRadius = Math.Clamp(44.0 + speed * 0.04, 44.0, 84.0);

        // 1. 쌓인 눈 쓸어내기 및 흩날림 입자 방출
        var brushedAny = false;
        foreach (var surface in _surfaceList)
        {
            var carved = surface.Brush(
                cursorDip.X,
                cursorDip.Y,
                brushRadius,
                speed,
                dtSeconds,
                (x, y, amount) => EmitSheddingBurst(x, y, vx * 0.36, Math.Min(-65.0, vy * 0.25 - 85.0), amount));
            if (carved > 0)
            {
                brushedAny = true;
            }
        }

        // 2. 공중 눈송이 부드러운 와류 밀어내기
        var radiusSq = brushRadius * brushRadius;
        for (var i = 0; i < _flakes.Length; i++)
        {
            if (!_flakes[i].Active)
            {
                continue;
            }

            var fdx = _flakes[i].X - cursorDip.X;
            var fdy = _flakes[i].Y - cursorDip.Y;
            var dSq = fdx * fdx + fdy * fdy;
            if (dSq > radiusSq)
            {
                continue;
            }

            var falloff = 1.0 - Math.Sqrt(dSq) / brushRadius;
            _flakes[i].Vx = Math.Clamp(_flakes[i].Vx + vx * 0.28 * falloff, -280.0, 280.0);
            _flakes[i].Vy = Math.Clamp(_flakes[i].Vy + (vy * 0.14 - 30.0) * falloff, -160.0, 240.0);
        }

        if (brushedAny)
        {
            RecomputeMaxHeight();
        }
    }

    /// <summary>
    /// 시뮬레이션을 dtSeconds만큼 전진시킨다.
    /// </summary>
    public void Advance(double dtSeconds)
    {
        if (Phase == DesktopSnowPhase.Inactive)
        {
            return;
        }

        var dt = Math.Clamp(dtSeconds, 0.0, 0.1);
        if (dt <= 0)
        {
            return;
        }

        _windClockSeconds += dt;
        var globalWindX = Math.Sin(_windClockSeconds * 0.42) * 14.0 + Math.Cos(_windClockSeconds * 0.19) * 8.0;

        if (Phase == DesktopSnowPhase.Snowing)
        {
            _elapsedSnowingSeconds += dt;
            var rampRatio = Math.Clamp(_elapsedSnowingSeconds / RampUpDurationSeconds, 0.15, 1.0);
            var desiredCount = Math.Max(12, (int)Math.Round(_targetFlakeCount * rampRatio));
            SpawnFlakesUpTo(desiredCount);
        }
        else if (Phase == DesktopSnowPhase.Melting)
        {
            foreach (var surface in _surfaceList)
            {
                surface.Melt(BaseMeltRateDipPerSec, dt);
            }
        }

        UpdateFlakes(dt, globalWindX);
        UpdateSheddingParticles(dt, globalWindX * 0.5);
        RecomputeMaxHeight();

        if (Phase == DesktopSnowPhase.Melting && !HasVisualWork)
        {
            Phase = DesktopSnowPhase.Inactive;
        }
    }

    private void SpawnFlakesUpTo(int desiredCount)
    {
        var active = 0;
        for (var i = 0; i < _flakes.Length; i++)
        {
            if (_flakes[i].Active)
            {
                active++;
            }
        }

        // 한 프레임에 과도한 동시 생성을 방지하기 위해 최대 4개씩 부드럽게 보충
        var budget = Math.Min(4, desiredCount - active);
        if (budget <= 0)
        {
            return;
        }

        for (var i = 0; i < _flakes.Length && budget > 0; i++)
        {
            if (_flakes[i].Active)
            {
                continue;
            }

            InitFlake(ref _flakes[i]);
            budget--;
        }
    }

    private void InitFlake(ref SnowFlakeParticle flake)
    {
        var roll = _random.NextDouble();
        byte layer = roll < 0.30 ? (byte)0 : (roll < 0.72 ? (byte)1 : (byte)2);

        flake.Active = true;
        flake.X = _random.NextDouble() * _sceneWidthDip;
        flake.Y = -4.0 - _random.NextDouble() * 36.0;
        flake.Vx = 0.0;
        flake.DepthLayer = layer;
        flake.SwayPhase = _random.NextDouble() * Math.PI * 2.0;

        switch (layer)
        {
            case 0: // 원경: 작고 느리며 은은함
                flake.Radius = (float)(1.2 + _random.NextDouble() * 0.6);
                flake.Vy = 28.0 + _random.NextDouble() * 14.0;
                flake.Opacity = 0.48f;
                flake.SwaySpeed = 1.1 + _random.NextDouble() * 0.7;
                flake.SwayAmplitude = 8.0 + _random.NextDouble() * 6.0;
                flake.CanAccumulate = _random.NextDouble() < 0.35;
                break;
            case 1: // 중경
                flake.Radius = (float)(1.9 + _random.NextDouble() * 0.7);
                flake.Vy = 40.0 + _random.NextDouble() * 16.0;
                flake.Opacity = 0.74f;
                flake.SwaySpeed = 1.4 + _random.NextDouble() * 0.8;
                flake.SwayAmplitude = 12.0 + _random.NextDouble() * 8.0;
                flake.CanAccumulate = _random.NextDouble() < 0.80;
                break;
            default: // 전경: 크고 선명하며 활발하게 적설
                flake.Radius = (float)(2.6 + _random.NextDouble() * 0.8);
                flake.Vy = 52.0 + _random.NextDouble() * 18.0;
                flake.Opacity = 0.92f;
                flake.SwaySpeed = 1.7 + _random.NextDouble() * 0.9;
                flake.SwayAmplitude = 14.0 + _random.NextDouble() * 10.0;
                flake.CanAccumulate = true;
                break;
        }
    }

    private void UpdateFlakes(double dt, double globalWindX)
    {
        var activeCount = 0;
        for (var i = 0; i < _flakes.Length; i++)
        {
            if (!_flakes[i].Active)
            {
                continue;
            }

            ref var f = ref _flakes[i];
            f.SwayPhase += f.SwaySpeed * dt;
            var swayVx = Math.Sin(f.SwayPhase) * f.SwayAmplitude;

            // 마우스 와류로 부여된 추가 속도 감쇠
            f.Vx *= Math.Max(0.0, 1.0 - 2.8 * dt);
            var targetVy = f.DepthLayer switch { 0 => 35.0, 1 => 48.0, _ => 60.0 };
            f.Vy += (targetVy - f.Vy) * Math.Min(1.0, 2.2 * dt);

            var prevY = f.Y;
            f.X += (globalWindX + swayVx + f.Vx) * dt;
            f.Y += f.Vy * dt;

            // 좌우 래핑
            if (f.X < -8.0) f.X += _sceneWidthDip + 16.0;
            else if (f.X > _sceneWidthDip + 8.0) f.X -= _sceneWidthDip + 16.0;

            var landed = false;
            if (Phase == DesktopSnowPhase.Snowing && f.CanAccumulate && f.Vy > 0)
            {
                landed = TryLandOnSurface(f.X, prevY, f.Y, f.Radius);
            }

            if (landed || f.Y > _sceneHeightDip + 8.0)
            {
                if (Phase == DesktopSnowPhase.Snowing)
                {
                    InitFlake(ref f);
                    activeCount++;
                }
                else
                {
                    f.Active = false;
                }
            }
            else
            {
                activeCount++;
            }
        }

        ActiveFlakeCount = activeCount;
    }

    private bool TryLandOnSurface(double xDip, double prevY, double nextY, float flakeRadius)
    {
        SnowDriftSurface? bestHit = null;
        var bestHitY = double.PositiveInfinity;

        for (var i = 0; i < _surfaceList.Count; i++)
        {
            var surface = _surfaceList[i];
            if (xDip < surface.LeftDip || xDip > surface.RightDip)
            {
                continue;
            }

            var snowTopY = surface.GetSnowTopY(xDip);
            if (prevY <= snowTopY + 3.0 && nextY >= snowTopY)
            {
                // 창 상단/펫 머리가 아래쪽 작업표시줄 눈송이를 모두 가리지 않도록 일부 눈송이는 자연스럽게 통과시킨다.
                if (surface.Kind != SnowSurfaceKind.Taskbar && _random.NextDouble() > 0.52)
                {
                    continue;
                }

                if (snowTopY < bestHitY)
                {
                    bestHitY = snowTopY;
                    bestHit = surface;
                }
            }
        }

        if (bestHit is null)
        {
            return false;
        }

        var depositScale = bestHit.Kind switch
        {
            SnowSurfaceKind.Taskbar => 1.15f,
            SnowSurfaceKind.PetHead => 1.25f,
            _ => 0.95f
        };
        var depositAmount = SnowDepositBaseAmount * depositScale * (flakeRadius / 2.2f);
        bestHit.Deposit(xDip, depositAmount);
        return true;
    }

    private void EmitSheddingBurst(double x, double y, double baseVx, double baseVy, float amountDip)
    {
        var count = Math.Clamp((int)Math.Ceiling(amountDip * 1.45), 2, 6);
        for (var i = 0; i < count; i++)
        {
            ref var p = ref _shedding[_sheddingWriteCursor];
            _sheddingWriteCursor = (_sheddingWriteCursor + 1) % _shedding.Length;

            if (!p.Active)
            {
                ActiveSheddingCount++;
            }

            p.Active = true;
            p.X = x + (_random.NextDouble() - 0.5) * 10.0;
            p.Y = y + (_random.NextDouble() - 0.5) * 6.0;
            p.Vx = baseVx + (_random.NextDouble() - 0.5) * 165.0;
            p.Vy = baseVy + (_random.NextDouble() - 0.5) * 105.0;
            p.Radius = (float)(1.4 + _random.NextDouble() * 2.4);
            p.MaxLifeSeconds = (float)(0.50 + _random.NextDouble() * 0.75);
            p.LifeSeconds = p.MaxLifeSeconds;
        }
    }

    private void UpdateSheddingParticles(double dt, double windX)
    {
        var active = 0;
        for (var i = 0; i < _shedding.Length; i++)
        {
            if (!_shedding[i].Active)
            {
                continue;
            }

            ref var p = ref _shedding[i];
            p.LifeSeconds -= (float)dt;
            if (p.LifeSeconds <= 0f || p.Y > _sceneHeightDip + 12.0)
            {
                p.Active = false;
                continue;
            }

            p.Vx = (p.Vx + windX * dt) * Math.Max(0.0, 1.0 - 1.6 * dt);
            p.Vy += SheddingGravityDipPerSecSq * dt;
            p.X += p.Vx * dt;
            p.Y += p.Vy * dt;
            active++;
        }

        ActiveSheddingCount = active;
    }

    private void RecomputeMaxHeight()
    {
        var max = 0f;
        for (var i = 0; i < _surfaceList.Count; i++)
        {
            if (_surfaceList[i].PeakHeightDip > max)
            {
                max = _surfaceList[i].PeakHeightDip;
            }
        }

        MaxAccumulatedHeightDip = max;
    }
}
