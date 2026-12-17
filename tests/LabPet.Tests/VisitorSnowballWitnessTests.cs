using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using LabPet.Client.Audio;
using LabPet.Client.Interop;
using LabPet.Client.Network;
using LabPet.Client.Rendering;
using LabPet.Client.Social;
using LabPet.Client.Solo;
using LabPet.Client.Storage;
using LabPet.Client.ViewModels;
using LabPet.Client.Views;
using LabPet.Server;
using LabPet.Server.Options;
using LabPet.Server.Storage;
using LabPet.Shared.Models;
using LabPet.Shared.Protocol;
using LabPet.Shared.Transport;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LabPet.Tests;

[Collection("WpfUi")]
public sealed class VisitorSnowballWitnessTests
{
    private sealed class SilentAudioAnalyzer : IAudioAnalyzer
    {
        public void Start() { }
        public void Stop() { }
        public AudioFrameSnapshot GetCurrentSnapshot() => new(0f, 0f, 0f, false, false, false, "stub");
        public void Dispose() { }
    }

    private sealed class StubWitnessTransport : ISocialTransport
    {
        public string TransportName => "StubWitness";
        public bool IsRunning => true;
        public List<List<string>> WatchSyncCalls { get; } = [];
        public List<(string TargetPetId, Guid EventId)> NotifyWitnessCalls { get; } = [];
        public bool SendSnowballResult { get; set; } = true;
        public List<PeerSnapshot> Peers { get; } = [];

        public event EventHandler<IReadOnlyList<PeerSnapshot>>? PeersChanged { add { } remove { } }
        public event EventHandler<FriendRequestReceivedEventArgs>? FriendRequestReceived { add { } remove { } }
        public event EventHandler<FriendAcceptedEventArgs>? FriendAccepted { add { } remove { } }
        public event EventHandler<FriendRejectedEventArgs>? FriendRejected { add { } remove { } }
        public event EventHandler<BubbleMessageReceivedEventArgs>? BubbleMessageReceived { add { } remove { } }
        public event EventHandler<QuickReactionReceivedEventArgs>? QuickReactionReceived { add { } remove { } }
        public event EventHandler<PetInteractionReceivedEventArgs>? PetInteractionReceived { add { } remove { } }
        public event EventHandler<SnowballReceivedEventArgs>? SnowballReceived { add { } remove { } }
        public event EventHandler<SnowballWitnessReceivedEventArgs>? SnowballWitnessReceived;
        public event EventHandler<MusicFrameReceivedEventArgs>? MusicFrameReceived { add { } remove { } }
        public event EventHandler<MusicFollowStateChangedEventArgs>? MusicFollowStateChanged { add { } remove { } }
        public event EventHandler<GameEventReceivedEventArgs>? GameEventReceived { add { } remove { } }
        public event EventHandler<TransportErrorEventArgs>? TransportError { add { } remove { } }

        public void RaiseWitness(string senderPetId, string targetPetId, Guid eventId)
            => SnowballWitnessReceived?.Invoke(this, new SnowballWitnessReceivedEventArgs(senderPetId, targetPetId, eventId, DateTimeOffset.UtcNow));

