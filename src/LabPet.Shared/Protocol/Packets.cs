using LabPet.Shared.Models;

namespace LabPet.Shared.Protocol;

/// <summary>
/// LAN P2P 및 향후 원격 프로토콜의 공용 패킷 유형.
/// </summary>
public enum PacketType
{
    Hello = 0,
    FriendRequest = 1,
    FriendAccept = 2,
    FriendReject = 3,
    BubbleMessage = 4,
    QuickReaction = 5,
    PetInteraction = 6,
    MusicFollowOn = 7,
    MusicFollowOff = 8,
    Ack = 9,
    GameEvent = 10,
    PresenceSync = 11
}

/// <summary>
/// 모든 TCP 제어 패킷에 포함되는 공통 헤더.
/// </summary>
public sealed class PacketHeader
{
    public int ProtocolVersion { get; set; } = ProtocolConstants.CurrentProtocolVersion;
    public string AppVersion { get; set; } = "0.1.0";
    public PacketType PacketType { get; set; }
    public string SenderPetId { get; set; } = string.Empty;
    public string MessageId { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>친구 전용 패킷의 HMAC-SHA256 서명(Base64). 비친구 패킷(FriendRequest 등)은 null.</summary>
    public string? SignatureBase64 { get; set; }
}

/// <summary>
/// UDP 45678 주기적 브로드캐스트 탐색 패킷.
/// </summary>
public sealed class DiscoveryHelloPacket
{
    public int ProtocolVersion { get; set; } = ProtocolConstants.CurrentProtocolVersion;
    public string AppVersion { get; set; } = "0.1.0";
    public string PetId { get; set; } = string.Empty;
    public string OwnerName { get; set; } = string.Empty;
    public string PetName { get; set; } = string.Empty;
    public PetAppearance Appearance { get; set; } = new();
    public int Level { get; set; } = 1;
    public bool IsMusicActive { get; set; }
    public bool IsSleeping { get; set; }
    public bool IsFocusing { get; set; }
    public int TcpPort { get; set; } = ProtocolConstants.TcpControlPort;
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// UDP 45679 구독자 대상 30Hz 경량 오디오 프레임 유니캐스트 패킷.
/// </summary>
public sealed class MusicFramePacket
{
    public int ProtocolVersion { get; set; } = ProtocolConstants.CurrentProtocolVersion;
    public string SenderPetId { get; set; } = string.Empty;
    public uint Sequence { get; set; }
    public string SubscriptionId { get; set; } = string.Empty;
    public float Bass { get; set; }
    public float Mid { get; set; }
    public float Treble { get; set; }
    public bool IsBeat { get; set; }

    /// <summary>원격 GCP 중계 시 단일 구독자 대상 라우팅을 위한 선택적 수신자 PetId. HMAC 서명 입력에는 포함하지 않는다.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetPetId { get; set; }

    public string SignatureBase64 { get; set; } = string.Empty;
}

/// <summary>
/// TCP 45680 제어 패킷 봉투.
/// 친구 전용 패킷은 <see cref="IsEncrypted"/>가 true이며, <see cref="PayloadJson"/>에 AES-256-GCM 암호문(Base64)이 담긴다.
/// </summary>
public sealed class ControlPacketEnvelope
{
    public PacketHeader Header { get; set; } = new();
    public string PayloadJson { get; set; } = "{}";
    public bool IsEncrypted { get; set; }
    public string? NonceBase64 { get; set; }
    public string? AuthTagBase64 { get; set; }
}

public sealed class FriendRequestPayload
{
    public string RequestId { get; set; } = string.Empty;
    public string PublicKey { get; set; } = string.Empty;
    public string RequesterOwnerName { get; set; } = string.Empty;
    public string RequesterName { get; set; } = string.Empty;
    public PetAppearance Appearance { get; set; } = new();
    public int Level { get; set; } = 1;
    public int TcpPort { get; set; } = ProtocolConstants.TcpControlPort;
}

public sealed class FriendAcceptPayload
{
    public string RequestId { get; set; } = string.Empty;
    public string PublicKey { get; set; } = string.Empty;
    public string AccepterOwnerName { get; set; } = string.Empty;
    public string AccepterName { get; set; } = string.Empty;
    public PetAppearance Appearance { get; set; } = new();
    public int TcpPort { get; set; } = ProtocolConstants.TcpControlPort;
}

public sealed class FriendRejectPayload
{
    public string RequestId { get; set; } = string.Empty;
    public string? Reason { get; set; }
}

public sealed class BubbleMessagePayload
{
    public string Text { get; set; } = string.Empty;
}

public sealed class QuickReactionPayload
{
    public string ReactionId { get; set; } = string.Empty;
}

/// <summary>친구에게 던지는 투사체 종류.</summary>
public enum ThrowProjectileKind
{
    Snowball = 0,
    Egg = 1
}

public sealed class PetInteractionPayload
{
    public const string PetType = "pet";
    public const string SnowballType = "snowball";
    public const string EggType = "egg";
    public const string SnowballWitnessType = "snowball_witness";
    private static readonly Version FirstSnowballVersion = new(0, 3, 13);
    private static readonly Version FirstSnowballWitnessVersion = new(0, 3, 29);
    private static readonly Version FirstEggVersion = new(0, 3, 29);

