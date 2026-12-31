using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[FastEnum]
public enum TestFastRole : byte
{
   Guest = 0,
   Member = 1,
   Admin = 2
}
