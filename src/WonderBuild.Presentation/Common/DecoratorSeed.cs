using System;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// The seed a node's decorator is varied by. Stable across app starts (unlike <see cref="HashCode.Combine{T1}(T1)"/>,
/// which is randomised per process), so a node keeps its look after a restart.
/// </summary>
public static class DecoratorSeed
{
    public static int For(Guid id, params int[] parts)
    {
        // FNV-1a over the id's bytes and the parts.
        unchecked
        {
            uint hash = 2166136261;
            foreach (byte b in id.ToByteArray()) hash = (hash ^ b) * 16777619;
            foreach (int part in parts)
            {
                for (int shift = 0; shift < 32; shift += 8) hash = (hash ^ (byte)(part >> shift)) * 16777619;
            }

            return (int)hash;
        }
    }
}
