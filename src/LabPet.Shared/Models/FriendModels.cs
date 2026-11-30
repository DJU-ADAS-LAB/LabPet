using System.Text.Json.Serialization;
using LabPet.Shared.Protocol;

namespace LabPet.Shared.Models;

/// <summary>
/// %AppData%\LabPet\friends.json 에 저장되는 친구 목록 루트 문서.
/// </summary>
public sealed class FriendsStore
{
    public int SchemaVersion { get; set; } = ProtocolConstants.CurrentStorageSchemaVersion;
    public List<FriendEntry> Friends { get; set; } = [];
    public List<string> RemovedFriendPetIds { get; set; } = [];
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    [JsonIgnore] public int UnreadableProtectedKeys { get; set; }
}

/// <summary>
/// 페어링 완료된 친구 정보. IP가 변경되어도 영구 <see cref="PetId"/>를 키로 식별한다.
/// </summary>
public sealed class FriendEntry
{
    public string PetId { get; set; } = string.Empty;
    public string OwnerName { get; set; } = string.Empty;
    public string PetName { get; set; } = string.Empty;
    public string? LastKnownIp { get; set; }
    public int LastKnownTcpPort { get; set; } = ProtocolConstants.TcpControlPort;

    /// <summary>친구 전용 패킷 HMAC-SHA256 서명 검증에 사용하는 32바이트 공유 비밀키(Base64).</summary>
    public string PairSecretBase64 { get; set; } = string.Empty;

    /// <summary>선택적 최초 수락/키 변경 확인용 6자리 안전 코드(XXX-XXX).</summary>
    public string? PairKeyFingerprint { get; set; }

    /// <summary>오프라인 상태에서도 표시할 수 있도록 캐시된 3D 외형.</summary>
    public PetAppearance CachedAppearance { get; set; } = new();

    /// <summary>마지막으로 수신한 친구 레벨. null이면 아직 확인하지 못한 상태.</summary>
    public int? LastKnownLevel { get; set; }

    public const int MinIntimacy = 0;
    public const int MaxIntimacy = 9999;

    public int Intimacy { get; set; }
    public DateTimeOffset PairedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSeenAtUtc { get; set; }

    /// <summary>친밀도를 허용 범위(0~9999)로 보정한다.</summary>
    public static int NormalizeIntimacy(int intimacy)
        => Math.Clamp(intimacy, MinIntimacy, MaxIntimacy);

    // 전송과 저장에서 공유하는 항목의 갱신 및 복사는 같은 항목을 잠근 상태에서 수행한다.
    public FriendEntry Clone()
    {
        lock (this)
        {
            var copy = (FriendEntry)MemberwiseClone();
            copy.CachedAppearance = CachedAppearance?.Clone() ?? new PetAppearance();
            return copy;
        }
    }
}
