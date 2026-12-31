using System.Buffers;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Example.Generator;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;

Console.WriteLine("Beskar.Cache Source Generator Showcase ([CacheKey] + [CacheCodec])");
Console.WriteLine("==================================================================");
Console.WriteLine();

var tenantId = 42_007L;
var sessionId = Guid.Parse("7e1e7a2b-3c4d-4e5f-8a9b-0c1d2e3f4a5b");

var session = new UserSessionRecord(
   SessionId: sessionId,
   TenantId: tenantId,
   Email: "operator@citadel.beskar",
   Role: UserRole.Admin,
   IsMfaVerified: true,
   SeatNumber: 17,
   QuotaRemaining: 1_250.75m,
   ExpiresAt: new DateTimeOffset(2027, 6, 15, 12, 30, 0, TimeSpan.FromHours(2)),
   Location: new GeoLocation(52.5200, 13.4050, "eu-central-1"),
   Scopes: ["citadel:read", "citadel:write", "citadel:admin"]);

var profile = new TenantProfileDto(
   TenantId: tenantId,
   DisplayName: "Mandalore Foundry",
   PlanTier: "Enterprise",
   CreatedOn: new DateOnly(2026, 1, 15));

Console.WriteLine("1. [CacheCodec] Zero-Reflection Binary Codec vs NativeAOT JSON");
var binaryBuffer = new ArrayBufferWriter<byte>(256);
UserSessionRecord.CacheCodec.Encode(in session, binaryBuffer);
var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(session, GeneratorExampleJsonContext.Default.UserSessionRecord);

var decodedOk = UserSessionRecord.CacheCodec.TryDecode(binaryBuffer.WrittenSpan, out var roundTripped);
if (!decodedOk || roundTripped is null)
{
   throw new InvalidOperationException("Failed to decode UserSessionRecord from generated binary codec.");
}

var truncated = binaryBuffer.WrittenSpan[..^5];
var truncatedRejected = !UserSessionRecord.CacheCodec.TryDecode(truncated, out _);

var wrongVersion = binaryBuffer.WrittenSpan.ToArray();
wrongVersion[0] = 99;
var wrongVersionRejected = !UserSessionRecord.CacheCodec.TryDecode(wrongVersion, out _);

Console.WriteLine(string.Create(
   CultureInfo.InvariantCulture,
   $"   Binary payload size : {binaryBuffer.WrittenCount} bytes (vs {jsonBytes.Length} bytes JSON, {(1.0 - ((double)binaryBuffer.WrittenCount / jsonBytes.Length)) * 100.0:F1}% smaller)"));
Console.WriteLine(string.Create(
   CultureInfo.InvariantCulture,
   $"   Round-trip verified : Email={roundTripped.Email}, Role={roundTripped.Role}, Seat={roundTripped.SeatNumber}, Region={roundTripped.Location.Region}, Elevated={roundTripped.IsElevated}"));
Console.WriteLine(string.Create(
   CultureInfo.InvariantCulture,
   $"   Corruption guards   : TruncatedRejected={truncatedRejected}, VersionMismatchRejected={wrongVersionRejected}"));
Console.WriteLine();

Console.WriteLine("2. [CacheKey] Hash-Tag Co-Location & Zero-Allocation UTF-8 Formatting");
var sessionKey = new UserSessionKey(tenantId, sessionId);
var creditsKey = new TenantCreditsKey(tenantId);
var profileKey = new TenantProfileKey(tenantId);
var bannerKey = new GlobalBannerKey();

var sessionSlot = sessionKey.ComputeSlot();
var creditsSlot = creditsKey.ComputeSlot();
var profileSlot = profileKey.ComputeSlot();
var bannerSlot = bannerKey.ComputeSlot();

var utf8BytesWritten = MeasureUtf8KeyLength(sessionKey);

Console.WriteLine($"   SessionKey : {sessionKey.FormatKey()} (slot={sessionSlot}, utf8={utf8BytesWritten} B)");
Console.WriteLine($"   CreditsKey : {creditsKey.FormatKey()} (slot={creditsSlot})");
Console.WriteLine($"   ProfileKey : {profileKey.FormatKey()} (slot={profileSlot})");
Console.WriteLine($"   BannerKey  : {bannerKey.FormatKey()} (slot={bannerSlot})");
Console.WriteLine(string.Create(
   CultureInfo.InvariantCulture,
   $"   Co-located : {sessionSlot == creditsSlot && creditsSlot == profileSlot} (all tenant keys map to slot {sessionSlot})"));
Console.WriteLine();

Console.WriteLine("3. End-to-End Strongly-Typed TCP Round-Trip (Generated Extensions)");
using var engine = new ShardedCacheEngine(new CacheEngineOptions
{
   ShardCount = 8,
   MaxMemoryBytes = 32 * 1024 * 1024
});

