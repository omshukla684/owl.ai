using System.Buffers.Binary;
using System.IO;

namespace OwlAI.Audio;

public readonly record struct AudioFormatInfo(int SampleRate, int Channels, int BitsPerSample, bool IsFloat);

public static class AudioResampler
{
    public const int TargetSampleRate = 16000;

    public static float[] DecodeToMonoFloat(ReadOnlySpan<byte> rawBytes, int frames, AudioFormatInfo format)
    {
        if (frames <= 0 || format.Channels <= 0)
            return [];

        var mono = new float[frames];
        int channels = format.Channels;
        int bytesPerSample = format.BitsPerSample / 8;
        int frameStride = channels * bytesPerSample;

        for (int f = 0; f < frames; f++)
        {
            int frameOffset = f * frameStride;
            if (frameOffset + frameStride > rawBytes.Length)
                break;

            float sum = 0f;
            for (int c = 0; c < channels; c++)
            {
                int offset = frameOffset + c * bytesPerSample;
                float sample = 0f;

                if (format.IsFloat && format.BitsPerSample == 32)
                {
                    sample = BitConverter.ToSingle(rawBytes.Slice(offset, 4));
                }
                else if (!format.IsFloat && format.BitsPerSample == 16)
                {
                    short s16 = BinaryPrimitives.ReadInt16LittleEndian(rawBytes.Slice(offset, 2));
                    sample = s16 / 32768f;
                }
                else if (!format.IsFloat && format.BitsPerSample == 32)
                {
                    int s32 = BinaryPrimitives.ReadInt32LittleEndian(rawBytes.Slice(offset, 4));
                    sample = s32 / 2147483648f;
                }
                else if (!format.IsFloat && format.BitsPerSample == 24)
                {
                    int b0 = rawBytes[offset];
                    int b1 = rawBytes[offset + 1];
                    int b2 = (sbyte)rawBytes[offset + 2];
                    int s24 = (b2 << 16) | (b1 << 8) | b0;
                    sample = s24 / 8388608f;
                }

                sum += sample;
            }

            mono[f] = Math.Clamp(sum / channels, -1f, 1f);
        }

        return mono;
    }

    public static short[] ResampleTo16kPcm16(ReadOnlySpan<float> monoInput, int sourceSampleRate)
    {
        if (monoInput.IsEmpty || sourceSampleRate <= 0)
            return [];

        if (sourceSampleRate == TargetSampleRate)
        {
            var direct = new short[monoInput.Length];
            for (int i = 0; i < monoInput.Length; i++)
            {
                direct[i] = FloatToInt16(monoInput[i]);
            }
            return direct;
        }

        double ratio = (double)sourceSampleRate / TargetSampleRate;
        int outLength = Math.Max(1, (int)Math.Floor(monoInput.Length / ratio));
        var output = new short[outLength];

        for (int i = 0; i < outLength; i++)
        {
            double srcPos = i * ratio;
            int idx0 = (int)srcPos;
            int idx1 = Math.Min(idx0 + 1, monoInput.Length - 1);
            float frac = (float)(srcPos - idx0);
            float interpolated = monoInput[idx0] + (monoInput[idx1] - monoInput[idx0]) * frac;
            output[i] = FloatToInt16(interpolated);
        }

        return output;
    }

    public static byte[] EncodeWav16kMono(ReadOnlySpan<short> pcm16Samples)
    {
        int dataSize = pcm16Samples.Length * 2;
        using var ms = new MemoryStream(44 + dataSize);
        using var bw = new BinaryWriter(ms);

        // RIFF header
        bw.Write("RIFF"u8);
        bw.Write(36 + dataSize);
        bw.Write("WAVE"u8);

        // fmt chunk
        bw.Write("fmt "u8);
        bw.Write(16); // PCM chunk size
        bw.Write((short)1); // PCM format
        bw.Write((short)1); // Mono
        bw.Write(TargetSampleRate);
        bw.Write(TargetSampleRate * 2); // ByteRate
        bw.Write((short)2); // BlockAlign
        bw.Write((short)16); // BitsPerSample

        // data chunk
        bw.Write("data"u8);
        bw.Write(dataSize);

        for (int i = 0; i < pcm16Samples.Length; i++)
        {
            bw.Write(pcm16Samples[i]);
        }

        return ms.ToArray();
    }

    public static double ComputeRms(ReadOnlySpan<short> pcm16Samples)
    {
        if (pcm16Samples.IsEmpty) return 0;

        double sumSquares = 0;
        for (int i = 0; i < pcm16Samples.Length; i++)
        {
            double norm = pcm16Samples[i] / 32768.0;
            sumSquares += norm * norm;
        }

        return Math.Sqrt(sumSquares / pcm16Samples.Length);
    }

    private static short FloatToInt16(float sample)
    {
        float clamped = Math.Clamp(sample, -1f, 1f);
        return (short)Math.Round(clamped * 32767f);
    }
}

