using System;
using System.Buffers.Binary;

namespace Echokraut.Helper.Functional;

public static class AudibleOnset
{
    // TTS output starts with near-silence; lips should only move once the voice is actually heard.
    // 0.01 of full scale is about -40 dBFS.
    public static int FirstAudibleByte(ReadOnlySpan<byte> pcm, bool isFloat, float threshold = 0.01f)
    {
        if (isFloat)
        {
            for (int i = 0; i + 4 <= pcm.Length; i += 4)
                if (Math.Abs(BinaryPrimitives.ReadSingleLittleEndian(pcm.Slice(i, 4))) >= threshold)
                    return i;
            return -1;
        }

        int limit = (int)(threshold * short.MaxValue);
        for (int i = 0; i + 2 <= pcm.Length; i += 2)
            if (Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(i, 2))) >= limit)
                return i;
        return -1;
    }
}