await using var server = CacheServer.CreateTcp(
   new IPEndPoint(IPAddress.Loopback, 0),
   engine: engine,
   serverOptions: new CacheServerOptions());

var started = await server.StartAsync();
if (started.Failed)
{
   throw new InvalidOperationException($"Failed to start TCP server: {started.Error}");
}

await using var remoteClient = RemoteCacheClient.CreateTcp(
   server.LocalAddress,
   new RemoteCacheClientOptions
   {
      ConnectionPoolSize = 2
   });

var connected = await remoteClient.ConnectAsync();
if (connected.Failed)
{
   throw new InvalidOperationException($"Failed to connect TCP client: {connected.Error}");
}

ICacheClient client = remoteClient;

var setSession = await client.SetAsync(sessionKey, session);
if (setSession.Failed)
{
   throw new InvalidOperationException($"Set session failed: {setSession.Error}");
}

var getSession = await client.GetAsync(sessionKey);
if (getSession.Failed || !getSession.Success.Found)
{
   throw new InvalidOperationException("Expected UserSessionRecord hit over TCP.");
}

var directPayloadLength = ReadDirectEnginePayloadLength(engine, sessionKey);

var setCredits = await client.SetAsync(creditsKey, 250.00m);
var addCredits = await client.AddAsync(creditsKey, 49.95m);
var subCredits = await client.SubtractAsync(creditsKey, 12.50m);
if (setCredits.Failed || addCredits.Failed || subCredits.Failed)
{
   throw new InvalidOperationException("Inline decimal credit arithmetic failed.");
}

var setProfile = await client.SetAsync(profileKey, profile);
var getProfile = await client.GetAsync(profileKey);
if (setProfile.Failed || getProfile.Failed || !getProfile.Success.Found)
{
   throw new InvalidOperationException("Expected NativeAOT JSON TenantProfileDto hit.");
}

var setBanner = await client.SetAsync(bannerKey, "Maintenance window Sunday 02:00 UTC");
var existsBanner = await client.ExistsAsync(bannerKey);
var touchBanner = await client.TouchAsync(bannerKey, timeToLive: TimeSpan.FromMinutes(5));
var casDeleteBanner = await client.DeleteIfVersionAsync(bannerKey, setBanner.HasValue ? setBanner.Success.Version : 0);
if (setBanner.Failed || existsBanner.Failed || touchBanner.Failed || casDeleteBanner.Failed)
{
   throw new InvalidOperationException("Banner operations failed.");
}

Console.WriteLine(string.Create(
   CultureInfo.InvariantCulture,
   $"   [CacheCodec] Session   : {getSession.Success.Value.Email} | Scopes={getSession.Success.Value.Scopes.Length} | EngineDirectHit={directPayloadLength} B | Sliding={UserSessionKey.DefaultOptions.SlidingExpiration}"));
Console.WriteLine(string.Create(
   CultureInfo.InvariantCulture,
   $"   [Inline]     Credits   : 250.00 + 49.95 - 12.50 = {subCredits.Success.Value:F2} (version={subCredits.Success.Version})"));
Console.WriteLine(string.Create(
   CultureInfo.InvariantCulture,
   $"   [AOT JSON]   Profile   : {getProfile.Success.Value.DisplayName} ({getProfile.Success.Value.PlanTier}, created {getProfile.Success.Value.CreatedOn:yyyy-MM-dd})"));
Console.WriteLine(string.Create(
   CultureInfo.InvariantCulture,
   $"   [Static Key] Banner    : Exists={existsBanner.Success.Exists}, Touched={touchBanner.Success.Found}, CasDeleted={casDeleteBanner.Success.Deleted}"));
Console.WriteLine();
Console.WriteLine("All source-generated operations completed cleanly with zero reflection.");

static int MeasureUtf8KeyLength(UserSessionKey key)
{
   Span<byte> utf8Buffer = stackalloc byte[128];
   if (!key.TryFormatKeyUtf8(utf8Buffer, out var written))
   {
      throw new InvalidOperationException("Stack buffer too small for UTF-8 session key.");
   }

   return written;
}

static int ReadDirectEnginePayloadLength(ShardedCacheEngine engine, UserSessionKey key)
{
   Span<byte> utf8Buffer = stackalloc byte[128];
   if (!key.TryFormatKeyUtf8(utf8Buffer, out var written))
   {
      throw new InvalidOperationException("Stack buffer too small for UTF-8 session key.");
   }

   var directHit = engine.Get(utf8Buffer[..written]);
   if (directHit.Failed || !directHit.Success.Found)
   {
      throw new InvalidOperationException("Expected direct UTF-8 span engine hit.");
   }

   return directHit.Success.Value.Length;
}
