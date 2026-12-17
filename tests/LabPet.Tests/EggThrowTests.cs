using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LabPet.Client.Audio;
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

public sealed class EggThrowTests
{
    [Fact]
    public void EggProtocol_SerializesAndEnforcesMinVersion()
    {
        Assert.True(PetInteractionPayload.SupportsSnowball("0.3.28"));
        Assert.False(PetInteractionPayload.SupportsEgg("0.3.28"));
        Assert.True(PetInteractionPayload.SupportsEgg("0.3.29"));
        Assert.True(PetInteractionPayload.SupportsProjectile("0.3.28", ThrowProjectileKind.Snowball));
        Assert.False(PetInteractionPayload.SupportsProjectile("0.3.28", ThrowProjectileKind.Egg));
        Assert.True(PetInteractionPayload.SupportsProjectile("0.3.29", ThrowProjectileKind.Egg));

        Assert.True(PetInteractionPayload.TryParseProjectileKind("snowball", out var snowKind));
        Assert.Equal(ThrowProjectileKind.Snowball, snowKind);
        Assert.True(PetInteractionPayload.TryParseProjectileKind("egg", out var eggKind));
        Assert.Equal(ThrowProjectileKind.Egg, eggKind);
        Assert.False(PetInteractionPayload.TryParseProjectileKind("unknown", out _));

        Assert.True(PetInteractionPayload.TryParseWitnessProjectileKind(null, out var defaultWitness));
        Assert.Equal(ThrowProjectileKind.Snowball, defaultWitness);
        Assert.True(PetInteractionPayload.TryParseWitnessProjectileKind("egg", out var eggWitness));
        Assert.Equal(ThrowProjectileKind.Egg, eggWitness);
        Assert.False(PetInteractionPayload.TryParseWitnessProjectileKind("invalid", out _));

        var eventId = Guid.NewGuid().ToString("N");
        var payload = new PetInteractionPayload
        {
            InteractionType = PetInteractionPayload.EggType,
            EventId = eventId
        };
        var json = JsonSerializer.Serialize(payload, ProtocolJson.PacketOptions);
        var restored = JsonSerializer.Deserialize<PetInteractionPayload>(json, ProtocolJson.PacketOptions)!;
        Assert.Equal(PetInteractionPayload.EggType, restored.InteractionType);
        Assert.Equal(eventId, restored.EventId);
    }

    [Fact]
    public async Task SharedCooldown_SnowballAndEggShareOneSecondPerTarget()
    {
        await WpfTestHost.RunAsync(async () =>
        {
            var transport = new FakeProjectileTransport();
            using var service = new SnowballInteractionService(transport);

            var friendA = new FriendEntry { PetId = Guid.NewGuid().ToString("D"), PairSecretBase64 = "secret-a" };
            var friendB = new FriendEntry { PetId = Guid.NewGuid().ToString("D"), PairSecretBase64 = "secret-b" };
            transport.PeerVersions[friendA.PetId] = "0.3.29";
            transport.PeerVersions[friendB.PetId] = "0.3.29";

            var snowA = service.ForFriend(friendA, ThrowProjectileKind.Snowball);
            var eggA = service.ForFriend(friendA, ThrowProjectileKind.Egg);
            var eggB = service.ForFriend(friendB, ThrowProjectileKind.Egg);

            Assert.True(snowA.Command.CanExecute(null));
            Assert.True(eggA.Command.CanExecute(null));
            Assert.True(eggB.Command.CanExecute(null));

            // 1) 눈덩이를 던지면 같은 친구의 달걀도 즉시 1초 쿨다운 공유, 다른 친구는 독립 유지
            var eggUnlockedAfterSnow = WaitForCanExecuteAsync(eggA);
            await snowA.Command.ExecuteAsync(null);
            Assert.False(snowA.Command.CanExecute(null));
            Assert.False(eggA.Command.CanExecute(null));
            Assert.Equal("1초", snowA.Icon);
            Assert.Equal("1초", eggA.Icon);
            Assert.True(eggB.Command.CanExecute(null));
            Assert.False(await service.SendAsync(friendA, ThrowProjectileKind.Egg));
            Assert.Single(transport.Sent);
            Assert.Equal(ThrowProjectileKind.Snowball, transport.Sent[0].Kind);

            await eggUnlockedAfterSnow.WaitAsync(TimeSpan.FromSeconds(4));
            await WpfTestHost.FlushAsync();
            Assert.True(snowA.Command.CanExecute(null));
            Assert.True(eggA.Command.CanExecute(null));
            Assert.Equal("❄", snowA.Icon);
            Assert.Equal("🥚", eggA.Icon);

            // 2) 달걀을 던지면 같은 친구의 눈덩이도 즉시 1초 쿨다운 공유
            var snowUnlockedAfterEgg = WaitForCanExecuteAsync(snowA);
            await eggA.Command.ExecuteAsync(null);
            Assert.False(eggA.Command.CanExecute(null));
            Assert.False(snowA.Command.CanExecute(null));
            Assert.Equal("1초", eggA.Icon);
            Assert.Equal("1초", snowA.Icon);
            Assert.False(await service.SendAsync(friendA, ThrowProjectileKind.Snowball));
            Assert.Equal(2, transport.Sent.Count);
            Assert.Equal(ThrowProjectileKind.Egg, transport.Sent[1].Kind);
            Assert.Equal(ThrowProjectileKind.Egg, transport.WitnessSent.Last().Kind);

            await snowUnlockedAfterEgg.WaitAsync(TimeSpan.FromSeconds(4));
            await WpfTestHost.FlushAsync();
            Assert.True(snowA.Command.CanExecute(null));
            Assert.True(eggA.Command.CanExecute(null));
            Assert.Equal("❄", snowA.Icon);
            Assert.Equal("🥚", eggA.Icon);
        });
    }