        public Task StartAsync(PetProfile localProfile, IReadOnlyList<FriendEntry> friends, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UpdateLocalPresenceAsync(LocalPresenceState presence, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void UpdateKnownFriends(IReadOnlyList<FriendEntry> friends) { }
        public IReadOnlyList<PeerSnapshot> GetDiscoveredPeers() => Peers;
        public Task<bool> SendFriendRequestAsync(PeerSnapshot target, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<FriendOperationResult> SendFriendRequestDetailedAsync(PeerSnapshot target, CancellationToken cancellationToken = default) => Task.FromResult(new FriendOperationResult(false, default));
        public Task<bool> RespondFriendRequestAsync(string requestId, bool accept, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<FriendOperationResult> RespondFriendRequestDetailedAsync(string requestId, bool accept, CancellationToken cancellationToken = default) => Task.FromResult(new FriendOperationResult(false, default));
        public Task<bool> SendBubbleMessageAsync(FriendEntry friend, string message, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SendQuickReactionAsync(FriendEntry friend, string reactionId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SendPetInteractionAsync(FriendEntry friend, string interactionType, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SetMusicFollowAsync(FriendEntry hostFriend, bool enable, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SendGameEventAsync(FriendEntry friend, GameEventPayload payload, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public ValueTask PublishMusicFrameAsync(MusicFrameData frame, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public SnowballPeerStatus GetSnowballPeerStatus(string petId) => SnowballPeerStatus.Available;
        public Task<bool> SendSnowballAsync(FriendEntry friend, Guid eventId, CancellationToken cancellationToken = default) => Task.FromResult(SendSnowballResult);
        public Task<TransportSendResult> SendSnowballDetailedAsync(FriendEntry friend, Guid eventId, CancellationToken cancellationToken = default)
            => Task.FromResult(new TransportSendResult(SendSnowballResult));

        public Task UpdateSnowballWatchTargetsAsync(IReadOnlyCollection<string> visitorPetIds, CancellationToken cancellationToken = default)
        {
            WatchSyncCalls.Add([.. visitorPetIds]);
            return Task.CompletedTask;
        }

        public Task NotifySnowballWitnessAsync(FriendEntry targetFriend, Guid eventId, CancellationToken cancellationToken = default)
        {
            NotifyWitnessCalls.Add((targetFriend.PetId, eventId));
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void ProtocolAndBlindedWatchToken_PreserveBackwardCompatibilityAndIsolateSecrets()
    {
        // 기존 인사·눈덩이 와이어 포맷에 targetPetId가 노출되지 않아야 한다.
        var petJson = JsonSerializer.Serialize(new PetInteractionPayload(), ProtocolJson.PacketOptions);
        Assert.Equal("{\"interactionType\":\"pet\"}", petJson);

        var eventId = Guid.NewGuid().ToString("N");
        var targetId = Guid.NewGuid().ToString("D");
        var witness = new PetInteractionPayload
        {
            InteractionType = PetInteractionPayload.SnowballWitnessType,
            EventId = eventId,
            TargetPetId = targetId
        };
        var witnessJson = JsonSerializer.Serialize(witness, ProtocolJson.PacketOptions);
        var roundTrip = JsonSerializer.Deserialize<PetInteractionPayload>(witnessJson, ProtocolJson.PacketOptions)!;
        Assert.Equal(PetInteractionPayload.SnowballWitnessType, roundTrip.InteractionType);
        Assert.Equal(eventId, roundTrip.EventId);
        Assert.Equal(targetId, roundTrip.TargetPetId);

        Assert.False(PetInteractionPayload.SupportsSnowballWitness("0.3.28"));
        Assert.True(PetInteractionPayload.SupportsSnowballWitness("0.3.29"));
        Assert.True(PetInteractionPayload.SupportsSnowballWitness("0.4.0"));

        // 블라인드 HMAC 토큰: 동일 비밀키·대상(형식 무관) 일치, 타 키·타 대상 불일치
        var secretAB = PacketSigner.GeneratePairSecretBase64();
        var secretAD = PacketSigner.GeneratePairSecretBase64();
        var targetGuid = Guid.NewGuid();
        var otherGuid = Guid.NewGuid();

        var tokenD = PacketSigner.ComputeSnowballWatchToken(secretAB, targetGuid.ToString("D"));
        var tokenN = PacketSigner.ComputeSnowballWatchToken(secretAB, targetGuid.ToString("N").ToUpperInvariant());
        var tokenOtherTarget = PacketSigner.ComputeSnowballWatchToken(secretAB, otherGuid.ToString("D"));
        var tokenOtherSecret = PacketSigner.ComputeSnowballWatchToken(secretAD, targetGuid.ToString("D"));

        Assert.NotNull(tokenD);
        Assert.Equal(tokenD, tokenN);
        Assert.NotEqual(tokenD, tokenOtherTarget);
        Assert.NotEqual(tokenD, tokenOtherSecret);
        Assert.Null(PacketSigner.ComputeSnowballWatchToken("not-base64!!!", targetGuid.ToString("D")));
        Assert.Null(PacketSigner.ComputeSnowballWatchToken(secretAB, "not-a-guid"));
    }

    [Fact]
    public async Task LanP2p_ThreeNodes_DeliversWitnessOnlyWhenObserverWatchesBothFriends()
    {
        var profileA = new PetProfile { PetId = Guid.NewGuid().ToString("D"), OwnerName = "나A", PetName = "모찌A" };
        var profileB = new PetProfile { PetId = Guid.NewGuid().ToString("D"), OwnerName = "친구B", PetName = "리처드B" };
        var profileC = new PetProfile { PetId = Guid.NewGuid().ToString("D"), OwnerName = "친구C", PetName = "짱구C" };

        var secretAB = PacketSigner.GeneratePairSecretBase64();
        var secretAC = PacketSigner.GeneratePairSecretBase64();
        var secretBC = PacketSigner.GeneratePairSecretBase64();

        await using var lanA = new LanP2pTransport(0, 0, 0);
        await using var lanB = new LanP2pTransport(0, 0, 0);
        await using var lanC = new LanP2pTransport(0, 0, 0);

        await lanA.StartAsync(profileA, []);
        await lanB.StartAsync(profileB, []);
        await lanC.StartAsync(profileC, []);

        var friendAForB = MakeLanFriend(profileA, lanA.BoundTcpPort, secretAB);
        var friendAForC = MakeLanFriend(profileA, lanA.BoundTcpPort, secretAC);
        var friendBForA = MakeLanFriend(profileB, lanB.BoundTcpPort, secretAB);
        var friendBForC = MakeLanFriend(profileB, lanB.BoundTcpPort, secretBC);
        var friendCForA = MakeLanFriend(profileC, lanC.BoundTcpPort, secretAC);
        var friendCForB = MakeLanFriend(profileC, lanC.BoundTcpPort, secretBC);

        lanA.UpdateKnownFriends([friendBForA, friendCForA]);
        lanB.UpdateKnownFriends([friendAForB, friendCForB]);
        lanC.UpdateKnownFriends([friendAForC, friendBForC]);

        foreach (var (tr, prof) in new[] { (lanA, profileA), (lanB, profileB), (lanC, profileC) })
        {
            await tr.UpdateLocalPresenceAsync(new LocalPresenceState(
                prof.OwnerName, prof.PetName, prof.Appearance, 1, false, "0.3.29"));
        }

        // 세 노드가 서로 LAN 온라인으로 인식하도록 탐색 주입
        InjectLanPeer(lanA, profileB, lanB.BoundTcpPort, "0.3.29");
        InjectLanPeer(lanA, profileC, lanC.BoundTcpPort, "0.3.29");
        InjectLanPeer(lanB, profileA, lanA.BoundTcpPort, "0.3.29");
        InjectLanPeer(lanB, profileC, lanC.BoundTcpPort, "0.3.29");
        InjectLanPeer(lanC, profileA, lanA.BoundTcpPort, "0.3.29");
        InjectLanPeer(lanC, profileB, lanB.BoundTcpPort, "0.3.29");

        // 프레즌스 동기화 완료 대기
        await WaitUntilAsync(() =>
            lanA.GetSnowballPeerStatus(profileB.PetId) == SnowballPeerStatus.Available
            && lanB.GetSnowballPeerStatus(profileA.PetId) == SnowballPeerStatus.Available
            && lanB.GetSnowballPeerStatus(profileC.PetId) == SnowballPeerStatus.Available,
            TimeSpan.FromSeconds(5));

        var directReceivedByC = new TaskCompletionSource<SnowballReceivedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var witnessReceivedByA = new List<SnowballWitnessReceivedEventArgs>();
        var witnessSignal = new SemaphoreSlim(0);

        lanC.SnowballReceived += (_, e) => directReceivedByC.TrySetResult(e);
        lanA.SnowballWitnessReceived += (_, e) =>
        {
            lock (witnessReceivedByA) witnessReceivedByA.Add(e);
            witnessSignal.Release();
        };

        // 1) A가 B·C 둘 다 데려옴 -> B가 C에게 던지면 C 직접 수신 + A 관전 수신
        await lanA.UpdateSnowballWatchTargetsAsync([profileB.PetId, profileC.PetId]);

        var event1 = Guid.NewGuid();
        var send1 = await lanB.SendSnowballDetailedAsync(friendCForB, event1);
        Assert.True(send1.Succeeded);
        await lanB.NotifySnowballWitnessAsync(friendCForB, event1);

        var directEvent = await directReceivedByC.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(event1, directEvent.EventId);
        Assert.True(await witnessSignal.WaitAsync(TimeSpan.FromSeconds(5)));

        lock (witnessReceivedByA)
        {
            var wit = Assert.Single(witnessReceivedByA);
            Assert.Equal(profileB.PetId, wit.SenderPetId, ignoreCase: true);
            Assert.Equal(profileC.PetId, wit.TargetPetId, ignoreCase: true);
            Assert.Equal(event1, wit.EventId);
        }

        // 2) A가 C를 돌려보내 1명(B)만 남김 -> 관전 등록 해제 후 B가 C에게 던져도 A는 수신하지 않아야 함
        await lanA.UpdateSnowballWatchTargetsAsync([profileB.PetId]);
        var event2 = Guid.NewGuid();
        Assert.True((await lanB.SendSnowballDetailedAsync(friendCForB, event2)).Succeeded);
        await lanB.NotifySnowballWitnessAsync(friendCForB, event2);

        Assert.False(await witnessSignal.WaitAsync(TimeSpan.FromMilliseconds(400)));
        lock (witnessReceivedByA)
        {
            Assert.Single(witnessReceivedByA);
        }
    }

    [Fact]
    public async Task GcpServer_ThreeClients_FansOutWitnessOnlyToMutualWatchingObservers()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "LabPet_WitnessGcp_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        var serverPort = GetFreeTcpPort();
        var serverUrl = $"http://127.0.0.1:{serverPort}";
        WebApplication? server = null;

        try
        {
            var serverOpts = new ServerOptions
            {
                ListenUrl = serverUrl,
                ServerSecret = "unit-test-witness-secret-key-2026-secure-random-value!",
                RequireConfiguredSecret = true,
                DataDirectory = Path.Combine(tempRoot, "server")
            };
            server = LabPetServerHost.BuildApplication(serverOpts);
            await server.StartAsync();

            var profileA = new PetProfile { PetId = Guid.NewGuid().ToString("D"), OwnerName = "나A", PetName = "모찌A" };
            var profileB = new PetProfile { PetId = Guid.NewGuid().ToString("D"), OwnerName = "친구B", PetName = "리처드B" };
            var profileC = new PetProfile { PetId = Guid.NewGuid().ToString("D"), OwnerName = "친구C", PetName = "짱구C" };
            var profileD = new PetProfile { PetId = Guid.NewGuid().ToString("D"), OwnerName = "타인D", PetName = "우사기D" };

            // 서버에 상호 친구 관계 등록: A↔B, A↔C, B↔C, 그리고 D↔B (D와 C는 비친구!)
            var registry = server.Services.GetRequiredService<IdentityRegistryStore>();
            registry.ApproveFriendship(profileA.PetId, profileB.PetId);
            registry.ApproveFriendship(profileA.PetId, profileC.PetId);
            registry.ApproveFriendship(profileB.PetId, profileC.PetId);
            registry.ApproveFriendship(profileD.PetId, profileB.PetId);

            var secretAB = PacketSigner.GeneratePairSecretBase64();
            var secretAC = PacketSigner.GeneratePairSecretBase64();
            var secretBC = PacketSigner.GeneratePairSecretBase64();
            var secretDB = PacketSigner.GeneratePairSecretBase64();

            var connOpts = new ServerConnectionOptions { ServerUrl = serverUrl, Enabled = true };
            await using var gcpA = new GcpSignalRTransport(connOpts, new DeviceIdentityStore(Path.Combine(tempRoot, "idA")));
            await using var gcpB = new GcpSignalRTransport(connOpts, new DeviceIdentityStore(Path.Combine(tempRoot, "idB")));
            await using var gcpC = new GcpSignalRTransport(connOpts, new DeviceIdentityStore(Path.Combine(tempRoot, "idC")));
            await using var gcpD = new GcpSignalRTransport(connOpts, new DeviceIdentityStore(Path.Combine(tempRoot, "idD")));

            await gcpA.StartAsync(profileA, [MakeLanFriend(profileB, 0, secretAB), MakeLanFriend(profileC, 0, secretAC)]);
            await gcpB.StartAsync(profileB, [MakeLanFriend(profileA, 0, secretAB), MakeLanFriend(profileC, 0, secretBC), MakeLanFriend(profileD, 0, secretDB)]);
            await gcpC.StartAsync(profileC, [MakeLanFriend(profileA, 0, secretAC), MakeLanFriend(profileB, 0, secretBC)]);
            await gcpD.StartAsync(profileD, [MakeLanFriend(profileB, 0, secretDB)]);

            await WaitUntilAsync(() => gcpA.IsRemoteConnected && gcpB.IsRemoteConnected && gcpC.IsRemoteConnected && gcpD.IsRemoteConnected,
                TimeSpan.FromSeconds(10));

            var receivedA = new List<SnowballWitnessReceivedEventArgs>();
            var signalA = new SemaphoreSlim(0);
            var receivedD = 0;

            gcpA.SnowballWitnessReceived += (_, e) =>
            {
                lock (receivedA) receivedA.Add(e);
                signalA.Release();
            };
            gcpD.SnowballWitnessReceived += (_, _) => Interlocked.Increment(ref receivedD);

            // A는 [B, C] 구독, D도 [B, C] 구독 시도(그러나 D-C는 비친구이므로 서버가 차단해야 함)
            await gcpA.UpdateSnowballWatchTargetsAsync([profileB.PetId, profileC.PetId]);
            await gcpD.UpdateSnowballWatchTargetsAsync([profileB.PetId, profileC.PetId]);

            var event1 = Guid.NewGuid();
            await gcpB.NotifySnowballWitnessAsync(MakeLanFriend(profileC, 0, secretBC), event1);

            Assert.True(await signalA.WaitAsync(TimeSpan.FromSeconds(5)));
            lock (receivedA)
            {
                var wit = Assert.Single(receivedA);
                Assert.Equal(profileB.PetId, wit.SenderPetId, ignoreCase: true);
                Assert.Equal(profileC.PetId, wit.TargetPetId, ignoreCase: true);
                Assert.Equal(event1, wit.EventId);
            }

            // 동일 eventId 중복 호출은 서버에서 재전파되지 않아야 함
            await gcpB.NotifySnowballWitnessAsync(MakeLanFriend(profileC, 0, secretBC), event1);
            Assert.False(await signalA.WaitAsync(TimeSpan.FromMilliseconds(350)));
            Assert.Equal(0, Volatile.Read(ref receivedD));

            // A가 관전 해제([])하면 이후 눈덩이는 전달되지 않아야 함
            await gcpA.UpdateSnowballWatchTargetsAsync([]);
            await gcpB.NotifySnowballWitnessAsync(MakeLanFriend(profileC, 0, secretBC), Guid.NewGuid());
            Assert.False(await signalA.WaitAsync(TimeSpan.FromMilliseconds(350)));
        }
        finally
        {
            if (server is not null)
            {
                await server.StopAsync();
                await server.DisposeAsync();
            }

            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SnowballInteractionService_EnforcesToggleFocusAndFriendFilter_AndPersistsSetting()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "LabPet_WitnessSetting_" + Guid.NewGuid().ToString("N"));
        try
        {
            var transport = new StubWitnessTransport();
            var store = new JsonAppDataStore(new StateMigrator(), tempDir);
            var friendB = new FriendEntry { PetId = Guid.NewGuid().ToString("D"), OwnerName = "B", PetName = "B", PairSecretBase64 = PacketSigner.GeneratePairSecretBase64() };
            var friendC = new FriendEntry { PetId = Guid.NewGuid().ToString("D"), OwnerName = "C", PetName = "C", PairSecretBase64 = PacketSigner.GeneratePairSecretBase64() };
            var stranger = Guid.NewGuid().ToString("D");

            await store.SaveFriendsAsync(new FriendsStore { Friends = [friendB, friendC] });
            var profile = new PetProfile { PetName = "테스터" };
            Assert.True(profile.VisitorSnowballWitnessEnabled);
            await store.SaveProfileAsync(profile);

            await using var social = new SocialCoordinatorService(transport, store, new SoloProgressionService());
            await social.StartAsync(profile);

            await WpfTestHost.RunAsync(async () =>
            {
                using var service = new SnowballInteractionService(transport, social);
                var received = new List<SnowballWitnessReceivedEventArgs>();
                service.WitnessReceived += (_, e) => received.Add(e);

                // 1) 1:1 눈덩이 전송 성공 시 관전 알림도 자동 호출
                var sendId = Guid.NewGuid();
                var res = await service.SendDetailedAsync(friendC, sendId);
                Assert.True(res.Succeeded);
                Assert.Contains(transport.NotifyWitnessCalls, call => call.TargetPetId == friendC.PetId && call.EventId == sendId);

                // 2) 방문 펫 2명 등록 후 비활성화 토글 -> 즉시 빈 목록 동기화 & 관전 이벤트 Dispatcher 진입 전 차단
                await service.UpdateWatchTargetsAsync([friendB.PetId, friendC.PetId]);
                Assert.Equal(2, transport.WatchSyncCalls.Last().Count);

                service.SetWitnessEnabled(false);
                Assert.Empty(transport.WatchSyncCalls.Last());

                var beforeRejected = service.RejectedBeforeDispatcherCount;
                transport.RaiseWitness(friendB.PetId, friendC.PetId, Guid.NewGuid());
                await WpfTestHost.FlushAsync();
                Assert.Empty(received);
                Assert.True(service.RejectedBeforeDispatcherCount > beforeRejected);

                // 3) 다시 활성화 -> 캐시된 [B, C] 자동 재구독, 정상 이벤트 수신, 비친구·중복·동일ID 차단
                service.SetWitnessEnabled(true);
                Assert.Equal(2, transport.WatchSyncCalls.Last().Count);

                var validEvent = Guid.NewGuid();
                transport.RaiseWitness(friendB.PetId, friendC.PetId, validEvent);
                transport.RaiseWitness(friendB.PetId, friendC.PetId, validEvent); // 중복
                transport.RaiseWitness(friendB.PetId, stranger, Guid.NewGuid());  // 비친구 대상
                transport.RaiseWitness(friendB.PetId, friendB.PetId, Guid.NewGuid()); // 동일 ID
                await WpfTestHost.FlushAsync();

                var only = Assert.Single(received);
                Assert.Equal(validEvent, only.EventId);

                // 4) 설정 ViewModel ↔ PetWindowViewModel 양방향 연동 및 저장 확인
                var petVm = new PetWindowViewModel(store, social, service);
                petVm.ApplyProfile(profile);
                using var settingsVm = new SettingsPageViewModel(petVm, store);
                settingsVm.Activate();
                Assert.True(settingsVm.VisitorSnowballWitnessEnabled);

                await petVm.ApplyVisitorSnowballWitnessAsync(false, persist: true);
                Assert.False(settingsVm.VisitorSnowballWitnessEnabled);
                var reloaded = await store.LoadProfileAsync();
                Assert.NotNull(reloaded);
                Assert.False(reloaded!.VisitorSnowballWitnessEnabled);
            });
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
    public async Task VisitorToVisitor_3DScene_ThrowsHitsLaughs_HandlesCrossThrowAndMidFlightDismissal()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "LabPet_Witness3D_" + Guid.NewGuid().ToString("N"));
        try
        {
            var transport = new StubWitnessTransport();
            var store = new JsonAppDataStore(new StateMigrator(), tempDir);
            await using var social = new SocialCoordinatorService(transport, store, new SoloProgressionService());

            await WpfTestHost.RunAsync(async () =>
            {
                var factory = new ProceduralPetMeshFactory();
                var idB = Guid.NewGuid();
                var idC = Guid.NewGuid();
                var friendB = new FriendEntry { PetId = idB.ToString("D"), OwnerName = "B", PetName = "모찌B", CachedAppearance = new PetAppearance() };
                var friendC = new FriendEntry { PetId = idC.ToString("D"), OwnerName = "C", PetName = "모찌C", CachedAppearance = new PetAppearance() };

                var visitorB = new VisitorPetWindow(friendB, new PetAppearance(), factory, new SilentAudioAnalyzer(), social)
                {
                    Left = 140, Top = 180
                };
                var visitorC = new VisitorPetWindow(friendC, new PetAppearance(), factory, new SilentAudioAnalyzer(), social)
                {
                    Left = 460, Top = 180
                };
                using var overlay = new SnowballOverlayWindow();

                try
                {
                    visitorB.Show();
                    visitorC.Show();
                    await WpfTestHost.FlushAsync();

                    Assert.True(Win32WindowHelper.TryGetNearestMonitorBounds(visitorB, out var monitor));
                    Assert.True(overlay.TryShowWithinMonitor(monitor, monitor));
                    Assert.True(visitorB.TryGetSnowballTargetPhysical(out var posB));
                    Assert.True(visitorC.TryGetSnowballTargetPhysical(out var posC));

                    var visitors = new Dictionary<Guid, VisitorPetWindow>
                    {
                        [idB] = visitorB,
                        [idC] = visitorC
                    };

                    VisitorPetWindow? FindVisitor(Guid id) => visitors.GetValueOrDefault(id);
                    SnowballFlightPlacement? Place(Point pt, Rect? _)
                        => overlay.TryScreenPhysicalToSceneDip(pt, out var local) ? new(overlay.Scene, local) : null;

                    var hitsOnC = 0;
                    var hitsOnB = 0;
                    using var controller = new SnowballSceneController(overlay);
                    controller.AttachWitnessSupport(FindVisitor, Place, (senderId, targetId, eventId, hand, projectileKind, onDone) =>
                    {
                        var targetWin = FindVisitor(targetId);
                        if (targetWin is not { IsAvailableForMessages: true } || !targetWin.TryGetSnowballTargetPhysical(out var targetPt))
                        {
                            onDone();
                            return;
                        }

                        var launched = overlay.Flights.TryLaunchPhysical(
                            eventId,
                            hand,
                            targetPt,
                            duration: 0.6,
                            height: 80.0,
                            place: p => Place(p, null),
                            resolveTarget: () => FindVisitor(targetId) is { IsAvailableForMessages: true } v && v.TryGetSnowballTargetPhysical(out var p) ? p : null,
                            onImpact: () =>
                            {
                                if (targetId == idC) hitsOnC++;
                                else if (targetId == idB) hitsOnB++;
                                targetWin.TriggerProjectileHit(projectileKind);
                            },
                            escaped: _ => false,
                            escapeWhenLost: () => (new Point(monitor.Right + 50, targetPt.Y), 0.2),
                            endTravel: onDone,
                            senderId: senderId,
                            projectileKind: projectileKind);
                        if (!launched) onDone();
                    });

                    // 1) B → C 및 C → B 동시 교차 투척 검증
                    var evBC = Guid.NewGuid();
                    var evCB = Guid.NewGuid();
                    Assert.True(controller.TryReceiveWitness(idB, idC, evBC, id => new SnowballVisitorActor(overlay, visitorB, id, idC, FindVisitor, Place)));
                    Assert.True(controller.TryReceiveWitness(idC, idB, evCB, id => new SnowballVisitorActor(overlay, visitorC, id, idB, FindVisitor, Place)));
                    Assert.Equal(2, controller.ActorCount);

                    var localPetAnchor = new Point(monitor.Left + 100, monitor.Top + 100);
                    for (var i = 0; i < 160 && controller.HasWork; i++)
                    {
                        controller.Advance(0.02, localPetAnchor, _ => { });
                    }

                    Assert.Equal(1, hitsOnC);
                    Assert.Equal(1, hitsOnB);
                    Assert.False(controller.HasWork);
                    Assert.Equal(0, controller.ActorCount);

                    // 2) CancelWitnessThrows 즉시 정리 검증
                    var evCancel = Guid.NewGuid();
                    Assert.True(controller.TryReceiveWitness(idB, idC, evCancel, id => new SnowballVisitorActor(overlay, visitorB, id, idC, FindVisitor, Place)));
                    controller.Advance(0.60, localPetAnchor, _ => { }); // 발사 후 비행 중
                    Assert.True(controller.HasWork);
                    controller.CancelWitnessThrows();
                    Assert.False(controller.HasWork);
                    Assert.Equal(0, controller.ActorCount);

                    // 3) 비행 도중 수신자 C가 닫혀도 B가 WaitingForImpact에 고착되지 않고 정상 종료
                    var evEscape = Guid.NewGuid();
                    Assert.True(controller.TryReceiveWitness(idB, idC, evEscape, id => new SnowballVisitorActor(overlay, visitorB, id, idC, FindVisitor, Place)));
                    controller.Advance(0.60, localPetAnchor, _ => { }); // 발사 완료
                    visitors.Remove(idC);
                    visitorC.Close();
                    for (var i = 0; i < 140 && controller.HasWork; i++)
                    {
                        controller.Advance(0.02, localPetAnchor, _ => { });
                    }

                    Assert.False(controller.HasWork);
                    Assert.Equal(0, controller.ActorCount);
                }
                finally
                {
                    if (visitorB.IsLoaded) visitorB.Close();
                    if (visitorC.IsLoaded) visitorC.Close();
                }
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static FriendEntry MakeLanFriend(PetProfile profile, int tcpPort, string pairSecretBase64) => new()
    {
        PetId = profile.PetId,
        OwnerName = profile.OwnerName,
        PetName = profile.PetName,
        CachedAppearance = profile.Appearance.Clone(),
        LastKnownIp = IPAddress.Loopback.ToString(),
        LastKnownTcpPort = tcpPort,
        PairSecretBase64 = pairSecretBase64,
        Intimacy = 1
    };

    private static void InjectLanPeer(LanP2pTransport transport, PetProfile peerProfile, int tcpPort, string appVersion)
    {
        transport.HandleDiscoveryHello(new DiscoveryHelloPacket
        {
            ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
            AppVersion = appVersion,
            PetId = peerProfile.PetId,
            OwnerName = peerProfile.OwnerName,
            PetName = peerProfile.PetName,
            Appearance = peerProfile.Appearance.Clone(),
            Level = 1,
            TcpPort = tcpPort,
            TimestampUtc = DateTimeOffset.UtcNow
        }, IPAddress.Loopback.ToString(), CancellationToken.None);
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!predicate() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        Assert.True(predicate());
    }
}
