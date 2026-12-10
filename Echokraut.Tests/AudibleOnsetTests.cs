using System;
using Echokraut.Helper.Functional;
using Xunit;

namespace Echokraut.Tests;

public class AudibleOnsetTests
{
    private static byte[] Pcm16(params short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), samples[i]);
        return bytes;
    }

    private static byte[] Float(params float[] samples)
    {
        var bytes = new byte[samples.Length * 4];
        for (int i = 0; i < samples.Length; i++)
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), samples[i]);
        return bytes;
    }

    [Fact]
    public void Pcm16_LeadingSilence_ReturnsByteOfFirstLoudSample()
        => Assert.Equal(6, AudibleOnset.FirstAudibleByte(Pcm16(0, 5, -20, 4000, 0), isFloat: false));

    [Fact]
    public void Pcm16_NegativePeakCounts()
        => Assert.Equal(2, AudibleOnset.FirstAudibleByte(Pcm16(0, -4000), isFloat: false));

    [Fact]
    public void Pcm16_OnlyNoiseBelowThreshold_IsNotAudible()
        => Assert.Equal(-1, AudibleOnset.FirstAudibleByte(Pcm16(0, 100, -300, 200), isFloat: false));

    [Fact]
    public void Pcm16_ShortMinValue_DoesNotOverflow()
        => Assert.Equal(0, AudibleOnset.FirstAudibleByte(Pcm16(short.MinValue), isFloat: false));

    [Fact]
    public void Float_LeadingSilence_ReturnsByteOfFirstLoudSample()
        => Assert.Equal(8, AudibleOnset.FirstAudibleByte(Float(0f, 0.001f, -0.5f), isFloat: true));

    [Fact]
    public void Float_OnlyNoiseBelowThreshold_IsNotAudible()
        => Assert.Equal(-1, AudibleOnset.FirstAudibleByte(Float(0f, 0.005f, -0.009f), isFloat: true));

    [Fact]
    public void Empty_IsNotAudible()
        => Assert.Equal(-1, AudibleOnset.FirstAudibleByte(ReadOnlySpan<byte>.Empty, isFloat: false));

    [Fact]
    public void TrailingPartialSample_IsIgnored()
        => Assert.Equal(-1, AudibleOnset.FirstAudibleByte(new byte[] { 0, 0, 0xFF }, isFloat: false));
}