    [Fact]
    public async Task LegacyPeerVersion_AllowsSnowballButDisablesEggWithUpdateTooltip()
    {
        await WpfTestHost.RunAsync(async () =>
        {
            var transport = new FakeProjectileTransport();
            using var service = new SnowballInteractionService(transport);

            var legacyFriend = new FriendEntry { PetId = Guid.NewGuid().ToString("D"), PairSecretBase64 = "secret-legacy" };
            transport.PeerVersions[legacyFriend.PetId] = "0.3.28";

            var snow = service.ForFriend(legacyFriend, ThrowProjectileKind.Snowball);
            var egg = service.ForFriend(legacyFriend, ThrowProjectileKind.Egg);

            Assert.True(snow.Command.CanExecute(null));
            Assert.False(egg.Command.CanExecute(null));
            Assert.Contains("업데이트", egg.Tooltip);

            transport.PeerVersions[legacyFriend.PetId] = "0.3.29";
            transport.RaisePeersChanged();
            await WpfTestHost.FlushAsync();

            Assert.True(snow.Command.CanExecute(null));
            Assert.True(egg.Command.CanExecute(null));
            Assert.Equal("달걀 던지기", egg.Tooltip);
        });
    }

    [Fact]
    public async Task LanP2pTransport_DeliversEggAndWitnessWithEggProjectileKind()
    {
        var profileA = CreateProfile("관전자A", "모찌A");
        var profileB = CreateProfile("발신자B", "냥이B");
        var profileC = CreateProfile("피격자C", "구름C");

        var secretAB = CreatePairSecret();
        var secretAC = CreatePairSecret();
        var secretBC = CreatePairSecret();

        await using var lanA = new LanP2pTransport(0, 0, 0);
        await using var lanB = new LanP2pTransport(0, 0, 0);
        await using var lanC = new LanP2pTransport(0, 0, 0);

        await lanA.StartAsync(profileA, []);
        await lanB.StartAsync(profileB, []);
        await lanC.StartAsync(profileC, []);

        var friendAForB = MakeFriend(profileA, secretAB, lanA.BoundTcpPort);
        var friendAForC = MakeFriend(profileA, secretAC, lanA.BoundTcpPort);
        var friendBForA = MakeFriend(profileB, secretAB, lanB.BoundTcpPort);
        var friendBForC = MakeFriend(profileB, secretBC, lanB.BoundTcpPort);
        var friendCForA = MakeFriend(profileC, secretAC, lanC.BoundTcpPort);
        var friendCForB = MakeFriend(profileC, secretBC, lanC.BoundTcpPort);

        lanA.UpdateKnownFriends([friendBForA, friendCForA]);
        lanB.UpdateKnownFriends([friendAForB, friendCForB]);
        lanC.UpdateKnownFriends([friendAForC, friendBForC]);

        foreach (var (tr, prof) in new[] { (lanA, profileA), (lanB, profileB), (lanC, profileC) })
        {
            await tr.UpdateLocalPresenceAsync(new LocalPresenceState(
                prof.OwnerName, prof.PetName, prof.Appearance, 1, false, "0.3.29"));
        }

        InjectLanPeer(lanA, profileB, lanB.BoundTcpPort, "0.3.29");
        InjectLanPeer(lanA, profileC, lanC.BoundTcpPort, "0.3.29");
        InjectLanPeer(lanB, profileA, lanA.BoundTcpPort, "0.3.29");
        InjectLanPeer(lanB, profileC, lanC.BoundTcpPort, "0.3.29");
        InjectLanPeer(lanC, profileA, lanA.BoundTcpPort, "0.3.29");
        InjectLanPeer(lanC, profileB, lanB.BoundTcpPort, "0.3.29");

        await WaitUntilAsync(() =>
            lanB.GetProjectilePeerStatus(profileC.PetId, ThrowProjectileKind.Egg) == SnowballPeerStatus.Available
            && lanA.GetProjectilePeerStatus(profileB.PetId, ThrowProjectileKind.Egg) == SnowballPeerStatus.Available);

        var directReceived = new TaskCompletionSource<SnowballReceivedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var witnessReceived = new TaskCompletionSource<SnowballWitnessReceivedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        lanC.SnowballReceived += (_, e) => directReceived.TrySetResult(e);
        lanA.SnowballWitnessReceived += (_, e) => witnessReceived.TrySetResult(e);

        await lanA.UpdateSnowballWatchTargetsAsync([profileB.PetId, profileC.PetId]);

        var eventId = Guid.NewGuid();
        var sendResult = await lanB.SendProjectileDetailedAsync(friendCForB, eventId, ThrowProjectileKind.Egg);
        Assert.True(sendResult.Succeeded);

        var received = await directReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(profileB.PetId, received.SenderPetId, ignoreCase: true);
        Assert.Equal(eventId, received.EventId);
        Assert.Equal(ThrowProjectileKind.Egg, received.ProjectileKind);

        await lanB.NotifySnowballWitnessAsync(friendCForB, eventId, ThrowProjectileKind.Egg);
        var witness = await witnessReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(profileB.PetId, witness.SenderPetId, ignoreCase: true);
        Assert.Equal(profileC.PetId, witness.TargetPetId, ignoreCase: true);
        Assert.Equal(eventId, witness.EventId);
        Assert.Equal(ThrowProjectileKind.Egg, witness.ProjectileKind);
    }