    public static bool SupportsSnowball(string appVersion) =>
        Version.TryParse(appVersion, out var version) && version >= FirstSnowballVersion;

    public static bool SupportsEgg(string appVersion) =>
        Version.TryParse(appVersion, out var version) && version >= FirstEggVersion;

    public static bool SupportsProjectile(string appVersion, ThrowProjectileKind kind) => kind switch
    {
        ThrowProjectileKind.Snowball => SupportsSnowball(appVersion),
        ThrowProjectileKind.Egg => SupportsEgg(appVersion),
        _ => false
    };

    public static bool SupportsSnowballWitness(string appVersion) =>
        Version.TryParse(appVersion, out var version) && version >= FirstSnowballWitnessVersion;

    public static string ToInteractionType(ThrowProjectileKind kind) =>
        kind == ThrowProjectileKind.Egg ? EggType : SnowballType;

    public static bool TryParseProjectileKind(string? interactionType, out ThrowProjectileKind kind)
    {
        if (string.Equals(interactionType, SnowballType, StringComparison.Ordinal))
        {
            kind = ThrowProjectileKind.Snowball;
            return true;
        }

        if (string.Equals(interactionType, EggType, StringComparison.Ordinal))
        {
            kind = ThrowProjectileKind.Egg;
            return true;
        }

        kind = ThrowProjectileKind.Snowball;
        return false;
    }

    public static bool TryParseWitnessProjectileKind(string? projectileType, out ThrowProjectileKind kind)
    {
        if (string.IsNullOrEmpty(projectileType) || string.Equals(projectileType, SnowballType, StringComparison.Ordinal))
        {
            kind = ThrowProjectileKind.Snowball;
            return true;
        }

        if (string.Equals(projectileType, EggType, StringComparison.Ordinal))
        {
            kind = ThrowProjectileKind.Egg;
            return true;
        }

        kind = ThrowProjectileKind.Snowball;
        return false;
    }

    public string InteractionType { get; set; } = PetType;

    /// <summary>투척 이벤트의 논리 ID. 재전송 및 LAN/GCP 경로 전환 시 같은 값을 유지한다.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? EventId { get; set; }

    /// <summary>방문 펫 간 투척 관전 알림(<see cref="SnowballWitnessType"/>)의 실제 대상 PetId.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetPetId { get; set; }

    /// <summary>방문 펫 간 관전 알림의 투사체 종류("snowball" | "egg"). 생략 시 눈덩이로 해석한다.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ProjectileType { get; set; }
}

public sealed class MusicFollowPayload
{
    public int ListenerUdpPort { get; set; } = ProtocolConstants.UdpMusicFramePort;
    public string SubscriptionId { get; set; } = string.Empty;
}

public sealed class AckPayload
{
    public string AckMessageId { get; set; } = string.Empty;
    public bool Accepted { get; set; } = true;
    public string? ErrorCode { get; set; }
    public FriendPresencePayload? Presence { get; set; }
}

public sealed class FriendPresencePayload
{
    public string OwnerName { get; set; } = string.Empty;
    public string PetName { get; set; } = string.Empty;
    public PetAppearance Appearance { get; set; } = new();
    public int Level { get; set; }
    public bool IsMusicActive { get; set; }
    public bool IsSleeping { get; set; }
    public bool IsFocusing { get; set; }
    public int TcpPort { get; set; }
    public string AppVersion { get; set; } = string.Empty;

    /// <summary>
    /// LAN 방문 펫 간 눈덩이 관전 구독용 블라인드 HMAC 토큰 목록.
    /// null이면 기존 관전 등록을 유지하고, 빈 목록이면 등록을 해제한다.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? SnowballWatchTokens { get; set; }
}

/// <summary>
/// 친구 전용 LAN P2P 코인 게임(가위바위보, 타이핑 스프린트, 공동 사다리) 이벤트 페이로드.
/// </summary>
public sealed class GameEventPayload
{
    /// <summary>게임 종류: "rps", "typing", "ladder".</summary>
    public string GameType { get; set; } = string.Empty;

    /// <summary>게임 세션 고유 ID.</summary>
    public string SessionId { get; set; } = string.Empty;

    /// <summary>게임 초대 수명주기 또는 게임 진행 동작.</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>배팅/참가 코인.</summary>
    public int WagerCoins { get; set; }

    /// <summary>선택값(rock/paper/scissors), 타이핑 점수, 사다리 결과 요약 등 부가 데이터.</summary>
    public string Data { get; set; } = string.Empty;

    /// <summary>발신자가 정한 초대 만료 시각. 진행 패킷에는 포함하지 않는다.</summary>
    public DateTimeOffset? InviteExpiresAtUtc { get; set; }

    /// <summary>초대 거절·취소의 정형화된 이유.</summary>
    public string? InviteReason { get; set; }
}
