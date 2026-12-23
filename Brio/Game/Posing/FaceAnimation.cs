using Brio.Core;
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Brio.Game.Posing;

// Read only the additive face subset of the game's binary tagfiles. All offsets
// stay inside the selected PAP payload. No native deserialization or playback.
internal sealed class FaceAnimation(int[] indices, int frames, int stride, int[] offsets, int[] lengths, byte[] data)
{
    internal int Frames => frames;

    private static void Require(bool valid)
    {
        if(!valid) throw new InvalidDataException("Unsupported facial animation.");
    }

    internal static FaceAnimation Read(ReadOnlySpan<byte> pap, string clip)
    {
        var header = new Cursor(pap);
        header.Expect("pap "u8);
        header.Take(4);
        var count = header.Word();
        header.Take(4);
        int names = header.Int(), start = header.Int(), end = header.Int();
        Require(count is > 0 and <= 256 && names >= 26 && names + count * 40 <= start && start < end && end <= pap.Length);
        var key = Encoding.ASCII.GetBytes(clip);
        var index = -1;
        for(int i = 0; i < count; i++)
        {
            var entry = pap.Slice(names + i * 40, 40);
            if(entry[..32].TrimEnd((byte)0).SequenceEqual(key))
                index = BinaryPrimitives.ReadUInt16LittleEndian(entry[34..]);
        }
        Require((uint)index < count);
        var payload = pap[start..end];
        Require(payload.StartsWith((ReadOnlySpan<byte>)[0x1e, 0x0d, 0xb0, 0xca, 0xce, 0xfa, 0x11, 0xd0]));
        var tag = payload.IndexOf("endian"u8);
        Require(tag > 0 && payload[..tag].IndexOf("hkaSplineCompressedAnimation"u8) >= 0);
        var c = new Cursor(payload[(tag + 7)..]);
        c.Expect([8,2,1,2,7,25,25,4,8,10,24]);
        // Object order differs from animation order in resident and multi-clip banks.
        Require(c.Number() == count);
        int wanted = 0;
        for(int i = 0; i < count; i++)
        {
            var id = c.Number();
            if(i == index) wanted = id;
        }
        Require(c.Number() == count);
        for(int i = 0; i < count; i++) c.Number();
        for(int i = 0; i < count; i++)
        {
            c.Expect([8,28,92]);
            var nameLength = c.Number();
            if(nameLength > 0) c.Take(nameLength);
            int id = c.Number();
            var bones = c.IntArray(512);
            Require(c.Number() == 1);
            c.Expect([8,64,28,255,9,6]);
            c.Float();
            var tracks = c.Number();
            int n = c.Number(), blocks = c.Number(), max = c.Number(), masks = c.Number();
            Require(n is > 0 and <= 10000 && blocks is > 0 and <= 1024 && max is >= 2 and <= 256
                && tracks > 0 && tracks == bones.Length && masks == tracks * 4);
            c.Take(12);
            var starts = c.IntArray(blocks);
            var sizes = c.IntArray(blocks);
            var bytes = c.Take(c.Number());
            if(id != wanted) continue;
            Require(starts.Length == blocks && sizes.Length == blocks && bytes.Length <= 8_000_000);
            for(var j = 0; j < blocks; j++)
                Require(starts[j] >= 0 && sizes[j] >= masks && starts[j] <= bytes.Length - sizes[j]);
            foreach(var bone in bones) Require((uint)bone < 512);
            return new(bones, n, max - 1, starts, sizes, bytes.ToArray());
        }
        throw new InvalidDataException("Missing facial animation binding.");
    }

    internal Transform?[] Sample(int frame)
    {
        Require((uint)frame < frames);
        var block = Math.Min(offsets.Length - 1, frame / stride);
        var c = new Cursor(data.AsSpan(offsets[block], lengths[block]));
        var masks = c.Take(indices.Length * 4);
        var result = new Transform?[indices.Max() + 1];
        int local = frame - stride * block;
        Require(local <= stride);
        for(int i = 0; i < indices.Length; i++)
        {
            var mask = masks.Slice(i * 4, 4);
            Require(mask[0] is 0x45 or 0x55);
            var t = new Transform
            {
                Position = c.Vector(mask[1], local, Vector3.Zero),
                Rotation = c.Rotation(mask[2], local, mask[0] == 0x55),
                Scale = c.Vector(mask[3], local, Vector3.One)
            };
            Require(t.Position.LengthSquared() < 1 && t.Scale.LengthSquared() < 100 && float.IsFinite(t.Rotation.LengthSquared()));
            result[indices[i]] = t;
        }
        Require(c.Done);
        return result;
    }

