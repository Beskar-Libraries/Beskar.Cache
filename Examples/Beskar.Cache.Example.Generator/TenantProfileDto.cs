namespace Beskar.Cache.Example.Generator;

public sealed record TenantProfileDto(
   long TenantId,
   string DisplayName,
   string PlanTier,
   DateOnly CreatedOn);
