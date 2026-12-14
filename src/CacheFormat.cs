// The cache's binary formats, without Unity types, so the same code is tested outside the game (test/CacheTest.cs).
// Writers: tools/f45x/textures.py (F45T, F45C) and tools/f45x/meshes.py (mesh blobs in meshes.bin).
using System;

namespace Friendly45Range
{
    internal static class CacheFormat
    {
        internal const int F_NORMALS = 1, F_TANGENTS = 2, F_UV0 = 4, F_UV1 = 8, F_IDX32 = 16, F_COLOR = 32, F_RECALC_TAN = 64;

        internal struct TexHeader
        {
            public int Width, Height, Format, Mips, DataLength, DataOffset;
            public bool Linear;
        }

        internal struct CubeHeader
        {
            public int Size, Format, Mips, FaceBytes, DataOffset;
            public bool Linear;
        }

        // bytes of one mip level (Unity TextureFormat numbers: DXT1 10, DXT5 12, BC6H 24, BC7 25, RGB24 3, RGBA32 4)
        internal static int LevelSize(int fmt, int w, int h)
        {
            w = Math.Max(1, w); h = Math.Max(1, h);
            switch (fmt)
            {
                case 10: return ((w + 3) / 4) * ((h + 3) / 4) * 8;
                case 12: case 24: case 25: return ((w + 3) / 4) * ((h + 3) / 4) * 16;
                case 3: return w * h * 3;
                case 4: return w * h * 4;
                default: throw new NotSupportedException("texture format " + fmt);
            }
        }

        internal static int ChainSize(int fmt, int w, int h, int mips)
        {
            int n = 0;
            for (int i = 0; i < mips; i++) n += LevelSize(fmt, w >> i, h >> i);
            return n;
        }

        internal static TexHeader ReadTex(byte[] b)
        {
            if (b == null || b.Length < 28 || b[0] != (byte)'F' || b[1] != (byte)'4' || b[2] != (byte)'5' || b[3] != (byte)'T')
                throw new FormatException("not an F45T texture");
            var h = new TexHeader
            {
                Linear = (BitConverter.ToUInt16(b, 6) & 1) != 0,
                Width = (int)BitConverter.ToUInt32(b, 8),
                Height = (int)BitConverter.ToUInt32(b, 12),
                Format = (int)BitConverter.ToUInt32(b, 16),
                Mips = (int)BitConverter.ToUInt32(b, 20),
                DataLength = (int)BitConverter.ToUInt32(b, 24),
                DataOffset = 28,
            };
            if (h.DataOffset + h.DataLength > b.Length) throw new FormatException("truncated texture");
            if (h.DataLength != ChainSize(h.Format, h.Width, h.Height, h.Mips))
                throw new FormatException($"texture data is {h.DataLength} bytes, {h.Width}x{h.Height} format {h.Format} with {h.Mips} mips needs {ChainSize(h.Format, h.Width, h.Height, h.Mips)}");
            return h;
        }

        internal static CubeHeader ReadCube(byte[] b)
        {
            if (b == null || b.Length < 24 || b[0] != (byte)'F' || b[1] != (byte)'4' || b[2] != (byte)'5' || b[3] != (byte)'C')
                throw new FormatException("not an F45C cubemap");
            var h = new CubeHeader
            {
                Linear = (BitConverter.ToUInt16(b, 6) & 1) != 0,
                Size = (int)BitConverter.ToUInt32(b, 8),
                Format = (int)BitConverter.ToUInt32(b, 12),
                Mips = (int)BitConverter.ToUInt32(b, 16),
                FaceBytes = (int)BitConverter.ToUInt32(b, 20),
                DataOffset = 24,
            };
            if (h.FaceBytes != ChainSize(h.Format, h.Size, h.Size, h.Mips)) throw new FormatException("cubemap face size does not match its mips");
            if (h.DataOffset + 6L * h.FaceBytes > b.Length) throw new FormatException("truncated cubemap");
            return h;
        }

