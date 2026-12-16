using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using LabPet.Client.Audio;
using LabPet.Client.Interop;
using LabPet.Client.Network;
using LabPet.Client.Rendering;
using LabPet.Client.Social;
using LabPet.Client.Solo;
using LabPet.Client.Storage;
using LabPet.Client.Views;
using LabPet.Shared.Models;
using LabPet.Shared.Protocol;
using LabPet.Shared.Transport;
using Xunit;

namespace LabPet.Tests;

[Collection("WpfUi")]
public sealed class ResourceOptimizationTests
{
    private sealed class FakeActivityState : ISystemActivityStateProvider
    {
        public bool IsSessionLocked { get; set; }
        public bool IsSystemSuspended { get; set; }
        public TimeSpan MaxActiveIdleThreshold => TimeSpan.FromMinutes(5);
        public bool IsUserActiveForUptime(out TimeSpan idleDuration)
        {
            idleDuration = TimeSpan.Zero;
            return !IsSessionLocked && !IsSystemSuspended;
        }
    }

    private sealed class StubRenderParticipant : IPetRenderParticipant
    {
        public PetRenderTier RequestedTier { get; set; } = PetRenderTier.Idle;
        public int PrepareCount { get; private set; }
        public int RenderCount { get; private set; }
        public double LastRenderDt { get; private set; }
        public List<bool> PauseTransitions { get; } = [];

        public PetRenderTier PrepareRenderTick(double nowSeconds, bool isRenderPaused)
        {
            PrepareCount++;
            return RequestedTier;
        }

        public void RenderFrame(double dtSeconds)
        {
            RenderCount++;
            LastRenderDt = dtSeconds;
        }

        public void OnRenderPauseChanged(bool isPaused)
        {
            PauseTransitions.Add(isPaused);
        }
    }

    private sealed class CountingMusicTransport : ISocialTransport
    {
        public string TransportName => "Stub";
        public bool IsRunning => true;
        public bool HasMusicSubscribers { get; set; }
        public int PublishMusicCallCount { get; private set; }

        public event EventHandler<IReadOnlyList<PeerSnapshot>>? PeersChanged { add { } remove { } }
        public event EventHandler<FriendRequestReceivedEventArgs>? FriendRequestReceived { add { } remove { } }
        public event EventHandler<FriendAcceptedEventArgs>? FriendAccepted { add { } remove { } }
        public event EventHandler<FriendRejectedEventArgs>? FriendRejected { add { } remove { } }
        public event EventHandler<BubbleMessageReceivedEventArgs>? BubbleMessageReceived { add { } remove { } }
        public event EventHandler<QuickReactionReceivedEventArgs>? QuickReactionReceived { add { } remove { } }
        public event EventHandler<PetInteractionReceivedEventArgs>? PetInteractionReceived { add { } remove { } }
        public event EventHandler<SnowballReceivedEventArgs>? SnowballReceived { add { } remove { } }
        public event EventHandler<MusicFrameReceivedEventArgs>? MusicFrameReceived { add { } remove { } }
        public event EventHandler<MusicFollowStateChangedEventArgs>? MusicFollowStateChanged { add { } remove { } }
        public event EventHandler<GameEventReceivedEventArgs>? GameEventReceived { add { } remove { } }
        public event EventHandler<TransportErrorEventArgs>? TransportError { add { } remove { } }

