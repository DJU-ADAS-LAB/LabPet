using LabPet.Shared.Models;
using LabPet.Shared.Protocol;

namespace LabPet.Shared.Transport;

/// <summary>
/// 소셜 통신 계층 추상화.
/// UI와 ViewModel은 이 인터페이스만 의존하여 LAN P2P(<c>LanP2pTransport</c>)와
/// 향후 GCP SignalR(<c>GcpSignalRTransport</c>) 또는 <c>HybridTransportRouter</c>를 무중단 교체할 수 있다.
/// </summary>
public interface ISocialTransport : IAsyncDisposable
{
    /// <summary>전송 계층 식별 이름 (예: "LAN-P2P", "GCP-SignalR", "Hybrid").</summary>
    string TransportName { get; }

    /// <summary>전송 계층 실행 여부.</summary>
    bool IsRunning { get; }

    event EventHandler<IReadOnlyList<PeerSnapshot>>? PeersChanged;
    event EventHandler<FriendRequestReceivedEventArgs>? FriendRequestReceived;
    event EventHandler<FriendAcceptedEventArgs>? FriendAccepted;
    event EventHandler<FriendRejectedEventArgs>? FriendRejected;
    event EventHandler<BubbleMessageReceivedEventArgs>? BubbleMessageReceived;
    event EventHandler<QuickReactionReceivedEventArgs>? QuickReactionReceived;
    event EventHandler<PetInteractionReceivedEventArgs>? PetInteractionReceived;
    event EventHandler<SnowballReceivedEventArgs>? SnowballReceived { add { } remove { } }
    event EventHandler<SnowballWitnessReceivedEventArgs>? SnowballWitnessReceived { add { } remove { } }
    event EventHandler<MusicFrameReceivedEventArgs>? MusicFrameReceived;
    event EventHandler<MusicFollowStateChangedEventArgs>? MusicFollowStateChanged;
    event EventHandler<GameEventReceivedEventArgs>? GameEventReceived;
    event EventHandler<TransportErrorEventArgs>? TransportError;

    Task StartAsync(PetProfile localProfile, IReadOnlyList<FriendEntry> friends, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);

    /// <summary>로컬 펫 외형/레벨/음악 활성 상태를 전송 계층에 반영한다.</summary>
    Task UpdateLocalPresenceAsync(LocalPresenceState presence, CancellationToken cancellationToken = default);

    /// <summary>친구 목록 변경 시 전송 계층의 인증 캐시를 갱신한다.</summary>
    void UpdateKnownFriends(IReadOnlyList<FriendEntry> friends);

    /// <summary>친구 삭제를 원격/로컬 전송 계층에 반영해 서버 관계 및 구독을 즉시 해제한다.</summary>
    Task<bool> RemoveFriendAsync(string friendPetId, CancellationToken cancellationToken = default)
        => Task.FromResult(false);

    /// <summary>오프라인 상태에서 삭제된 친구 ID 대기 목록을 설정한다.</summary>
    void SetPendingRemovedFriends(IReadOnlyCollection<string> removedPetIds) { }

    /// <summary>현재 관측된 온라인 피어 목록 스냅샷을 반환한다.</summary>
    IReadOnlyList<PeerSnapshot> GetDiscoveredPeers();

    Task<bool> SendFriendRequestAsync(PeerSnapshot target, CancellationToken cancellationToken = default);

    Task<FriendOperationResult> SendFriendRequestDetailedAsync(
        PeerSnapshot target,
        CancellationToken cancellationToken = default);

    Task<bool> RespondFriendRequestAsync(
        string requestId,
        bool accept,
        CancellationToken cancellationToken = default);

    Task<FriendOperationResult> RespondFriendRequestDetailedAsync(
        string requestId,
        bool accept,
        CancellationToken cancellationToken = default);

    bool HasPendingOutgoingRequest(string peerPetId) => false;

    Task<bool> SendBubbleMessageAsync(FriendEntry friend, string message, CancellationToken cancellationToken = default);
    async Task<TransportSendResult> SendBubbleMessageDetailedAsync(FriendEntry friend, string message, CancellationToken cancellationToken = default)
        => new(await SendBubbleMessageAsync(friend, message, cancellationToken).ConfigureAwait(false));

    Task<bool> SendQuickReactionAsync(FriendEntry friend, string reactionId, CancellationToken cancellationToken = default);
    async Task<TransportSendResult> SendQuickReactionDetailedAsync(FriendEntry friend, string reactionId, CancellationToken cancellationToken = default)
        => new(await SendQuickReactionAsync(friend, reactionId, cancellationToken).ConfigureAwait(false));

