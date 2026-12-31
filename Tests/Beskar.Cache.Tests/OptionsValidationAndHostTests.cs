using System.Net;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Host;
using Beskar.Cache.Server.Options;
using Beskar.Validation.Engine;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class OptionsValidationAndHostTests
{
   [Test]
   public async Task CacheEngineOptionsValidationAcceptsDefaultsAndRejectsInvalidBounds()
   {
      var valid = new CacheEngineOptions();
      await Assert.That(valid.IsValid()).IsTrue();
      valid.ValidateAndThrow();

      var invalidShards = new CacheEngineOptions { ShardCount = 0 };
      await Assert.That(invalidShards.TryValidate(out var shardFailure)).IsFalse();
      await Assert.That(shardFailure is not null && shardFailure.Errors.Count > 0).IsTrue();
      await Assert.That(() => invalidShards.ValidateAndThrow()).Throws<ArgumentException>();

      var invalidRatio = new CacheEngineOptions { EvictionTargetRatio = 0.5 };
      await Assert.That(invalidRatio.IsValid()).IsFalse();

      var invalidPolicy = new CacheEngineOptions { EvictionPolicy = (CacheEvictionPolicy)99 };
      await Assert.That(invalidPolicy.IsValid()).IsFalse();

      var negativeMem = new CacheEngineOptions { MaxMemoryBytes = -1 };
      await Assert.That(negativeMem.IsValid()).IsFalse();
   }

   [Test]
   public async Task TieredCacheOptionsValidationEnforcesPositiveLocalTtl()
   {
      var valid = new TieredCacheOptions();
      await Assert.That(valid.IsValid()).IsTrue();
      valid.ValidateAndThrow();

      var zeroTtl = new TieredCacheOptions { MaxLocalTimeToLive = TimeSpan.Zero };
      await Assert.That(zeroTtl.IsValid()).IsFalse();
      await Assert.That(() => zeroTtl.ValidateAndThrow()).Throws<ArgumentException>();
   }

   [Test]
   public async Task RemoteCacheClientOptionsValidationEnforcesBoundsAndRedactsSensitiveToken()
   {
      var valid = new RemoteCacheClientOptions();
      await Assert.That(valid.IsValid()).IsTrue();
      valid.ValidateAndThrow();

      var badPool = new RemoteCacheClientOptions { ConnectionPoolSize = 65 };
      await Assert.That(badPool.IsValid()).IsFalse();
      await Assert.That(() => badPool.ValidateAndThrow()).Throws<ArgumentException>();

      var hugeSecret = "TOP_SECRET_" + new string('x', 70_000);
      var badSecret = new RemoteCacheClientOptions { AuthToken = hugeSecret };
      await Assert.That(badSecret.TryValidate(out var secretFailure)).IsFalse();
      await Assert.That(secretFailure).IsNotNull();
      if (secretFailure is not null)
      {
         var summary = secretFailure.FormatSummary();
         await Assert.That(summary.Contains("TOP_SECRET_", StringComparison.Ordinal)).IsFalse();
      }
   }

   [Test]
   public async Task CacheServerOptionsValidationEnforcesBoundsAndRedactsSensitiveToken()
   {
      var valid = new CacheServerOptions();
      await Assert.That(valid.IsValid()).IsTrue();
      valid.ValidateAndThrow();

      var badConnections = new CacheServerOptions { MaxConnections = 0 };
      await Assert.That(badConnections.IsValid()).IsFalse();
      await Assert.That(() => badConnections.ValidateAndThrow()).Throws<ArgumentException>();

      var badFrame = new CacheServerOptions { MaxFrameBodyBytes = 512 };
      await Assert.That(badFrame.IsValid()).IsFalse();

      var hugeSecret = "SERVER_SECRET_" + new string('z', 70_000);
      var badSecret = new CacheServerOptions { AuthToken = hugeSecret };
      await Assert.That(badSecret.TryValidate(out var secretFailure)).IsFalse();
      await Assert.That(secretFailure).IsNotNull();
      if (secretFailure is not null)
      {
         var summary = secretFailure.FormatSummary();
         await Assert.That(summary.Contains("SERVER_SECRET_", StringComparison.Ordinal)).IsFalse();
      }
   }

   [Test]
   public async Task HostConfigurationDefaultsDisallowClearAndParsesCliFlags()
   {
      var defaults = CacheHostConfiguration.Parse([]);
      await Assert.That(defaults.BindAddress).IsEqualTo(IPAddress.Loopback);
      await Assert.That(defaults.Port).IsEqualTo(6380);
      await Assert.That(defaults.AllowClear).IsFalse();
      await Assert.That(defaults.EvictionPolicy).IsEqualTo(CacheEvictionPolicy.Sieve);
      await Assert.That(defaults.ShowHelp).IsFalse();

      var parsed = CacheHostConfiguration.Parse([
         "--host", "0.0.0.0",
         "--port", "7777",
         "--max-memory-mb", "512",
         "--max-scratch-mb", "32",
         "--handshake-timeout-ms", "2500",
         "--eviction-ratio", "0.85",
         "--shards", "32",
         "--max-connections", "1024",
         "--auth-token", "citadel-key",
         "--allow-clear",
         "--reject-on-full"
      ]);

      await Assert.That(parsed.BindAddress).IsEqualTo(IPAddress.Any);
      await Assert.That(parsed.Port).IsEqualTo(7777);
      await Assert.That(parsed.MaxMemoryMegabytes).IsEqualTo(512L);
      await Assert.That(parsed.MaxScratchMegabytes).IsEqualTo(32L);
      await Assert.That(parsed.HandshakeTimeoutMs).IsEqualTo(2500);
      await Assert.That(parsed.EvictionTargetRatio).IsEqualTo(0.85);
      await Assert.That(parsed.ShardCount).IsEqualTo(32);
      await Assert.That(parsed.MaxConnections).IsEqualTo(1024);
      await Assert.That(parsed.AuthToken).IsEqualTo("citadel-key");
      await Assert.That(parsed.AllowClear).IsTrue();
      await Assert.That(parsed.EvictionPolicy).IsEqualTo(CacheEvictionPolicy.RejectWrites);

      var help = CacheHostConfiguration.Parse(["--help"]);
      await Assert.That(help.ShowHelp).IsTrue();

      await Assert.That(() => CacheHostConfiguration.Parse(["--host", "not-an-ip"])).Throws<ArgumentException>();
   }
}