    private ref struct Cursor(ReadOnlySpan<byte> source)
    {
        private readonly ReadOnlySpan<byte> _bytes = source;
        private int _pos;
        public readonly bool Done => _pos == _bytes.Length;
        public ReadOnlySpan<byte> Take(int n)
        {
            Require(n >= 0 && _pos <= _bytes.Length - n);
            _pos += n;
            return _bytes.Slice(_pos - n, n);
        }
        public void Expect(scoped ReadOnlySpan<byte> value) => Require(Take(value.Length).SequenceEqual(value));
        public int Word() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public float Float() => BitConverter.Int32BitsToSingle(Int());
        private void Align() => Take((-_pos) & 3);
        public int Number()
        {
            var b = Take(1)[0];
            var negative = (b & 1) != 0;
            int value = (b & 127) >> 1;
            for(int shift = 6; b >= 128; shift += 7)
            {
                Require(shift <= 20);
                b = Take(1)[0];
                value |= (b & 127) << shift;
            }
            return negative ? -value : value;
        }

        public int[] IntArray(int limit)
        {
            var size = Number();
            Require(size >= 0 && size <= limit && Number() == 4);
            var values = new int[size];
            for(int i = 0; i < size; i++) values[i] = Number();
            return values;
        }

        private ReadOnlySpan<byte> Knots(out int count, out int degree)
        {
            count = Word() + 1;
            degree = Take(1)[0];
            Require(count > degree && count <= 512 && degree is >= 1 and <= 3);
            return Take(count + degree + 1);
        }

        public Vector3 Vector(byte mask, int time, Vector3 value)
        {
            if(mask == 0) return value;
            int count = 0, degree = 0;
            var knots = mask >= 16 ? Knots(out count, out degree) : default;
            Align();
            Vector3 range = default;
            for(int i = 0; i < 3; i++)
            {
                if((mask & (16 << i)) != 0)
                {
                    value[i] = Float();
                    range[i] = (Float() - value[i]) / 65535f;
                }
                else if((mask & (1 << i)) != 0) value[i] = Float();
            }
            if(count == 0) return value;
            var width = BitOperations.PopCount((uint)mask >> 4) * 2;
            var points = Take(count * width);
            Align();
            int start = First(knots, count, degree, time);
            Span<Vector4> p = stackalloc Vector4[4];
            for(int j = 0; j <= degree; j++)
            {
                var v = value;
                var offset = (start + j) * width;
                for(int i = 0; i < 3; i++)
                    if((mask & (16 << i)) != 0)
                    {
                        v[i] += range[i] * BinaryPrimitives.ReadUInt16LittleEndian(points[offset..]);
                        offset += 2;
                    }
                p[j] = new(v, 0);
            }
            return Spline(p, knots, start, degree, time).AsVector3();
        }

        public Quaternion Rotation(byte mask, int time, bool raw)
        {
            if(mask == 0) return Quaternion.Identity;
            int count = 1, degree = 0;
            var knots = mask >= 16 ? Knots(out count, out degree) : default;
            Require(!raw || degree == 0);
            if(raw) return Quaternion.Normalize(new(Float(), Float(), Float(), Float()));
            var points = Take(count * 5);
            Align();
            int start = degree == 0 ? 0 : First(knots, count, degree, time);
            Span<Vector4> p = stackalloc Vector4[4];
            for(int j = 0; j <= degree; j++)
            {
                var point = points[((start + j) * 5)..];
                ulong bits = BinaryPrimitives.ReadUInt32LittleEndian(point) | ((ulong)point[4] << 32);
                int missing = (int)(bits >> 36) & 3;
                Vector4 v = default;
                for(int k = 0, shift = 0; k < 4; k++)
                {
                    if(k == missing) continue;
                    v[k] = ((int)(bits >> shift & 4095) - 2047) * (.70710678f / 2047);
                    shift += 12;
                }
                v[missing] = MathF.Sqrt(MathF.Max(0, 1 - v.LengthSquared())) * ((point[4] & 64) == 0 ? 1 : -1);
                p[j] = v;
            }
            var q = Spline(p, knots, start, degree, time);
            return Quaternion.Normalize(new(q.X, q.Y, q.Z, q.W));
        }

        private static int First(ReadOnlySpan<byte> knots, int count, int degree, int t)
        {
            int span = degree;
            while(span + 1 < count && t >= knots[span + 1]) span++;
            return span - degree;
        }

        // de Boor evaluation needs only the degree + 1 adjacent control points.
        private static Vector4 Spline(Span<Vector4> p, ReadOnlySpan<byte> knots, int first, int degree, int t)
        {
            for(int r = 1; r <= degree; r++)
                for(int j = degree; j >= r; j--)
                {
                    int i = first + j;
                    int width = knots[i + degree + 1 - r] - knots[i];
                    Require(width > 0);
                    p[j] = Vector4.Lerp(p[j - 1], p[j], Math.Clamp((float)(t - knots[i]) / width, 0, 1));
                }
            return p[degree];
        }
    }
}
