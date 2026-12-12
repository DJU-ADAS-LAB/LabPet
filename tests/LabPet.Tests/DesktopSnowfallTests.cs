using System.IO;
using System.Text.Json;
using System.Windows;
using LabPet.Client.Interop;
using LabPet.Client.Network;
using LabPet.Client.Rendering.Snowfall;
using LabPet.Client.Social;
using LabPet.Client.Solo;
using LabPet.Client.Storage;
using LabPet.Client.ViewModels;
using LabPet.Shared.Models;
using LabPet.Shared.Protocol;
using Xunit;

namespace LabPet.Tests;

public sealed class DesktopSnowfallTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "LabPet_SnowTest_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void VisibilityCalculator_ComputesTaskbarOccludedWindowsAndPetHead()
    {
        var scene = new Rect(0, 0, 1920, 1080);
        var workArea = new Rect(0, 0, 1920, 1040);

        // 앞쪽 창(0x10)이 뒤쪽 창(0x20) 상단의 중앙 구간을 덮고 있고, 0x30은 최대화(상단 밀착) 창
        var windows = new List<DesktopSurfaceVisibilityCalculator.WindowOcclusionRect>
        {
            new(0x10, new Rect(500, 180, 400, 320)),
            new(0x20, new Rect(200, 260, 1000, 400)),
            new(0x30, new Rect(0, 0, 1920, 1040)),
            new(0x40, new Rect(520, 220, 360, 200)) // 0x10에 완전히 가려짐
        };
        var petHead = new Rect(1650, 820, 96, 10);

        var surfaces = DesktopSurfaceVisibilityCalculator.ComputeVisibleSurfaces(scene, workArea, windows, petHead);

        // 1. 작업표시줄 상단(y=1040)
        var taskbar = Assert.Single(surfaces, s => s.Kind == SnowSurfaceKind.Taskbar);
        Assert.Equal(1040, taskbar.TopDip);
        Assert.Equal(0, taskbar.LeftDip);
        Assert.Equal(1920, taskbar.RightDip);

        // 2. 앞쪽 창(0x10)은 모서리 여백(6 DIP)을 제외하고 전체 노출
        var frontWin = Assert.Single(surfaces, s => s.Key.StartsWith("hwnd:10:", StringComparison.Ordinal));
        Assert.Equal(180, frontWin.TopDip);
        Assert.Equal(506, frontWin.LeftDip);
        Assert.Equal(894, frontWin.RightDip);

        // 3. 뒤쪽 창(0x20)은 앞쪽 창(500..900)에 의해 좌([206, 500])와 우([900, 1194]) 두 구간으로 분할됨
        var backSegments = surfaces.Where(s => s.Key.StartsWith("hwnd:20:", StringComparison.Ordinal)).OrderBy(s => s.LeftDip).ToList();
        Assert.Equal(2, backSegments.Count);
        Assert.Equal(206, backSegments[0].LeftDip);
        Assert.Equal(500, backSegments[0].RightDip);
        Assert.Equal(900, backSegments[1].LeftDip);
        Assert.Equal(1194, backSegments[1].RightDip);

        // 4. 최대화 창(0x30)과 완전 가림 창(0x40)은 제외
        Assert.DoesNotContain(surfaces, s => s.Key.StartsWith("hwnd:30:", StringComparison.Ordinal));
        Assert.DoesNotContain(surfaces, s => s.Key.StartsWith("hwnd:40:", StringComparison.Ordinal));

        // 5. 펫 머리 위 아치 표면
        var pet = Assert.Single(surfaces, s => s.Kind == SnowSurfaceKind.PetHead);
        Assert.Equal(1650, pet.LeftDip);
        Assert.Equal(1746, pet.RightDip);
        Assert.Equal(820, pet.TopDip);
        Assert.Equal(10, pet.ArchDip);
    }

    [Fact]
    public void VisibilityCalculator_FiltersNarrowSegmentsAndUsesBottomWhenTaskbarHidden()
    {
        var scene = new Rect(0, 0, 1280, 720);
        var workArea = new Rect(0, 0, 1280, 720); // 자동 숨김 작업표시줄

        var windows = new List<DesktopSurfaceVisibilityCalculator.WindowOcclusionRect>
        {
            new(0x01, new Rect(150, 100, 600, 400)),
            // 뒤쪽 창이 좌측으로 40px만 삐져나옴 (< MinVisibleWindowSegmentDip 80px) -> 제외 대상
            new(0x02, new Rect(110, 200, 500, 300))
        };

        var surfaces = DesktopSurfaceVisibilityCalculator.ComputeVisibleSurfaces(scene, workArea, windows, null);
        var taskbar = Assert.Single(surfaces, s => s.Kind == SnowSurfaceKind.Taskbar);
        Assert.Equal(720, taskbar.TopDip);
        Assert.DoesNotContain(surfaces, s => s.Key.StartsWith("hwnd:2:", StringComparison.Ordinal));
    }

    [Fact]
    public void SnowDriftSurface_CapsMaxHeightRelaxesSlopeAndDrainsToShedding()
    {
        var spec = new SnowSurfaceSpec("win:1", SnowSurfaceKind.WindowTopEdge, 100, 300, 200, 12.0f);
        var drift = new SnowDriftSurface(spec);

        for (var i = 0; i < 60; i++)
        {
            drift.Deposit(200, 2.0f);
        }

        Assert.InRange(drift.PeakHeightDip, 10.0f, 12.0f);
        // 중앙에 집중 적설되어도 안식각 완화로 인접 구간으로 퍼졌는지 확인
        var nonZeroBins = 0;
        foreach (var h in drift.Heights)
        {
            if (h > 0.2f) nonZeroBins++;
        }
        Assert.True(nonZeroBins >= 6);

        var shedCount = 0;
        drift.DrainAllToShedding((_, _, _) => shedCount++);
        Assert.True(shedCount > 0);
        Assert.Equal(0f, drift.PeakHeightDip);
    }

    [Fact]
    public void Simulation_AccumulatesSnowBrushesWithCursorAndMeltsToInactive()
    {
        var sim = new DesktopSnowSimulation(1280, 720, seed: 20261212);
        var taskbarSpec = new SnowSurfaceSpec("taskbar", SnowSurfaceKind.Taskbar, 0, 1280, 680, 22.0f);
        var windowSpec = new SnowSurfaceSpec("hwnd:A:0", SnowSurfaceKind.WindowTopEdge, 200, 900, 300, 12.0f);
        var petSpec = new SnowSurfaceSpec("pet:local", SnowSurfaceKind.PetHead, 1020, 1140, 520, 10.0f, ArchDip: 8.0);
        sim.SyncSurfaces([taskbarSpec, windowSpec, petSpec]);

        sim.StartSnowing();
        Assert.Equal(DesktopSnowPhase.Snowing, sim.Phase);
        // 시작 직후 화면 내부에 갑자기 눈송이가 생성되지 않고, 프레임 진행 시 화면 상단 밖(Y < 0)에서부터 내려와야 한다.
        Assert.Equal(0, sim.ActiveFlakeCount);
        sim.Advance(0.016);
        Assert.True(sim.ActiveFlakeCount > 0);
        foreach (var flake in sim.Flakes)
        {
            if (flake.Active)
            {
                Assert.True(flake.Y < 4.0);
            }
        }

        // 충분한 시간 동안 눈이 내려 세 표면에 적설되는지 검증
        for (var step = 0; step < 600; step++)
        {
            sim.Advance(0.05);
        }

        Assert.True(sim.ActiveFlakeCount > 0);
        Assert.True(sim.MaxAccumulatedHeightDip > 1.0f);
        Assert.Contains(sim.Surfaces, s => s.Kind == SnowSurfaceKind.Taskbar && s.PeakHeightDip > 0.5f);
        Assert.Contains(sim.Surfaces, s => s.Kind == SnowSurfaceKind.WindowTopEdge && s.PeakHeightDip > 0.5f);

        // 창이 크게 이동하면 기존 눈이 흩날림 입자로 떨어짐
        var movedWindowSpec = windowSpec with { TopDip = 380 };
        sim.SyncSurfaces([taskbarSpec, movedWindowSpec, petSpec]);
        Assert.True(sim.ActiveSheddingCount > 0);

        // 복귀(Melting) 진입 후 마우스 커서로 작업표시줄 쌓인 눈을 쓸면 흩날림 입자 발생 및 적설 감소
        sim.BeginMelting();
        Assert.Equal(DesktopSnowPhase.Melting, sim.Phase);

        var taskbarSurface = sim.Surfaces.Single(s => s.Kind == SnowSurfaceKind.Taskbar);
        var beforeBrushSum = SumHeights(taskbarSurface);
        sim.UpdatePointer(new Point(100, 675), 0.016);
        for (var x = 140; x <= 1180; x += 40)
        {
            sim.UpdatePointer(new Point(x, 675), 0.016);
        }

        Assert.True(SumHeights(taskbarSurface) < beforeBrushSum);
        Assert.True(sim.ActiveSheddingCount > 0);

        // 마우스를 멈춘 채로도 서서히 녹아 결국 Inactive 및 HasVisualWork == false에 도달
        for (var step = 0; step < 500 && sim.HasVisualWork; step++)
        {
            sim.Advance(0.05);
        }

        Assert.Equal(DesktopSnowPhase.Inactive, sim.Phase);
        Assert.False(sim.HasVisualWork);
        Assert.Equal(0, sim.ActiveFlakeCount);
        Assert.Equal(0, sim.ActiveSheddingCount);
        Assert.Equal(0f, sim.MaxAccumulatedHeightDip);
    }

    [Fact]
    public async Task ProfileAndSettingsVm_DefaultsIdleSnowEnabledAndPersistsToggle()
    {
        Directory.CreateDirectory(_tempDir);
        var store = new JsonAppDataStore(new StateMigrator(), _tempDir);

        // 1. 필드가 없는 구버전 JSON 로드 시 기본값 true 유지
        var legacyProfileJson = """
        {
          "schemaVersion": 2,
          "petId": "snow-legacy-pet",
          "petName": "눈모찌",
          "isOnboardingCompleted": true
        }
        """;
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "profile.json"), legacyProfileJson);
        var loaded = await store.LoadProfileAsync();
        Assert.True(loaded.IdleSnowEffectEnabled);

        // 2. SettingsPageViewModel <-> PetWindowViewModel 양방향 동기화 및 저장 확인
        await WpfTestHost.RunAsync(async () =>
        {
            await using var transport = new LanP2pTransport(udpDiscoveryPort: 0, udpMusicPort: 0, tcpControlPort: 0);
            await using var social = new SocialCoordinatorService(transport, store, new SoloProgressionService());
            await using var petVm = new PetWindowViewModel(store, social);
            petVm.ApplyProfile(loaded);

            bool? lastNotified = null;
            petVm.IdleSnowEffectEnabledChanged += (_, enabled) => lastNotified = enabled;

            using var settingsVm = new SettingsPageViewModel(petVm, store);
            settingsVm.Activate();
            Assert.True(settingsVm.IdleSnowEffectEnabled);

            await petVm.ApplyIdleSnowEffectAsync(false, persist: true);
            Assert.False(petVm.IdleSnowEffectEnabled);
            Assert.False(settingsVm.IdleSnowEffectEnabled);
            Assert.False(lastNotified);

            var reloaded = await store.LoadProfileAsync();
            Assert.False(reloaded.IdleSnowEffectEnabled);
            Assert.Equal(loaded.PetId, reloaded.PetId);
        });
    }

    [Fact]
    public void WindowScanner_DistinguishesStandardMaximizedFromBorderlessFullscreen()
    {
        var monitor = new Rect(0, 0, 1920, 1080);

        // 작업표시줄 자동 숨김 상태에서 일반 최대화(크게보기) 창이 모니터 끝까지 덮어도 전체화면으로 오판하지 않음
        var maximizedWithCaption = new ScannedWindowRect(1, new Rect(0, 0, 1920, 1080), IsStandardMaximized: true);
        Assert.False(DesktopWindowSurfaceScanner.IsFullscreenCoveringMonitor(maximizedWithCaption, monitor));

        // 제목표시줄 없는 보더리스 전체화면(F11, 전체화면 영상/게임)은 전체화면으로 정확히 판정
        var borderlessFullscreen = new ScannedWindowRect(2, new Rect(0, 0, 1920, 1080), IsStandardMaximized: false);
        Assert.True(DesktopWindowSurfaceScanner.IsFullscreenCoveringMonitor(borderlessFullscreen, monitor));

        // 일반 최대화 창(작업표시줄 제외 영역)도 전체화면 아님
        var workAreaWindow = new ScannedWindowRect(3, new Rect(0, 0, 1920, 1032), IsStandardMaximized: false);
        Assert.False(DesktopWindowSurfaceScanner.IsFullscreenCoveringMonitor(workAreaWindow, monitor));
    }

    private static float SumHeights(SnowDriftSurface surface)
    {
        var sum = 0f;
        foreach (var h in surface.Heights)
        {
            sum += h;
        }
        return sum;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }
}
