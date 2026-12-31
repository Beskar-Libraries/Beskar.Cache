using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Example.Generator;

[CacheKey(
   "citadel:tenant:{TenantId}:session:{SessionId}",
   typeof(UserSessionRecord),
   HashTag = nameof(TenantId),
   SlidingSeconds = 900)]
public readonly partial record struct UserSessionKey(long TenantId, Guid SessionId);
