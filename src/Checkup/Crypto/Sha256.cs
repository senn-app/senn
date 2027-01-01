using System.Buffers.Binary;
using System.Numerics;

namespace Checkup.Crypto;

/// <summary>
/// SHA-256 as FIPS 180-4 describes it, for the ids of findings and to tell whether a file is still the same. Not for
/// anything secret: nobody has checked what its timing gives away. We have our own because the one of .NET needs libssl,
/// and without that the whole program would end.
/// </summary>
internal static class Sha256
{
    private const int Block = 64;

    /// <summary>How much of a stream is in memory at once. Whole blocks.</summary>
    internal const int Piece = 1024 * Block;

    private static readonly uint[] K =
    [
        0x428a2f98,
        0x71374491,
        0xb5c0fbcf,
        0xe9b5dba5,
        0x3956c25b,
        0x59f111f1,
        0x923f82a4,
        0xab1c5ed5,
        0xd807aa98,
        0x12835b01,
        0x243185be,
        0x550c7dc3,
        0x72be5d74,
        0x80deb1fe,
        0x9bdc06a7,
        0xc19bf174,
        0xe49b69c1,
        0xefbe4786,
        0x0fc19dc6,
        0x240ca1cc,
        0x2de92c6f,
        0x4a7484aa,
        0x5cb0a9dc,
        0x76f988da,
        0x983e5152,
        0xa831c66d,
        0xb00327c8,
        0xbf597fc7,
        0xc6e00bf3,
        0xd5a79147,
        0x06ca6351,
        0x14292967,
        0x27b70a85,
        0x2e1b2138,
        0x4d2c6dfc,
        0x53380d13,
        0x650a7354,
        0x766a0abb,
        0x81c2c92e,
        0x92722c85,
        0xa2bfe8a1,
        0xa81a664b,
        0xc24b8b70,
        0xc76c51a3,
        0xd192e819,
        0xd6990624,
        0xf40e3585,
        0x106aa070,
        0x19a4c116,
        0x1e376c08,
        0x2748774c,
        0x34b0bcb5,
        0x391c0cb3,
        0x4ed8aa4a,
        0x5b9cca4f,
        0x682e6ff3,
        0x748f82ee,
        0x78a5636f,
        0x84c87814,
        0x8cc70208,
        0x90befffa,
        0xa4506ceb,
        0xbef9a3f7,
        0xc67178f2,
    ];

    private static uint[] Start =>
        [0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19];

    public static byte[] Hash(ReadOnlySpan<byte> data) => End(Start, data, data.Length);

    /// <summary>For a large file: only one piece of it is in memory at a time.</summary>
    public static Task<byte[]> HashAsync(Stream data, CancellationToken ct) => GoOnAsync(Start, 0, data, ct);

    /// <summary>Goes on after so many bytes, which are whole blocks and are in the state already.</summary>
    internal static async Task<byte[]> GoOnAsync(uint[] state, long length, Stream data, CancellationToken ct)
    {
        var piece = new byte[Piece];
        while (true)
        {
            var got = await data.ReadAtLeastAsync(piece, Piece, throwOnEndOfStream: false, ct);
            length += got;
            if (got < Piece)
            {
                return End(state, piece.AsSpan(0, got), length);
            }

            AddWhole(state, piece);
        }
    }

    /// <summary>What is left, one bit, zeros, and the length of everything in bits. That takes one block more, or two when it is tight.</summary>
    private static byte[] End(uint[] state, ReadOnlySpan<byte> left, long length)
    {
        var rest = left[AddWhole(state, left)..];
        Span<byte> end = stackalloc byte[rest.Length + 1 + sizeof(ulong) <= Block ? Block : 2 * Block];
        end.Clear();
        rest.CopyTo(end);
        end[rest.Length] = 0x80;
        BinaryPrimitives.WriteUInt64BigEndian(end[^sizeof(ulong)..], (ulong)length * 8);
        AddWhole(state, end);

        var hash = new byte[32];
        for (var i = 0; i < state.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(hash.AsSpan(4 * i), state[i]);
        }

        return hash;
    }

    /// <summary>Takes all whole blocks, and says how many bytes that was.</summary>
    private static int AddWhole(uint[] state, ReadOnlySpan<byte> data)
    {
        var whole = data.Length - data.Length % Block;
        for (var at = 0; at < whole; at += Block)
        {
            Add(state, data.Slice(at, Block));
        }

        return whole;
    }

    private static void Add(Span<uint> state, ReadOnlySpan<byte> block)
    {
        Span<uint> w = stackalloc uint[64];
        for (var t = 0; t < 16; t++)
        {
            w[t] = BinaryPrimitives.ReadUInt32BigEndian(block[(4 * t)..]);
        }

        for (var t = 16; t < 64; t++)
        {
            var s0 =
                BitOperations.RotateRight(w[t - 15], 7) ^ BitOperations.RotateRight(w[t - 15], 18) ^ (w[t - 15] >> 3);
            var s1 =
                BitOperations.RotateRight(w[t - 2], 17) ^ BitOperations.RotateRight(w[t - 2], 19) ^ (w[t - 2] >> 10);
            w[t] = unchecked(w[t - 16] + s0 + w[t - 7] + s1);
        }

        var (a, b, c, d, e, f, g, h) = (state[0], state[1], state[2], state[3], state[4], state[5], state[6], state[7]);
        for (var t = 0; t < 64; t++)
        {
            var s1 =
                BitOperations.RotateRight(e, 6) ^ BitOperations.RotateRight(e, 11) ^ BitOperations.RotateRight(e, 25);
            var one = unchecked(h + s1 + ((e & f) ^ (~e & g)) + K[t] + w[t]);
            var s0 =
                BitOperations.RotateRight(a, 2) ^ BitOperations.RotateRight(a, 13) ^ BitOperations.RotateRight(a, 22);
            var two = unchecked(s0 + ((a & b) ^ (a & c) ^ (b & c)));
            (h, g, f, e, d, c, b, a) = (g, f, e, unchecked(d + one), c, b, a, unchecked(one + two));
        }
        ReadOnlySpan<uint> more = [a, b, c, d, e, f, g, h];
        for (var i = 0; i < state.Length; i++)
        {
            state[i] = unchecked(state[i] + more[i]);
        }
    }
}
