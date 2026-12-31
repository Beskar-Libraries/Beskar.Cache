using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Server.Options;
using Beskar.Validation.Engine;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class OptionsValidationEdgeCasesTests
{
   [Test]
   [Arguments(-10, false)]
   [Arguments(0, false)]
   [Arguments(1, true)]
   [Arguments(16, true)]
   [Arguments(1024, true)]
   [Arguments(1025, false)]
   public async Task EngineOptionsShardCountValidationBoundary(int shardCount, bool expectedValid)
   {
      var opts = new CacheEngineOptions { ShardCount = shardCount };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(-1024L, false)]
   [Arguments(-1L, false)]
   [Arguments(0L, true)]
   [Arguments(1L, true)]
   [Arguments(1024L * 1024L, true)]
   public async Task EngineOptionsMaxMemoryBytesValidationBoundary(long maxMem, bool expectedValid)
   {
      var opts = new CacheEngineOptions { MaxMemoryBytes = maxMem };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(-1L, false)]
   [Arguments(0L, true)]
   [Arguments(1L, true)]
   [Arguments(1_000_000L, true)]
   public async Task EngineOptionsMaxEntriesValidationBoundary(long maxEntries, bool expectedValid)
   {
      var opts = new CacheEngineOptions { MaxEntries = maxEntries };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(-1, false)]
   [Arguments(0, false)]
   [Arguments(1, true)]
   [Arguments(65535, true)]
   [Arguments(65536, false)]
   public async Task EngineOptionsMaxKeyLengthValidationBoundary(int maxKeyLen, bool expectedValid)
   {
      var opts = new CacheEngineOptions { MaxKeyLengthBytes = maxKeyLen };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(-1, false)]
   [Arguments(0, false)]
   [Arguments(1, true)]
   [Arguments(16 * 1024 * 1024, true)]
   public async Task EngineOptionsMaxValueLengthValidationBoundary(int maxValLen, bool expectedValid)
   {
      var opts = new CacheEngineOptions { MaxValueLengthBytes = maxValLen };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(0.0, false)]
   [Arguments(0.49, false)]
   [Arguments(0.5, false)]
   [Arguments(0.5001, true)]
   [Arguments(0.75, true)]
   [Arguments(0.95, true)]
   [Arguments(1.0, true)]
   [Arguments(1.0001, false)]
   [Arguments(double.NaN, false)]
   [Arguments(double.PositiveInfinity, false)]
   [Arguments(double.NegativeInfinity, false)]
   public async Task EngineOptionsEvictionTargetRatioValidationBoundary(double ratio, bool expectedValid)
   {
      var opts = new CacheEngineOptions { EvictionTargetRatio = ratio };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(CacheEvictionPolicy.Sieve, true)]
   [Arguments(CacheEvictionPolicy.RejectWrites, true)]
   [Arguments((CacheEvictionPolicy)2, false)]
   [Arguments((CacheEvictionPolicy)255, false)]
   public async Task EngineOptionsEvictionPolicyValidationBoundary(CacheEvictionPolicy policy, bool expectedValid)
   {
      var opts = new CacheEngineOptions { EvictionPolicy = policy };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(-1000L, false)]
   [Arguments(-1L, false)]
   [Arguments(0L, true)]
   [Arguments(1L, true)]
   public async Task EngineOptionsExpirationScanIntervalValidationBoundary(long ticks, bool expectedValid)
   {
      var opts = new CacheEngineOptions { ExpirationScanInterval = TimeSpan.FromTicks(ticks) };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(-1, false)]
   [Arguments(0, false)]
   [Arguments(1, true)]
   [Arguments(64, true)]
   public async Task EngineOptionsSweepBudgetValidationBoundary(int budget, bool expectedValid)
   {
      var opts = new CacheEngineOptions { ExpirationSweepBudgetPerShard = budget };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   public async Task EngineOptionsNullTimeProviderFailsValidation()
   {
      var opts = new CacheEngineOptions { TimeProvider = null! };
      await Assert.That(opts.IsValid()).IsFalse();
      await Assert.That(() => opts.ValidateAndThrow()).Throws<ArgumentException>();
   }

   [Test]
   [Arguments(-1000L, false)]
   [Arguments(-1L, false)]
   [Arguments(0L, false)]
   [Arguments(1L, true)]
   [Arguments(30_000_0000L, true)]
   public async Task TieredOptionsMaxLocalTimeToLiveValidationBoundary(long ticks, bool expectedValid)
   {
      var opts = new TieredCacheOptions { MaxLocalTimeToLive = TimeSpan.FromTicks(ticks) };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   public async Task TieredOptionsNullTimeProviderFailsValidation()
   {
      var opts = new TieredCacheOptions { TimeProvider = null! };
      await Assert.That(opts.IsValid()).IsFalse();
      await Assert.That(() => opts.ValidateAndThrow()).Throws<ArgumentException>();
   }

   [Test]
   [Arguments(-1L, false)]
   [Arguments(0L, false)]
   [Arguments(1L, true)]
   public async Task RemoteClientOptionsConnectAndOperationTimeoutBoundaries(long ticks, bool expectedValid)
   {
      var connOpts = new RemoteCacheClientOptions { ConnectTimeout = TimeSpan.FromTicks(ticks) };
      await Assert.That(connOpts.IsValid()).IsEqualTo(expectedValid);

      var opOpts = new RemoteCacheClientOptions { OperationTimeout = TimeSpan.FromTicks(ticks) };
      await Assert.That(opOpts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(-1, false)]
   [Arguments(0, false)]
   [Arguments(1, true)]
   [Arguments(32, true)]
   [Arguments(64, true)]
   [Arguments(65, false)]
   public async Task RemoteClientOptionsConnectionPoolSizeBoundary(int poolSize, bool expectedValid)
   {
      var opts = new RemoteCacheClientOptions { ConnectionPoolSize = poolSize };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(0, false)]
   [Arguments(1, true)]
   [Arguments(64, true)]
   public async Task RemoteClientOptionsMaxWriteBatchAndMaxInFlightBoundaries(int value, bool expectedValid)
   {
      await Assert.That(new RemoteCacheClientOptions { MaxWriteBatchSize = value }.IsValid()).IsEqualTo(expectedValid);
      await Assert.That(new RemoteCacheClientOptions { MaxInFlightRequests = value }.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(0, false)]
   [Arguments(1023, false)]
   [Arguments(1024, true)]
   [Arguments(32 * 1024 * 1024, true)]
   public async Task RemoteClientOptionsMaxFrameBodyBytesBoundary(int bytes, bool expectedValid)
   {
      var opts = new RemoteCacheClientOptions { MaxFrameBodyBytes = bytes };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(0, false)]
   [Arguments(1, true)]
   [Arguments(65535, true)]
   [Arguments(65536, false)]
   public async Task RemoteClientOptionsMaxKeyLengthBoundary(int keyLen, bool expectedValid)
   {
      var opts = new RemoteCacheClientOptions { MaxKeyLengthBytes = keyLen };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   public async Task RemoteClientOptionsAuthTokenUtf8ByteLengthAndNullTimeProviderBoundaries()
   {
      await Assert.That(new RemoteCacheClientOptions { AuthToken = null }.IsValid()).IsTrue();
      await Assert.That(new RemoteCacheClientOptions { AuthToken = string.Empty }.IsValid()).IsTrue();
      await Assert.That(new RemoteCacheClientOptions { AuthToken = new string('a', 65535) }.IsValid()).IsTrue();
      await Assert.That(new RemoteCacheClientOptions { AuthToken = new string('a', 65536) }.IsValid()).IsFalse();
      await Assert.That(new RemoteCacheClientOptions { AuthToken = new string('ü', 32768) }.IsValid()).IsFalse();
      await Assert.That(new RemoteCacheClientOptions { TimeProvider = null! }.IsValid()).IsFalse();
   }

   [Test]
   [Arguments(-1, false)]
   [Arguments(0, false)]
   [Arguments(1, true)]
   [Arguments(4096, true)]
   public async Task ServerOptionsMaxConnectionsBoundary(int maxConn, bool expectedValid)
   {
      var opts = new CacheServerOptions { MaxConnections = maxConn };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(512, false)]
   [Arguments(1023, false)]
   [Arguments(1024, true)]
   [Arguments(32 * 1024 * 1024, true)]
   public async Task ServerOptionsMaxFrameBodyBytesBoundary(int frameBytes, bool expectedValid)
   {
      var opts = new CacheServerOptions { MaxFrameBodyBytes = frameBytes };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(-1L, false)]
   [Arguments(0L, true)]
   [Arguments(1L, true)]
   [Arguments(64L * 1024L * 1024L, true)]
   public async Task ServerOptionsMaxInFlightScratchBytesBoundary(long scratchBytes, bool expectedValid)
   {
      var opts = new CacheServerOptions { MaxInFlightScratchBytes = scratchBytes };
      await Assert.That(opts.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   [Arguments(-1L, false)]
   [Arguments(0L, true)]
   [Arguments(1L, true)]
   public async Task ServerOptionsHandshakeAndShutdownDrainTimeoutsBoundary(long ticks, bool expectedValid)
   {
      await Assert.That(new CacheServerOptions { HandshakeTimeout = TimeSpan.FromTicks(ticks) }.IsValid()).IsEqualTo(expectedValid);
      await Assert.That(new CacheServerOptions { ShutdownDrainTimeout = TimeSpan.FromTicks(ticks) }.IsValid()).IsEqualTo(expectedValid);
   }

   [Test]
   public async Task ServerOptionsAuthTokenUtf8ByteLengthBoundary()
   {
      await Assert.That(new CacheServerOptions { AuthToken = null }.IsValid()).IsTrue();
      await Assert.That(new CacheServerOptions { AuthToken = new string('b', 65535) }.IsValid()).IsTrue();
      await Assert.That(new CacheServerOptions { AuthToken = new string('b', 65536) }.IsValid()).IsFalse();
      await Assert.That(new CacheServerOptions { AuthToken = new string('ü', 32768) }.IsValid()).IsFalse();
   }
}
