using BenchmarkDotNet.Running;
using Beskar.Cache.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(CacheBenchmarks).Assembly).Run(args);