    [Fact]
    public async Task EggImpactVisual_AndFlight_RendersAndTracksMovingTarget()
    {
        await WpfTestHost.RunAsync(() =>
        {
            var impact = new EggImpactVisual();
            impact.Measure(new Size(impact.Width, impact.Height));
            impact.Arrange(new Rect(0, 0, impact.Width, impact.Height));
            impact.Advance(0.18);
            Assert.False(impact.IsComplete);

            var rtb = new RenderTargetBitmap((int)impact.Width, (int)impact.Height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(impact);
            var pixels = new byte[rtb.PixelWidth * rtb.PixelHeight * 4];
            rtb.CopyPixels(pixels, rtb.PixelWidth * 4, 0);
            var nonZeroAlpha = 0;
            for (var i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] > 20) nonZeroAlpha++;
            }
            Assert.True(nonZeroAlpha > 500, $"Expected visible egg splat pixels, got {nonZeroAlpha}");

            impact.Advance(EggImpactVisual.LifetimeSeconds);
            Assert.True(impact.IsComplete);

            // 비행 → 명중 → 대상 이동 추적 확인
            using var flight = new SnowballFlightVisual(
                new Point(20, 100), new Point(220, 140), 0.5, 60, projectileKind: ThrowProjectileKind.Egg);
            Assert.True(flight.IsFlying);
            Assert.False(flight.Advance(0.25));
            Assert.True(flight.Advance(0.30, impactTargetDip: new Point(220, 140)));
            Assert.False(flight.IsFlying);
            Assert.False(flight.IsComplete);

            var impactChild = Assert.IsType<EggImpactVisual>(Assert.Single(flight.Children));
            var initialLeft = Canvas.GetLeft(impactChild);
            var initialTop = Canvas.GetTop(impactChild);

            Assert.False(flight.Advance(0.15, impactTargetDip: new Point(265, 175)));
            Assert.Equal(initialLeft + 45, Canvas.GetLeft(impactChild), 2);
            Assert.Equal(initialTop + 35, Canvas.GetTop(impactChild), 2);

            flight.Advance(2.0, impactTargetDip: new Point(265, 175));
            Assert.True(flight.IsComplete);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task PetAnimationController_EggHit_AppliesStrongerSquashAndEyeFlinch()
    {
        await WpfTestHost.RunAsync(() =>
        {
            var factory = new ProceduralPetMeshFactory();
            var appearance = new PetAppearance();

            var snowRig = factory.BuildPetRig(appearance, PetRigEffects.None);
            var snowAnim = new PetAnimationController();
            snowAnim.AttachRig(snowRig, appearance.AccentColorHex);
            snowAnim.UpdateFrame(0.05, 0, 0);
            snowAnim.TriggerProjectileHit(ThrowProjectileKind.Snowball);
            snowAnim.UpdateFrame(0.08, 0, 0);

            var eggRig = factory.BuildPetRig(appearance, PetRigEffects.None);
            var eggAnim = new PetAnimationController();
            eggAnim.AttachRig(eggRig, appearance.AccentColorHex);
            eggAnim.UpdateFrame(0.05, 0, 0);
            eggAnim.TriggerProjectileHit(ThrowProjectileKind.Egg);
            eggAnim.UpdateFrame(0.08, 0, 0);

            Assert.Equal(ThrowProjectileKind.Egg, eggAnim.LastHitProjectileKind);
            Assert.True(eggRig.BodyScale.ScaleY < snowRig.BodyScale.ScaleY,
                $"Expected stronger egg squash ({eggRig.BodyScale.ScaleY:F4}) than snowball ({snowRig.BodyScale.ScaleY:F4})");
            if (eggRig.EyeBlinkScale is not null && snowRig.EyeBlinkScale is not null)
            {
                Assert.True(eggRig.EyeBlinkScale.ScaleY < 0.5,
                    $"Expected eye flinch on egg hit, got {eggRig.EyeBlinkScale.ScaleY:F3}");
                Assert.True(snowRig.EyeBlinkScale.ScaleY > 1.0,
                    $"Expected surprised eye widen on snowball hit, got {snowRig.EyeBlinkScale.ScaleY:F3}");
            }

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task VisitorPetWindow_LeftEggButton_MatchesRightSnowballHeightAcrossScales()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"labpet-egg-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new JsonAppDataStore(new StateMigrator(), tempDir);
            var transport = new FakeProjectileTransport();
            var friend = new FriendEntry
            {
                PetId = Guid.NewGuid().ToString("D"),
                OwnerName = "친구",
                PetName = "토리",
                PairSecretBase64 = CreatePairSecret(),
                CachedAppearance = new PetAppearance()
            };
            transport.PeerVersions[friend.PetId] = "0.3.29";

            await using var social = new SocialCoordinatorService(transport, store, new SoloProgressionService());

            await WpfTestHost.RunAsync(async () =>
            {
                using var snowballs = new SnowballInteractionService(transport, social);
                var factory = new ProceduralPetMeshFactory();

                var visitor = new VisitorPetWindow(
                    friend,
                    friend.CachedAppearance,
                    factory,
                    new NoopAudioAnalyzer(),
                    social,
                    snowballs: snowballs);
                try
                {
                    visitor.Left = -32000;
                    visitor.Top = -32000;
                    visitor.Show();
                    await WpfTestHost.FlushAsync();

                    var snowBtn = Assert.Single(Descendants<Button>(visitor), b => AutomationName(b) == "눈덩이 던지기");
                    var eggBtn = Assert.Single(Descendants<Button>(visitor), b => AutomationName(b) == "달걀 던지기");
                    var dismissBtn = Assert.IsType<Button>(visitor.FindName("DismissButton"));

                    foreach (var scale in new[] { 0.65, 1.0, 1.35 })
                    {
                        visitor.ApplyDisplaySettings(scale, 1.0);
                        visitor.UpdateLayout();
                        await WpfTestHost.FlushAsync();

                        var snowPt = snowBtn.TranslatePoint(new Point(), visitor);
                        var eggPt = eggBtn.TranslatePoint(new Point(), visitor);

                        Assert.Equal(dismissBtn.Width, eggBtn.Width);
                        Assert.Equal(dismissBtn.Height, eggBtn.Height);
                        Assert.True(eggPt.X + eggBtn.Width < snowPt.X,
                            $"Scale {scale}: egg right ({eggPt.X + eggBtn.Width:F2}) should be left of snowball ({snowPt.X:F2})");
                        Assert.InRange(Math.Abs(eggPt.Y - snowPt.Y), 0, 0.01);
                    }
                }
                finally
                {
                    visitor.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private static Task WaitForCanExecuteAsync(SnowballAction action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? sender, EventArgs e)
        {
            if (action.Command.CanExecute(null))
            {
                action.Command.CanExecuteChanged -= Handler;
                tcs.TrySetResult();
            }
        }
        action.Command.CanExecuteChanged += Handler;
        return tcs.Task;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null) yield break;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var sub in Descendants<T>(child)) yield return sub;
        }
    }

    private static string AutomationName(DependencyObject obj)
        => System.Windows.Automation.AutomationProperties.GetName(obj);

    private static PetProfile CreateProfile(string owner, string pet) => new()
    {
        PetId = Guid.NewGuid().ToString("D"),
        OwnerName = owner,
        PetName = pet,
        Appearance = new PetAppearance()
    };

    private static string CreatePairSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static FriendEntry MakeFriend(PetProfile p, string secret, int port) => new()
    {
        PetId = p.PetId,
        OwnerName = p.OwnerName,
        PetName = p.PetName,
        PairSecretBase64 = secret,
        LastKnownIp = IPAddress.Loopback.ToString(),
        LastKnownTcpPort = port,
        CachedAppearance = p.Appearance.Clone()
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

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!predicate())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Condition not met in time.");
            await Task.Delay(25);
        }
    }

    private sealed class FakeProjectileTransport : ISocialTransport
    {
        public Dictionary<string, string> PeerVersions { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string TargetPetId, Guid EventId, ThrowProjectileKind Kind)> Sent { get; } = [];
        public List<(string TargetPetId, Guid EventId, ThrowProjectileKind Kind)> WitnessSent { get; } = [];

        public string TransportName => "Fake";
        public bool IsRunning => true;

        public event EventHandler<IReadOnlyList<PeerSnapshot>>? PeersChanged;
        public event EventHandler<FriendRequestReceivedEventArgs>? FriendRequestReceived { add { } remove { } }
        public event EventHandler<FriendAcceptedEventArgs>? FriendAccepted { add { } remove { } }
        public event EventHandler<FriendRejectedEventArgs>? FriendRejected { add { } remove { } }
        public event EventHandler<BubbleMessageReceivedEventArgs>? BubbleMessageReceived { add { } remove { } }
        public event EventHandler<QuickReactionReceivedEventArgs>? QuickReactionReceived { add { } remove { } }
        public event EventHandler<PetInteractionReceivedEventArgs>? PetInteractionReceived { add { } remove { } }
        public event EventHandler<SnowballReceivedEventArgs>? SnowballReceived { add { } remove { } }
        public event EventHandler<SnowballWitnessReceivedEventArgs>? SnowballWitnessReceived { add { } remove { } }
        public event EventHandler<MusicFrameReceivedEventArgs>? MusicFrameReceived { add { } remove { } }
        public event EventHandler<MusicFollowStateChangedEventArgs>? MusicFollowStateChanged { add { } remove { } }
        public event EventHandler<GameEventReceivedEventArgs>? GameEventReceived { add { } remove { } }
        public event EventHandler<TransportErrorEventArgs>? TransportError { add { } remove { } }

        public void RaisePeersChanged() => PeersChanged?.Invoke(this, GetDiscoveredPeers());

        public Task StartAsync(PetProfile localProfile, IReadOnlyList<FriendEntry> friends, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UpdateLocalPresenceAsync(LocalPresenceState presence, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void UpdateKnownFriends(IReadOnlyList<FriendEntry> friends) { }
        public IReadOnlyList<PeerSnapshot> GetDiscoveredPeers() => PeerVersions.Select(kv => new PeerSnapshot
        {
            PetId = kv.Key,
            OwnerName = "친구",
            PetName = "펫",
            AppVersion = kv.Value,
            ProtocolVersion = ProtocolConstants.CurrentProtocolVersion
        }).ToArray();

        public SnowballPeerStatus GetSnowballPeerStatus(string petId)
            => GetProjectilePeerStatus(petId, ThrowProjectileKind.Snowball);

        public SnowballPeerStatus GetProjectilePeerStatus(string petId, ThrowProjectileKind projectileKind)
        {
            if (!PeerVersions.TryGetValue(petId, out var version)) return SnowballPeerStatus.Offline;
            return PetInteractionPayload.SupportsProjectile(version, projectileKind)
                ? SnowballPeerStatus.Available : SnowballPeerStatus.Unsupported;
        }

        public Task<bool> SendSnowballAsync(FriendEntry friend, Guid eventId, CancellationToken cancellationToken = default)
        {
            Sent.Add((friend.PetId, eventId, ThrowProjectileKind.Snowball));
            return Task.FromResult(true);
        }

        public Task<TransportSendResult> SendSnowballDetailedAsync(FriendEntry friend, Guid eventId, CancellationToken cancellationToken = default)
        {
            Sent.Add((friend.PetId, eventId, ThrowProjectileKind.Snowball));
            return Task.FromResult(new TransportSendResult(true));
        }

        public Task<TransportSendResult> SendProjectileDetailedAsync(FriendEntry friend, Guid eventId, ThrowProjectileKind projectileKind, CancellationToken cancellationToken = default)
        {
            Sent.Add((friend.PetId, eventId, projectileKind));
            return Task.FromResult(new TransportSendResult(true));
        }

        public Task NotifySnowballWitnessAsync(FriendEntry targetFriend, Guid eventId, CancellationToken cancellationToken = default)
        {
            WitnessSent.Add((targetFriend.PetId, eventId, ThrowProjectileKind.Snowball));
            return Task.CompletedTask;
        }

        public Task NotifySnowballWitnessAsync(FriendEntry targetFriend, Guid eventId, ThrowProjectileKind projectileKind, CancellationToken cancellationToken = default)
        {
            WitnessSent.Add((targetFriend.PetId, eventId, projectileKind));
            return Task.CompletedTask;
        }

        public Task<bool> SendFriendRequestAsync(PeerSnapshot target, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<FriendOperationResult> SendFriendRequestDetailedAsync(PeerSnapshot target, CancellationToken cancellationToken = default)
            => Task.FromResult(new FriendOperationResult(false, default));
        public Task<bool> RespondFriendRequestAsync(string requestId, bool accept, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<FriendOperationResult> RespondFriendRequestDetailedAsync(string requestId, bool accept, CancellationToken cancellationToken = default)
            => Task.FromResult(new FriendOperationResult(false, default));
        public Task<bool> SendBubbleMessageAsync(FriendEntry friend, string message, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SendQuickReactionAsync(FriendEntry friend, string reactionId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SendPetInteractionAsync(FriendEntry friend, string interactionType, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SetMusicFollowAsync(FriendEntry hostFriend, bool enable, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SendGameEventAsync(FriendEntry friend, GameEventPayload payload, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public ValueTask PublishMusicFrameAsync(MusicFrameData frame, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoopAudioAnalyzer : IAudioAnalyzer
    {
        public void Start() { }
        public void Stop() { }
        public AudioFrameSnapshot GetCurrentSnapshot() => default;
        public void Dispose() { }
    }
}