        public Task StartAsync(PetProfile localProfile, IReadOnlyList<FriendEntry> friends, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UpdateLocalPresenceAsync(LocalPresenceState presence, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void UpdateKnownFriends(IReadOnlyList<FriendEntry> friends) { }
        public IReadOnlyList<PeerSnapshot> GetDiscoveredPeers() => [];
        public Task<bool> SendFriendRequestAsync(PeerSnapshot target, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<FriendOperationResult> SendFriendRequestDetailedAsync(PeerSnapshot target, CancellationToken cancellationToken = default) => Task.FromResult(new FriendOperationResult(false, default));
        public Task<bool> RespondFriendRequestAsync(string requestId, bool accept, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<FriendOperationResult> RespondFriendRequestDetailedAsync(string requestId, bool accept, CancellationToken cancellationToken = default) => Task.FromResult(new FriendOperationResult(false, default));
        public Task<bool> SendBubbleMessageAsync(FriendEntry friend, string message, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SendQuickReactionAsync(FriendEntry friend, string reactionId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SendPetInteractionAsync(FriendEntry friend, string interactionType, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SetMusicFollowAsync(FriendEntry hostFriend, bool enable, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SendGameEventAsync(FriendEntry friend, GameEventPayload payload, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public ValueTask PublishMusicFrameAsync(MusicFrameData frame, CancellationToken cancellationToken = default)
        {
            PublishMusicCallCount++;
            return ValueTask.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PetRenderScheduler_EnforcesAdaptiveIntervals_MixedThrottling_AndGlobalPause()
    {
        await WpfTestHost.RunAsync(() =>
        {
            var activity = new FakeActivityState();
            var fullscreen = false;
            using var scheduler = new PetRenderScheduler(
                System.Windows.Threading.Dispatcher.CurrentDispatcher,
                activity,
                () => fullscreen);

            var local = new StubRenderParticipant { RequestedTier = PetRenderTier.Active };
            var sleepingVisitor = new StubRenderParticipant { RequestedTier = PetRenderTier.Sleeping };

            scheduler.Register(local);
            scheduler.Register(sleepingVisitor);

            // 첫 틱: 두 참여자 모두 최초 프레임 렌더, 활성 펫 기준으로 60fps(16ms) 주기 선택
            scheduler.StepAt(0.000);
            Assert.Equal(PetRenderTier.Active, scheduler.CurrentTier);
            Assert.Equal(PetRenderScheduler.ActiveInterval, scheduler.CurrentInterval);
            Assert.Equal(1, local.RenderCount);
            Assert.Equal(1, sleepingVisitor.RenderCount);

            // 60fps 간격으로 6틱(96ms) 진행: 활성 펫은 매 틱 렌더, 수면 방문 펫은 ~10fps(>=94ms)만 1회 추가 렌더
            for (var step = 1; step <= 6; step++)
            {
                scheduler.StepAt(step * 0.016);
            }

            Assert.Equal(7, local.RenderCount);
            Assert.Equal(2, sleepingVisitor.RenderCount);

            // 두 펫 모두 Idle로 전환 -> 15fps(66ms) 주기
            local.RequestedTier = PetRenderTier.Idle;
            sleepingVisitor.RequestedTier = PetRenderTier.Idle;
            scheduler.StepAt(0.200);
            Assert.Equal(PetRenderTier.Idle, scheduler.CurrentTier);
            Assert.Equal(PetRenderScheduler.IdleInterval, scheduler.CurrentInterval);

            // 두 펫 모두 Sleeping으로 전환 -> 10fps(100ms) 주기
            local.RequestedTier = PetRenderTier.Sleeping;
            sleepingVisitor.RequestedTier = PetRenderTier.Sleeping;
            scheduler.StepAt(0.350);
            Assert.Equal(PetRenderTier.Sleeping, scheduler.CurrentTier);
            Assert.Equal(PetRenderScheduler.SleepingInterval, scheduler.CurrentInterval);

            // 즉시 부스트 요청 시 Active(16ms)로 승격
            scheduler.RequestActiveBoost();
            Assert.Equal(PetRenderTier.Active, scheduler.CurrentTier);
            Assert.Equal(PetRenderScheduler.ActiveInterval, scheduler.CurrentInterval);

            // 세션 잠금 -> 전역 일시정지(1초 폴링), RenderFrame 호출 중단
            var localCountBeforeLock = local.RenderCount;
            var visitorCountBeforeLock = sleepingVisitor.RenderCount;
            activity.IsSessionLocked = true;
            scheduler.StepAt(0.500);
            scheduler.StepAt(1.500);

            Assert.True(scheduler.IsGloballyPaused);
            Assert.Equal(PetRenderTier.Paused, scheduler.CurrentTier);
            Assert.Equal(PetRenderScheduler.PausedProbeInterval, scheduler.CurrentInterval);
            Assert.Equal(localCountBeforeLock, local.RenderCount);
            Assert.Equal(visitorCountBeforeLock, sleepingVisitor.RenderCount);
            Assert.Equal([true], local.PauseTransitions);
            Assert.Equal([true], sleepingVisitor.PauseTransitions);

            // 일시정지 중에는 RequestActiveBoost가 주기를 되돌리지 않아야 함
            scheduler.RequestActiveBoost();
            Assert.Equal(PetRenderScheduler.PausedProbeInterval, scheduler.CurrentInterval);

            // 잠금 해제 + 독점 전체화면 감지 -> 계속 일시정지 유지 (1초 프로브 경과 시점)
            activity.IsSessionLocked = false;
            fullscreen = true;
            scheduler.StepAt(2.600);
            Assert.True(scheduler.IsGloballyPaused);
            Assert.Equal(localCountBeforeLock, local.RenderCount);

            // 전체화면 해제 -> 재개 통지 및 거대 dt 스파이크 없이 즉시 재개 후 정상 프레임 진행
            fullscreen = false;
            local.RequestedTier = PetRenderTier.Active;
            scheduler.StepAt(3.700);
            Assert.False(scheduler.IsGloballyPaused);
            Assert.Equal([true, false], local.PauseTransitions);
            Assert.Equal(PetRenderScheduler.ActiveInterval, scheduler.CurrentInterval);
            Assert.Equal(0.0, local.LastRenderDt, precision: 6);
            scheduler.StepAt(3.716);
            Assert.Equal(localCountBeforeLock + 2, local.RenderCount);
            Assert.InRange(local.LastRenderDt, 0.010, 0.030);

            scheduler.Unregister(local);
            scheduler.Unregister(sleepingVisitor);
            Assert.False(scheduler.IsRunning);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task SleepZzzOverlay_LimitsFrameRateTo12Fps_AndHonorsPause()
    {
        await WpfTestHost.RunAsync(async () =>
        {
            var overlay = new SleepZzzOverlay();
            var compact = new SleepZzzOverlay(compact: true);
            Assert.Equal(SleepZzzOverlay.AnimationDesiredFrameRate, overlay.DesiredFrameRate);
            Assert.Equal(12, overlay.DesiredFrameRate);
            Assert.Equal(12, compact.DesiredFrameRate);

            var host = new Window
            {
                Width = 100,
                Height = 100,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                Content = overlay
            };

            try
            {
                host.Show();
                await WpfTestHost.FlushAsync();
                Assert.True(overlay.IsAnimating);

                overlay.SetPaused(true);
                Assert.False(overlay.IsAnimating);

                overlay.SetPaused(false);
                Assert.True(overlay.IsAnimating);
            }
            finally
            {
                host.Close();
            }
        });
    }

    private sealed class SilentAudioAnalyzer : IAudioAnalyzer
    {
        public void Start() { }
        public void Stop() { }
        public AudioFrameSnapshot GetCurrentSnapshot() => new(0f, 0f, 0f, false, false, false, "stub");
        public void Dispose() { }
    }

    [Fact]
    public async Task PetAndVisitorViewports_DoNotUseBitmapCache()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "LabPet_CacheCheck_" + Guid.NewGuid().ToString("N"));
        try
        {
            var transport = new CountingMusicTransport();
            var store = new JsonAppDataStore(new StateMigrator(), tempDir);
            await using var social = new SocialCoordinatorService(transport, store, new SoloProgressionService());

            await WpfTestHost.RunAsync(() =>
            {
                var appearance = new PetAppearance { SpeciesId = PetSpeciesIds.MochiSpirit };
                var visitor = new VisitorPetWindow(
                    new FriendEntry
                    {
                        PetId = "friend-cache-check",
                        OwnerName = "테스터",
                        PetName = "모찌",
                        CachedAppearance = appearance
                    },
                    appearance,
                    new BlenderAssetPetMeshFactory(new ProceduralPetMeshFactory()),
                    new SilentAudioAnalyzer(),
                    social);
                try
                {
                    var viewport = visitor.FindName("VisitorViewport") as Viewport3D;
                    Assert.NotNull(viewport);
                    Assert.Null(viewport!.CacheMode);
                }
                finally
                {
                    visitor.Close();
                }

                return Task.CompletedTask;
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        // PetWindow.xaml 마크업에도 Viewport3D BitmapCache가 남아 있지 않아야 한다.
        var petWindowXamlPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "LabPet.Client", "Views", "PetWindow.xaml"));
        if (File.Exists(petWindowXamlPath))
        {
            var xaml = File.ReadAllText(petWindowXamlPath);
            Assert.DoesNotContain("BitmapCache", xaml, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(PetSpeciesIds.Joey)]
    [InlineData(PetSpeciesIds.Shinchan)]
    [InlineData(PetSpeciesIds.FluffyPuppy)]
    public async Task PetSkinInstance_RigidBonePromotion_MatchesExactSkinningAndSkipsUnchangedFrames(string speciesId)
    {
        await WpfTestHost.RunAsync(() =>
        {
            var factory = new BlenderAssetPetMeshFactory(new ProceduralPetMeshFactory());
            var rig = factory.BuildPetRig(new PetAppearance { SpeciesId = speciesId });
            var skin = Assert.IsType<PetSkinInstance>(rig.Skin);

            // 강체 본 승격 대상 표면이 실제로 1개 이상 식별되어야 한다.
            var rigidParts = skin.Asset.Surfaces.Where(kv => kv.Value.RigidBoneIndex >= 0).ToList();
            Assert.NotEmpty(rigidParts);

            // 비자명 자세(고개 회전 + 타이핑 + 걷기)로 갱신
            rig.HeadYaw.Angle = 14;
            rig.HeadPitch.Angle = -9;
            rig.HeadRoll.Angle = 5;
            skin.Update(rig, 0.08f, stride: 12f, typing: 0.6f, leftStrike: 0.4f, rightStrike: -0.3f, waveTime: 0.25f, step: 0.5f, clip: "walk");

            var models = GeometryModels(rig.RootModel).ToList();
            var rigidModelCount = 0;
            var movedRigidCount = 0;
            foreach (var (subMesh, surface) in rigidParts)
            {
                // 강체 파츠는 동결 rest Geometry를 그대로 유지하고 GPU MatrixTransform3D만 갱신해야 한다.
                var matchingModel = models.FirstOrDefault(m => ReferenceEquals(m.Geometry, subMesh.Geometry));
                Assert.NotNull(matchingModel);
                Assert.True(matchingModel!.Geometry.IsFrozen);
                var rigidTransform = Assert.IsType<MatrixTransform3D>(matchingModel.Transform);
                Assert.True(rigidTransform.Matrix.HasInverse);
                if (!rigidTransform.Matrix.IsIdentity)
                {
                    movedRigidCount++;
                }
                rigidModelCount++;

                // 변환된 정점 좌표가 유한하고 합리적인 모델 범위 내에 있는지 확인한다.
                var matrix = rigidTransform.Matrix;
                foreach (var pt in ((MeshGeometry3D)matchingModel.Geometry).Positions.Take(32))
                {
                    var transformed = matrix.Transform(pt);
                    Assert.True(double.IsFinite(transformed.X) && double.IsFinite(transformed.Y) && double.IsFinite(transformed.Z));
                    Assert.InRange(transformed.X, -5, 5);
                    Assert.InRange(transformed.Y, -5, 5);
                    Assert.InRange(transformed.Z, -5, 5);
                }
            }

            Assert.Equal(rigidParts.Count, rigidModelCount);
            if (speciesId == PetSpeciesIds.Joey)
            {
                Assert.True(movedRigidCount > 0);
            }

            // 동일 자세(dt=0, 입력 동일)를 다시 호출해도 정점·변환이 깨지거나 재할당되지 않아야 한다.
            var beforeTransforms = models.Select(m => m.Transform?.Value ?? Matrix3D.Identity).ToArray();
            var beforeGeometries = models.Select(m => m.Geometry).ToArray();
            skin.Update(rig, 0f, stride: 12f, typing: 0.6f, leftStrike: 0.4f, rightStrike: -0.3f, waveTime: 0.25f, step: 0.5f, clip: "walk");
            for (var i = 0; i < models.Count; i++)
            {
                Assert.Same(beforeGeometries[i], models[i].Geometry);
                Assert.Equal(beforeTransforms[i], models[i].Transform?.Value ?? Matrix3D.Identity);
            }

            return Task.CompletedTask;
        });
    }

    [Fact]
    public void AudioSpectrumProcessor_SkipsSilenceBlocks_AndStillDetectsActiveAudio()
    {
        var processor = new AudioSpectrumProcessor();
        var silent = new float[AudioSpectrumProcessor.FftLength];
        silent[12] = AudioSpectrumProcessor.SilencePeakThreshold * 0.25f;

        // 무음 블록은 0을 반환하고 이동 평균 히스토리를 정상 전진시켜야 한다.
        for (var i = 0; i < 12; i++)
        {
            var (bass, mid, treble, beat) = processor.AnalyzeBlock(silent, 48_000, i * 0.021);
            Assert.Equal(0f, bass);
            Assert.Equal(0f, mid);
            Assert.Equal(0f, treble);
            Assert.False(beat);
        }

        // 이어서 100Hz 강한 저음 사인파가 들어오면 정상적으로 저음 에너지와 비트를 검출해야 한다.
        var bassTone = new float[AudioSpectrumProcessor.FftLength];
        for (var i = 0; i < bassTone.Length; i++)
        {
            bassTone[i] = 0.6f * MathF.Sin(2f * MathF.PI * 100f * i / 48_000f);
        }

        var active = processor.AnalyzeBlock(bassTone, 48_000, 1.0);
        Assert.True(active.Bass > 0.3f);
        Assert.True(active.IsBeat);
    }

    [Fact]
    public async Task SocialCoordinator_SkipsMusicPublish_WhenNoSubscribers()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "LabPet_OptSub_" + Guid.NewGuid().ToString("N"));
        try
        {
            var transport = new CountingMusicTransport { HasMusicSubscribers = false };
            var store = new JsonAppDataStore(new StateMigrator(), tempDir);
            await using var coordinator = new SocialCoordinatorService(transport, store, new SoloProgressionService());

            Assert.False(coordinator.HasMusicSubscribers);
            await coordinator.PublishHostMusicFrameAsync(0.5f, 0.4f, 0.3f, isBeat: true);
            Assert.Equal(0, transport.PublishMusicCallCount);

            transport.HasMusicSubscribers = true;
            Assert.True(coordinator.HasMusicSubscribers);
            await coordinator.PublishHostMusicFrameAsync(0.5f, 0.4f, 0.3f, isBeat: true);
            Assert.Equal(1, transport.PublishMusicCallCount);

            // 집중 모드 중에는 구독자가 있더라도 음악 송출을 생략해야 한다.
            await coordinator.UpdateLocalPresenceAsync(new PetProfile(), isMusicActive: true, isSleeping: false, isFocusing: true);
            Assert.False(coordinator.HasMusicSubscribers);
            await coordinator.PublishHostMusicFrameAsync(0.5f, 0.4f, 0.3f, isBeat: false);
            Assert.Equal(1, transport.PublishMusicCallCount);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task TopmostGuardInterval_AndAuraGlowCacheBound_AndShippedCharacterAssets()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(1000), PetTopmostGuard.PollInterval);

        await WpfTestHost.RunAsync(() =>
        {
            for (var i = 0; i < PetAuraGlow.MaxCachedTextures + 12; i++)
            {
                var brush = PetAuraGlow.CreateBrush(Color.FromRgb((byte)(i * 5), (byte)(255 - i * 3), (byte)(i * 7)));
                Assert.NotNull(brush.ImageSource);
            }

            Assert.InRange(PetAuraGlow.CachedTextureCount, 1, PetAuraGlow.MaxCachedTextures);
            return Task.CompletedTask;
        });

        var modelsRoot = Path.Combine(AppContext.BaseDirectory, "Assets", "Models");
        var characterObjs = Directory.GetFiles(Path.Combine(modelsRoot, "Characters"), "model.obj", SearchOption.AllDirectories);
        Assert.Empty(characterObjs);

        // 액세서리와 이펙트 OBJ는 계속 유지되어야 한다.
        var accessoryObjs = Directory.GetFiles(Path.Combine(modelsRoot, "Accessories"), "*.obj", SearchOption.AllDirectories);
        var effectObjs = Directory.GetFiles(Path.Combine(modelsRoot, "Effects"), "*.obj", SearchOption.AllDirectories);
        Assert.NotEmpty(accessoryObjs);
        Assert.NotEmpty(effectObjs);
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private static IEnumerable<GeometryModel3D> GeometryModels(Model3D model)
    {
        if (model is GeometryModel3D geometry) yield return geometry;
        else if (model is Model3DGroup group)
            foreach (var child in group.Children.SelectMany(GeometryModels))
                yield return child;
    }
}