    SnowballPeerStatus GetSnowballPeerStatus(string petId) => SnowballPeerStatus.Unsupported;
    SnowballPeerStatus GetProjectilePeerStatus(string petId, ThrowProjectileKind projectileKind)
        => projectileKind == ThrowProjectileKind.Snowball ? GetSnowballPeerStatus(petId) : SnowballPeerStatus.Unsupported;
    Task<bool> SendSnowballAsync(FriendEntry friend, Guid eventId, CancellationToken cancellationToken = default)
        => Task.FromResult(false);
    async Task<TransportSendResult> SendSnowballDetailedAsync(FriendEntry friend, Guid eventId, CancellationToken cancellationToken = default)
        => new(await SendSnowballAsync(friend, eventId, cancellationToken).ConfigureAwait(false));
    Task<TransportSendResult> SendProjectileDetailedAsync(
        FriendEntry friend,
        Guid eventId,
        ThrowProjectileKind projectileKind,
        CancellationToken cancellationToken = default)
        => projectileKind == ThrowProjectileKind.Snowball
            ? SendSnowballDetailedAsync(friend, eventId, cancellationToken)
            : Task.FromResult(TransportSendResult.Fail());

    /// <summary>현재 바탕화면에 데려온 방문 펫 목록을 전송 계층에 동기화한다(2명 미만이면 관전 해제).</summary>
    Task UpdateSnowballWatchTargetsAsync(IReadOnlyCollection<string> visitorPetIds, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <summary>1:1 투척 전송 성공 후 관전 중인 공통 친구들에게 경량 관전 알림을 전파한다.</summary>
    Task NotifySnowballWitnessAsync(FriendEntry targetFriend, Guid eventId, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
    Task NotifySnowballWitnessAsync(
        FriendEntry targetFriend,
        Guid eventId,
        ThrowProjectileKind projectileKind,
        CancellationToken cancellationToken = default)
        => NotifySnowballWitnessAsync(targetFriend, eventId, cancellationToken);

    Task<bool> SendPetInteractionAsync(FriendEntry friend, string interactionType, CancellationToken cancellationToken = default);
    async Task<TransportSendResult> SendPetInteractionDetailedAsync(FriendEntry friend, string interactionType, CancellationToken cancellationToken = default)
        => new(await SendPetInteractionAsync(friend, interactionType, cancellationToken).ConfigureAwait(false));

    Task<bool> SetMusicFollowAsync(FriendEntry hostFriend, bool enable, CancellationToken cancellationToken = default);
    async Task<TransportSendResult> SetMusicFollowDetailedAsync(FriendEntry hostFriend, bool enable, CancellationToken cancellationToken = default)
        => new(await SetMusicFollowAsync(hostFriend, enable, cancellationToken).ConfigureAwait(false));

    Task<bool> SendGameEventAsync(FriendEntry friend, GameEventPayload payload, CancellationToken cancellationToken = default);
    async Task<TransportSendResult> SendGameEventDetailedAsync(FriendEntry friend, GameEventPayload payload, CancellationToken cancellationToken = default)
        => new(await SendGameEventAsync(friend, payload, cancellationToken).ConfigureAwait(false));

    /// <summary>현재 로컬 음악을 구독 중인 팔로워가 1명 이상 있는지 여부.</summary>
    bool HasMusicSubscribers => true;

    /// <summary>구독 중인 팔로워들에게만 30Hz 경량 오디오 프레임을 전송한다.</summary>
    ValueTask PublishMusicFrameAsync(MusicFrameData frame, CancellationToken cancellationToken = default);

    /// <summary>원격 GCP 서버 실시간 연결 여부(로컬 전용 전송 계층은 false).</summary>
    bool IsRemoteConnected => false;

    /// <summary>UI 상태 표시줄에 사용할 간결한 연결 요약.</summary>
    string ConnectionSummary => TransportName;
}

public sealed class FriendRequestReceivedEventArgs(
    string requestId,
    string requesterPetId,
    string requesterOwnerName,
    string requesterName,
    PetAppearance appearance,
    int level,
    string remoteIp,
    int remoteTcpPort,
    PeerTransportKind transportKind = PeerTransportKind.Lan,
    DateTimeOffset expiresAtUtc = default) : EventArgs
{
    public string RequestId { get; } = requestId;
    public string RequesterPetId { get; } = requesterPetId;
    public string RequesterOwnerName { get; } = requesterOwnerName;
    public string RequesterName { get; } = requesterName;
    public PetAppearance Appearance { get; } = appearance;
    public int Level { get; } = level;
    public string RemoteIp { get; } = remoteIp;
    public int RemoteTcpPort { get; } = remoteTcpPort;
    public PeerTransportKind TransportKind { get; } = transportKind;
    public DateTimeOffset ExpiresAtUtc { get; } = expiresAtUtc == default ? DateTimeOffset.UtcNow.AddMinutes(3) : expiresAtUtc;
}

public sealed class FriendAcceptedEventArgs(
    string accepterPetId,
    string accepterOwnerName,
    string accepterName,
    PetAppearance appearance,
    string pairSecretBase64,
    string remoteIp,
    int remoteTcpPort,
    string requestId = "",
    bool isLocalAccepter = false) : EventArgs
{
    public string AccepterPetId { get; } = accepterPetId;
    public string AccepterOwnerName { get; } = accepterOwnerName;
    public string AccepterName { get; } = accepterName;
    public PetAppearance Appearance { get; } = appearance;
    public string PairSecretBase64 { get; } = pairSecretBase64;
    public string RemoteIp { get; } = remoteIp;
    public int RemoteTcpPort { get; } = remoteTcpPort;
    public string RequestId { get; } = requestId;
    public bool IsLocalAccepter { get; } = isLocalAccepter;
}

public sealed class FriendRejectedEventArgs(string responderPetId, string? reason, string requestId = "") : EventArgs
{
    public string ResponderPetId { get; } = responderPetId;
    public string? Reason { get; } = reason;
    public string RequestId { get; } = requestId;
}

public sealed class BubbleMessageReceivedEventArgs(
    string senderPetId,
    string messageId,
    string text,
    DateTimeOffset timestampUtc) : EventArgs
{
    public string SenderPetId { get; } = senderPetId;
    public string MessageId { get; } = messageId;
    public string Text { get; } = text;
    public DateTimeOffset TimestampUtc { get; } = timestampUtc;
}

public sealed class QuickReactionReceivedEventArgs(string senderPetId, string reactionId) : EventArgs
{
    public string SenderPetId { get; } = senderPetId;
    public string ReactionId { get; } = reactionId;
}

public sealed class PetInteractionReceivedEventArgs(string senderPetId, string interactionType) : EventArgs
{
    public string SenderPetId { get; } = senderPetId;
    public string InteractionType { get; } = interactionType;
}

public enum SnowballPeerStatus { Offline, Unsupported, Available }

public sealed class SnowballReceivedEventArgs(
    string senderPetId,
    Guid eventId,
    DateTimeOffset timestampUtc,
    ThrowProjectileKind projectileKind = ThrowProjectileKind.Snowball) : EventArgs
{
    public string SenderPetId { get; } = senderPetId;
    public Guid EventId { get; } = eventId;
    public DateTimeOffset TimestampUtc { get; } = timestampUtc;
    public ThrowProjectileKind ProjectileKind { get; } = projectileKind;
}

public sealed class SnowballWitnessReceivedEventArgs(
    string senderPetId,
    string targetPetId,
    Guid eventId,
    DateTimeOffset timestampUtc,
    ThrowProjectileKind projectileKind = ThrowProjectileKind.Snowball) : EventArgs
{
    public string SenderPetId { get; } = senderPetId;
    public string TargetPetId { get; } = targetPetId;
    public Guid EventId { get; } = eventId;
    public DateTimeOffset TimestampUtc { get; } = timestampUtc;
    public ThrowProjectileKind ProjectileKind { get; } = projectileKind;
}

public sealed class MusicFrameReceivedEventArgs(string hostPetId, MusicFrameData frame) : EventArgs
{
    public string HostPetId { get; } = hostPetId;
    public MusicFrameData Frame { get; } = frame;
}

public sealed class MusicFollowStateChangedEventArgs(string peerPetId, bool isFollowing) : EventArgs
{
    public string PeerPetId { get; } = peerPetId;
    public bool IsFollowing { get; } = isFollowing;
}

public sealed class GameEventReceivedEventArgs(string senderPetId, GameEventPayload payload) : EventArgs
{
    public string SenderPetId { get; } = senderPetId;
    public GameEventPayload Payload { get; } = payload;
}

public sealed class TransportErrorEventArgs(
    string operation,
    string message,
    Exception? exception = null,
    string? errorCode = null,
    PeerTransportKind? route = null) : EventArgs
{
    public string Operation { get; } = operation;
    public string Message { get; } = message;
    public Exception? Exception { get; } = exception;
    public string? ErrorCode { get; } = errorCode;
    public PeerTransportKind? Route { get; } = route;
}
