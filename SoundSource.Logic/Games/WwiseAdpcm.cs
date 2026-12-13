using System.Buffers.Binary;
using System.Text;

using SoundSource.Core;

namespace SoundSource.Games;

/// <summary>
/// Wwise's 4-bit IMA ADPCM wem, which many Wwise games use for short effects. A replacement for
/// an ADPCM sound has to be ADPCM too: the bank declares the codec, and the game decodes what the
/// bank says.
///
/// Layout (format tag 0x0002): each channel has its own 0x24-byte block per frame -- a 4-byte
/// header (the first sample as s16, the step index, a zero) and 32 bytes of nibbles, low nibble
/// first -- and a frame is the channels' blocks one after another. A block holds 64 samples: the
/// header sample and 63 coded ones, the last nibble unused. The round-trip self-test decodes the
/// result with vgmstream, which is how this layout is checked rather than assumed.
/// </summary>
public static class WwiseAdpcm
{
    public const int BlockBytes = 0x24;
    public const int SamplesPerBlock = 64;

    private static readonly int[] StepTable =
    [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73,
        80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494,
        544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499,
        2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442,
        11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
    ];
    private static readonly int[] IndexTable = [-1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8];

    public static byte[] Encode(WwiseWem.WavData wav)
    {
        if (wav.Bits != 16) throw new NotSupportedException("16-bit PCM input only");
        var ch = wav.Channels;
        var frames = wav.Pcm.Length / 2 / ch;
        var blocks = (frames + SamplesPerBlock - 1) / SamplesPerBlock;
        var data = new byte[blocks * BlockBytes * ch];
        var index = new int[ch];

        for (var b = 0; b < blocks; b++)
            for (var c = 0; c < ch; c++)
            {
                var block = data.AsSpan((b * ch + c) * BlockBytes, BlockBytes);
                short At(int frame) => frame < frames
                    ? BinaryPrimitives.ReadInt16LittleEndian(wav.Pcm.AsSpan((frame * ch + c) * 2))
                    : (short)0;

                var first = b * SamplesPerBlock;
                int predictor = At(first);
                BinaryPrimitives.WriteInt16LittleEndian(block, (short)predictor);
                block[2] = (byte)index[c];
                block[3] = 0;
                for (var i = 1; i < SamplesPerBlock; i++)
                {
                    var nibble = EncodeOne(At(first + i), ref predictor, ref index[c]);
                    var pos = 4 + (i - 1) / 2;
                    if (((i - 1) & 1) == 0) block[pos] = (byte)nibble;
                    else block[pos] |= (byte)(nibble << 4);
                }
            }

        return Wrap(wav.SampleRate, ch, data);
    }

    private static int EncodeOne(int sample, ref int predictor, ref int index)
    {
        var step = StepTable[index];
        var diff = sample - predictor;
        var nibble = 0;
        if (diff < 0) { nibble = 8; diff = -diff; }
        var delta = step >> 3;
        if (diff >= step) { nibble |= 4; diff -= step; delta += step; }
        step >>= 1;
        if (diff >= step) { nibble |= 2; diff -= step; delta += step; }
        step >>= 1;
        if (diff >= step) { nibble |= 1; delta += step; }
        predictor = Math.Clamp((nibble & 8) != 0 ? predictor - delta : predictor + delta, short.MinValue, short.MaxValue);
        index = Math.Clamp(index + IndexTable[nibble], 0, StepTable.Length - 1);
        return nibble;
    }

    private static byte[] Wrap(int rate, int channels, byte[] data)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms, Encoding.ASCII, true);
        var blockAlign = BlockBytes * channels;
        w.Write("RIFF"u8);
        w.Write(4 + (8 + 24) + (8 + 4) + 8 + data.Length);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(24);
        w.Write((ushort)0x0002);
        w.Write((ushort)channels);
        w.Write(rate);
        w.Write(rate * blockAlign / SamplesPerBlock);
        w.Write((ushort)blockAlign);
        w.Write((ushort)4);
        w.Write((ushort)6);                                   // cbSize: Wwise's short extension
        w.Write((ushort)0);
        w.Write(channels == 1 ? 4u : channels == 2 ? 3u : (1u << channels) - 1);   // channel mask
        w.Write("JUNK"u8);
        w.Write(4);
        w.Write(0);
        w.Write("data"u8);
        w.Write(data.Length);
        w.Write(data);
        w.Flush();
        return ms.ToArray();
    }
}
