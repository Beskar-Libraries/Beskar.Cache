namespace Beskar.Cache.Benchmarks;

public sealed record BenchmarkSessionDto(
   int Id,
   string Tenant,
   decimal Balance,
   Guid Correlation,
   string[] Roles);
