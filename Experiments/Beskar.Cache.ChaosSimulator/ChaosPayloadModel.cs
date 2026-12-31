namespace Beskar.Cache.ChaosSimulator;

internal sealed record ChaosPayloadModel(
   long Sequence,
   string Owner,
   decimal Amount,
   Guid Nonce,
   DateTimeOffset Stamp);
