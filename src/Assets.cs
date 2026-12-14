// GPU objects from the cache's binary formats (parsed by CacheFormat, which the offline test shares).
using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Friendly45Range
{
    internal static class Assets
    {
        /// <summary>how many top mip levels of this texture can be dropped (at most `want`): a level must keep at least one
        /// further mip and, for block-compressed formats, sides that are multiples of 4</summary>
        internal static int UsableSkip(CacheFormat.TexHeader h, int want)
        {
            bool block = h.Format == 10 || h.Format == 12 || h.Format == 24 || h.Format == 25;
            int s = 0;
            while (s < want && s + 1 < h.Mips)
            {
                int w = h.Width >> (s + 1), hh = h.Height >> (s + 1);
                if (w < 1 || hh < 1 || (block && (w % 4 != 0 || hh % 4 != 0))) break;
                s++;
            }
            return s;
        }

        /// <summary>a cache texture; `skip` top mip levels are left out (3.0: the Texture Quality setting, as Unity's
        /// masterTextureLimit does it, but for the mod's own textures only)</summary>
        internal static Texture2D Texture(byte[] b, string name, int skip = 0)
        {
            var h = CacheFormat.ReadTex(b);
            skip = UsableSkip(h, skip);
            int off = h.DataOffset, len = h.DataLength;
            for (int m = 0; m < skip; m++)
            {
                int ls = CacheFormat.LevelSize(h.Format, Math.Max(1, h.Width >> m), Math.Max(1, h.Height >> m));
                off += ls; len -= ls;
            }
            var tex = new Texture2D(Math.Max(1, h.Width >> skip), Math.Max(1, h.Height >> skip), (TextureFormat)h.Format, h.Mips - skip, h.Linear) { name = name };
            var pin = GCHandle.Alloc(b, GCHandleType.Pinned);
            try
            {
                tex.LoadRawTextureData(IntPtr.Add(pin.AddrOfPinnedObject(), off), len);
            }
            finally
            {
                pin.Free();
            }
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = 8;     // H3VR's surfaces seen at a grazing angle (ground) stay sharp
            tex.Apply(false, true);
            return tex;
        }

        internal static Cubemap Cubemap(byte[] b, string name)
        {
            var h = CacheFormat.ReadCube(b);
            GraphicsFormat gf;
            switch (h.Format)
            {
                case 10: gf = h.Linear ? GraphicsFormat.RGBA_DXT1_UNorm : GraphicsFormat.RGBA_DXT1_SRGB; break;
                case 12: gf = h.Linear ? GraphicsFormat.RGBA_DXT5_UNorm : GraphicsFormat.RGBA_DXT5_SRGB; break;
                case 24: gf = GraphicsFormat.RGB_BC6H_UFloat; break;
                case 25: gf = h.Linear ? GraphicsFormat.RGBA_BC7_UNorm : GraphicsFormat.RGBA_BC7_SRGB; break;
                default: throw new NotSupportedException("cubemap format " + h.Format);
            }
            var cube = new Cubemap(h.Size, gf, h.Mips > 1 ? TextureCreationFlags.MipChain : TextureCreationFlags.None, h.Mips) { name = name };
            for (int f = 0; f < 6; f++)
            {
                int off = h.DataOffset + f * h.FaceBytes;
                for (int m = 0; m < h.Mips; m++)
                {
                    int s = Math.Max(1, h.Size >> m);
                    cube.SetPixelData(b, m, (CubemapFace)f, off);
                    off += CacheFormat.LevelSize(h.Format, s, s);
                }
            }
            cube.filterMode = FilterMode.Trilinear;
            cube.Apply(false, true);
            return cube;
        }

        internal static Mesh Mesh(byte[] bin, MeshInfo mi, bool readable)
        {
            int v = mi.v;
            CacheFormat.SectionOffsets(mi, out int no, out int to, out int uo, out int io);
            var mesh = new Mesh { name = "F45 " + mi.name };
            bool big = (mi.flags & CacheFormat.F_IDX32) != 0;
            mesh.indexFormat = big ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(MemoryMarshal.Cast<byte, Vector3>(new ReadOnlySpan<byte>(bin, (int)mi.off, v * 12)).ToArray());
            if (no >= 0)
            {
                var n = new Vector3[v];
                for (int i = 0; i < v; i++)
                {
                    int k = no + i * 4;
                    n[i] = new Vector3((sbyte)bin[k] / 127f, (sbyte)bin[k + 1] / 127f, (sbyte)bin[k + 2] / 127f);
                }
                mesh.SetNormals(n);
            }
            if (to >= 0)
            {
                var t = new Vector4[v];
                for (int i = 0; i < v; i++)
                {
                    int k = to + i * 4;
                    t[i] = new Vector4((sbyte)bin[k] / 127f, (sbyte)bin[k + 1] / 127f, (sbyte)bin[k + 2] / 127f, (sbyte)bin[k + 3] < 0 ? -1f : 1f);
                }
                mesh.SetTangents(t);
            }
            if (uo >= 0)
                mesh.SetUVs(0, MemoryMarshal.Cast<byte, Vector2>(new ReadOnlySpan<byte>(bin, uo, v * 8)).ToArray());
            int co = CacheFormat.ColorOffset(mi);
            if (co >= 0)
            {
                var cols = new Color32[v];
                for (int i = 0; i < v; i++) cols[i] = new Color32(bin[co + i * 4], bin[co + i * 4 + 1], bin[co + i * 4 + 2], bin[co + i * 4 + 3]);
                mesh.SetColors(cols);
            }
            int u1 = CacheFormat.Uv1Offset(mi);
            if (u1 >= 0)
                mesh.SetUVs(1, MemoryMarshal.Cast<byte, Vector2>(new ReadOnlySpan<byte>(bin, u1, v * 8)).ToArray());
            int icount = mi.i;
            mesh.SetIndexBufferParams(icount, big ? IndexFormat.UInt32 : IndexFormat.UInt16);
            var noCalc = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;
            if (big)
                mesh.SetIndexBufferData(MemoryMarshal.Cast<byte, uint>(new ReadOnlySpan<byte>(bin, io, icount * 4)).ToArray(), 0, 0, icount, noCalc);
            else
                mesh.SetIndexBufferData(MemoryMarshal.Cast<byte, ushort>(new ReadOnlySpan<byte>(bin, io, icount * 2)).ToArray(), 0, 0, icount, noCalc);
            mesh.subMeshCount = mi.sub.Length;
            var b = mi.bounds;
            var bounds = new Bounds();
            bounds.SetMinMax(new Vector3(b[0], b[1], b[2]), new Vector3(b[3], b[4], b[5]));
            for (int s = 0; s < mi.sub.Length; s++)
            {
                var d = new SubMeshDescriptor(mi.sub[s][0], mi.sub[s][1], MeshTopology.Triangles) { bounds = bounds, firstVertex = 0, vertexCount = v };
                mesh.SetSubMesh(s, d, noCalc);
            }
            mesh.bounds = bounds;
            // normal-mapped ground on H3VR's tiled layer uvs: tangents for those uvs
            if ((mi.flags & CacheFormat.F_RECALC_TAN) != 0 && (mi.flags & CacheFormat.F_NORMALS) != 0 && (mi.flags & CacheFormat.F_UV0) != 0)
                mesh.RecalculateTangents();
            if (!readable) mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
