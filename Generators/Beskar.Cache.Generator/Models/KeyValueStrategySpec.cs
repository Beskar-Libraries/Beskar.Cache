namespace Beskar.Cache.Generator.Models;

internal enum KeyValueStrategySpec
{
   RawBytesArray = 0,
   RawBytesMemory = 1,
   Utf8String = 2,
   InlinePrimitive = 3,
   GeneratedCacheCodec = 4,
   CustomCodecInstance = 5,
   CustomCodecNew = 6,
   JsonContext = 7
}
