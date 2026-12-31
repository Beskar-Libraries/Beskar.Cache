using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Example.Generator;

[CacheCodec(Version = 1)]
public sealed partial record UserSessionRecord(
   Guid SessionId,
   long TenantId,
   string Email,
   UserRole Role,
   bool IsMfaVerified,
   int? SeatNumber,
   decimal QuotaRemaining,
   DateTimeOffset ExpiresAt,
   GeoLocation Location,
   string[] Scopes)
{
   [CacheIgnore]
   public bool IsElevated => Role == UserRole.Admin && IsMfaVerified;
}
