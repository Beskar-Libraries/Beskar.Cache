namespace Beskar.Cache.ThroughputExperiment;

internal sealed record ThroughputPayloadModel(
   int Id,
   string Tenant,
   decimal Balance,
   Guid Correlation,
   DateTimeOffset UpdatedAt,
   string[] Flags);
