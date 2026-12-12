namespace LabPet.Client.Rendering.Snowfall;

/// <summary>
/// 눈이 쌓일 수 있는 데스크톱 표면의 종류.
/// </summary>
public enum SnowSurfaceKind
{
    Taskbar = 0,
    WindowTopEdge = 1,
    PetHead = 2
}

/// <summary>
/// 모니터 장면 로컬 DIP 좌표계 기준의 적설 가능 표면 구간 명세.
/// </summary>
public readonly record struct SnowSurfaceSpec(
    string Key,
    SnowSurfaceKind Kind,
    double LeftDip,
    double RightDip,
    double TopDip,
    float MaxSnowHeightDip,
    double ArchDip = 0.0)
{
    public double WidthDip => Math.Max(0.0, RightDip - LeftDip);
}

/// <summary>
/// 단일 표면 구간에 대한 1차원 적설 높이맵.
/// 착지 시 가우시안 분배 및 안식각 완화로 자연스러운 곡선을 만들고,
/// 마우스 쓸기·창 이동 시 깎인 눈을 흩날림 눈가루 입자로 변환한다.
/// </summary>
public sealed class SnowDriftSurface
{
    public const double BinWidthDip = 4.0;
    private const float MaxSlopePerBin = 1.15f;
    private const float MinVisibleHeight = 0.08f;

    private readonly float[] _heights;

    public string Key { get; }
    public SnowSurfaceKind Kind { get; }
    public double LeftDip { get; private set; }
    public double RightDip { get; private set; }
    public double TopDip { get; private set; }
    public float MaxSnowHeightDip { get; }
    public double ArchDip { get; private set; }

    public int BinCount => _heights.Length;
    public ReadOnlySpan<float> Heights => _heights;
    public float PeakHeightDip { get; private set; }

    public SnowDriftSurface(SnowSurfaceSpec spec)
    {
        Key = spec.Key;
        Kind = spec.Kind;
        LeftDip = spec.LeftDip;
        RightDip = spec.RightDip;
        TopDip = spec.TopDip;
        MaxSnowHeightDip = Math.Max(1.0f, spec.MaxSnowHeightDip);
        ArchDip = Math.Max(0.0, spec.ArchDip);

        var count = Math.Clamp((int)Math.Ceiling(spec.WidthDip / BinWidthDip), 2, 1280);
        _heights = new float[count];
    }

    /// <summary>
    /// 펫 호흡처럼 미세한 위치 변동 시 기존 적설 높이를 유지한 채 좌표만 부드럽게 갱신한다.
    /// </summary>
    public void UpdateBoundsInPlace(SnowSurfaceSpec updated)
    {
        LeftDip = updated.LeftDip;
        RightDip = updated.RightDip;
        TopDip = updated.TopDip;
        ArchDip = Math.Max(0.0, updated.ArchDip);
    }

    /// <summary>
    /// 주어진 로컬 X 좌표에서의 표면 기준 Y(아치 곡선 포함)를 반환한다.
    /// </summary>
    public double GetBaselineY(double xDip)
    {
        if (ArchDip <= 0.01)
        {
            return TopDip;
        }

        var width = Math.Max(1.0, RightDip - LeftDip);
        var u = Math.Clamp((xDip - LeftDip) / width, 0.0, 1.0);
        var centered = 2.0 * u - 1.0; // -1 ~ +1
        return TopDip + ArchDip * centered * centered;
    }

    /// <summary>
    /// 특정 X 위치에서 현재 쌓인 눈의 최상단 Y 좌표를 반환한다.
    /// </summary>
    public double GetSnowTopY(double xDip)
    {
        var idx = XToBinIndex(xDip);
        return GetBaselineY(xDip) - _heights[idx];
    }

    public double GetBinCenterX(int index)
    {
        var width = Math.Max(1.0, RightDip - LeftDip);
        return LeftDip + ((index + 0.5) / _heights.Length) * width;
    }

    /// <summary>
    /// 눈송이 착지 시 가우시안 커널로 적설하고 인접 bin 안식각 완화를 적용한다.
    /// </summary>
    public void Deposit(double xDip, float amountDip)
    {
        if (amountDip <= 0f || xDip < LeftDip || xDip > RightDip)
        {
            return;
        }

        var center = XToBinIndex(xDip);
        // 넓은 가우시안 커널(±3칸)로 뾰족하지 않고 몽글한 눈 언덕 실루엣을 형성한다.
        AddClamped(center, amountDip * 0.28f);
        if (center > 0) AddClamped(center - 1, amountDip * 0.22f);
        if (center + 1 < _heights.Length) AddClamped(center + 1, amountDip * 0.22f);
        if (center > 1) AddClamped(center - 2, amountDip * 0.14f);
        if (center + 2 < _heights.Length) AddClamped(center + 2, amountDip * 0.14f);
        if (center > 2) AddClamped(center - 3, amountDip * 0.07f);
        if (center + 3 < _heights.Length) AddClamped(center + 3, amountDip * 0.07f);

        // 국소 안식각 완화 (착지 주변 10칸 스캔으로 완만한 경사 유지)
        var start = Math.Max(0, center - 5);
        var end = Math.Min(_heights.Length - 2, center + 5);
        for (var i = start; i <= end; i++)
        {
            var diff = _heights[i] - _heights[i + 1];
            if (diff > MaxSlopePerBin)
            {
                var transfer = (diff - MaxSlopePerBin) * 0.45f;
                _heights[i] -= transfer;
                _heights[i + 1] = Math.Min(GetBinCap(i + 1), _heights[i + 1] + transfer);
            }
            else if (-diff > MaxSlopePerBin)
            {
                var transfer = (-diff - MaxSlopePerBin) * 0.45f;
                _heights[i + 1] -= transfer;
                _heights[i] = Math.Min(GetBinCap(i), _heights[i] + transfer);
            }
        }

        RecomputePeak();
    }

