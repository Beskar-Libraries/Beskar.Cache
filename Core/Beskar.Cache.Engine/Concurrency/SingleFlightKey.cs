namespace Beskar.Cache.Engine.Concurrency;

internal readonly record struct SingleFlightKey(string Key, Type ValueType);