        // a decoded mesh blob (positions, normals, tangents, uv0 as flat arrays; indices as int)
        internal sealed class MeshArrays
        {
            public float[] Pos, Nrm, Tan, Uv;
            public int[] Idx;
        }

        internal static int SectionOffsets(MeshInfo mi, out int nrm, out int tan, out int uv, out int idx)
        {
            int v = mi.v, o = (int)mi.off;
            o += v * 12;
            nrm = (mi.flags & F_NORMALS) != 0 ? o : -1; if (nrm >= 0) o += v * 4;
            tan = (mi.flags & F_TANGENTS) != 0 ? o : -1; if (tan >= 0) o += v * 4;
            uv = (mi.flags & F_UV0) != 0 ? o : -1; if (uv >= 0) o += v * 8;
            if ((mi.flags & F_UV1) != 0) o += v * 8;
            if ((mi.flags & F_COLOR) != 0) o += v * 4;
            idx = o;
            o += mi.i * ((mi.flags & F_IDX32) != 0 ? 4 : 2);
            return o - (int)mi.off;
        }

        /// <summary>byte offset of the second UV set (ground detail maps), or -1</summary>
        internal static int Uv1Offset(MeshInfo mi)
        {
            if ((mi.flags & F_UV1) == 0) return -1;
            int v = mi.v, o = (int)mi.off + v * 12;
            if ((mi.flags & F_NORMALS) != 0) o += v * 4;
            if ((mi.flags & F_TANGENTS) != 0) o += v * 4;
            if ((mi.flags & F_UV0) != 0) o += v * 8;
            return o;
        }

        /// <summary>byte offset of the RGBA8 vertex colors (ground tint), or -1</summary>
        internal static int ColorOffset(MeshInfo mi)
        {
            if ((mi.flags & F_COLOR) == 0) return -1;
            int v = mi.v, o = (int)mi.off + v * 12;
            if ((mi.flags & F_NORMALS) != 0) o += v * 4;
            if ((mi.flags & F_TANGENTS) != 0) o += v * 4;
            if ((mi.flags & F_UV0) != 0) o += v * 8;
            if ((mi.flags & F_UV1) != 0) o += v * 8;
            return o;
        }

        internal static MeshArrays Decode(byte[] bin, MeshInfo mi)
        {
            int used = SectionOffsets(mi, out int no, out int to, out int uo, out int io);
            if (used > mi.len + 2) throw new FormatException($"mesh {mi.id}: sections need {used} bytes, the entry has {mi.len}");
            int v = mi.v;
            var m = new MeshArrays { Pos = new float[v * 3] };
            Buffer.BlockCopy(bin, (int)mi.off, m.Pos, 0, v * 12);
            if (no >= 0)
            {
                m.Nrm = new float[v * 3];
                for (int i = 0; i < v; i++)
                    for (int c = 0; c < 3; c++) m.Nrm[i * 3 + c] = (sbyte)bin[no + i * 4 + c] / 127f;
            }
            if (to >= 0)
            {
                m.Tan = new float[v * 4];
                for (int i = 0; i < v; i++)
                {
                    for (int c = 0; c < 3; c++) m.Tan[i * 4 + c] = (sbyte)bin[to + i * 4 + c] / 127f;
                    m.Tan[i * 4 + 3] = (sbyte)bin[to + i * 4 + 3] < 0 ? -1f : 1f;
                }
            }
            if (uo >= 0)
            {
                m.Uv = new float[v * 2];
                Buffer.BlockCopy(bin, uo, m.Uv, 0, v * 8);
            }
            m.Idx = new int[mi.i];
            bool big = (mi.flags & F_IDX32) != 0;
            for (int i = 0; i < mi.i; i++)
                m.Idx[i] = big ? (int)BitConverter.ToUInt32(bin, io + i * 4) : BitConverter.ToUInt16(bin, io + i * 2);
            return m;
        }
    }
}