    /// <summary>
    /// 마우스 커서 움직임으로 반경 내 쌓인 눈을 깎아내고 흩날림 입자 방출 콜백을 호출한다.
    /// </summary>
    public int Brush(
        double cursorX,
        double cursorY,
        double radiusDip,
        double cursorSpeedDipPerSec,
        double dtSeconds,
        Action<double, double, float> emitShedding)
    {
        if (PeakHeightDip < MinVisibleHeight || radiusDip <= 0 || dtSeconds <= 0)
        {
            return 0;
        }

        if (cursorX + radiusDip < LeftDip || cursorX - radiusDip > RightDip)
        {
            return 0;
        }

        var minY = TopDip - PeakHeightDip - radiusDip;
        var maxY = TopDip + ArchDip + radiusDip;
        if (cursorY < minY || cursorY > maxY)
        {
            return 0;
        }

        var firstBin = Math.Max(0, XToBinIndex(cursorX - radiusDip));
        var lastBin = Math.Min(_heights.Length - 1, XToBinIndex(cursorX + radiusDip));
        var radiusSq = radiusDip * radiusDip;
        var speedFactor = (float)Math.Clamp(cursorSpeedDipPerSec / 180.0, 0.35, 3.8);
        var removedCount = 0;

        for (var i = firstBin; i <= lastBin; i++)
        {
            var h = _heights[i];
            if (h < MinVisibleHeight)
            {
                continue;
            }

            var bx = GetBinCenterX(i);
            var by = GetBaselineY(bx) - h * 0.5;
            var dx = bx - cursorX;
            var dy = by - cursorY;
            var distSq = dx * dx + dy * dy;
            if (distSq > radiusSq)
            {
                continue;
            }

            var falloff = (float)(1.0 - Math.Sqrt(distSq) / radiusDip);
            var carve = Math.Min(h, (float)(42.0 * speedFactor * falloff * dtSeconds + 2.4 * falloff));
            if (carve <= 0.05f)
            {
                continue;
            }

            _heights[i] = Math.Max(0f, h - carve);
            if (_heights[i] < MinVisibleHeight)
            {
                _heights[i] = 0f;
            }

            emitShedding(bx, by, carve);
            removedCount++;
        }

        if (removedCount > 0)
        {
            RecomputePeak();
        }

        return removedCount;
    }

    /// <summary>
    /// 복귀 후 전체 적설을 일정 속도로 부드럽게 녹인다.
    /// </summary>
    public void Melt(float rateDipPerSec, double dtSeconds)
    {
        if (PeakHeightDip <= 0f || rateDipPerSec <= 0f || dtSeconds <= 0)
        {
            return;
        }

        var delta = (float)(rateDipPerSec * dtSeconds);
        var peak = 0f;
        for (var i = 0; i < _heights.Length; i++)
        {
            var next = _heights[i] - delta;
            if (next < MinVisibleHeight)
            {
                _heights[i] = 0f;
            }
            else
            {
                _heights[i] = next;
                if (next > peak)
                {
                    peak = next;
                }
            }
        }

        PeakHeightDip = peak;
    }

    /// <summary>
    /// 창 이동 또는 닫힘 시 표면에 쌓여 있던 눈을 모두 털어내어 흩날림 입자로 방출한다.
    /// </summary>
    public void DrainAllToShedding(Action<double, double, float> emitShedding, int maxSamples = 36)
    {
        if (PeakHeightDip < MinVisibleHeight)
        {
            Array.Clear(_heights);
            PeakHeightDip = 0f;
            return;
        }

        var stride = Math.Max(1, _heights.Length / Math.Max(1, maxSamples));
        for (var i = 0; i < _heights.Length; i += stride)
        {
            var h = _heights[i];
            if (h < MinVisibleHeight)
            {
                continue;
            }

            var bx = GetBinCenterX(i);
            var by = GetBaselineY(bx) - h * 0.5;
            emitShedding(bx, by, h);
        }

        Array.Clear(_heights);
        PeakHeightDip = 0f;
    }

    private void AddClamped(int index, float delta)
    {
        var cap = GetBinCap(index);
        _heights[index] = Math.Min(cap, _heights[index] + delta);
    }

    private float GetBinCap(int index)
    {
        // 표면 양끝 2칸은 부드럽게 테이퍼링해 모서리가 자연스럽게 둥글어지도록 한다.
        if (_heights.Length <= 4)
        {
            return MaxSnowHeightDip;
        }

        if (index == 0 || index == _heights.Length - 1)
        {
            return MaxSnowHeightDip * 0.35f;
        }

        if (index == 1 || index == _heights.Length - 2)
        {
            return MaxSnowHeightDip * 0.72f;
        }

        return MaxSnowHeightDip;
    }

    private int XToBinIndex(double xDip)
    {
        var width = Math.Max(1.0, RightDip - LeftDip);
        var ratio = Math.Clamp((xDip - LeftDip) / width, 0.0, 0.999999);
        return (int)(ratio * _heights.Length);
    }

    private void RecomputePeak()
    {
        var peak = 0f;
        for (var i = 0; i < _heights.Length; i++)
        {
            if (_heights[i] > peak)
            {
                peak = _heights[i];
            }
        }

        PeakHeightDip = peak;
    }
}
