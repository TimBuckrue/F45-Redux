// A minimal RIFF WAV reader (PCM 8/16/24/32-bit, IEEE float) for the extracted ambience loop.
using System;
using UnityEngine;

namespace Friendly45Range
{
    internal static class Wav
    {
        internal static AudioClip ToClip(byte[] b, string name)
        {
            if (b == null || b.Length < 44 || b[0] != 'R' || b[1] != 'I' || b[2] != 'F' || b[3] != 'F') return null;
            int p = 12, fmt = 0, channels = 0, rate = 0, bits = 0, dataOff = -1, dataLen = 0;
            while (p + 8 <= b.Length)
            {
                string id = System.Text.Encoding.ASCII.GetString(b, p, 4);
                int len = BitConverter.ToInt32(b, p + 4);
                int body = p + 8;
                if (id == "fmt ")
                {
                    fmt = BitConverter.ToUInt16(b, body);
                    channels = BitConverter.ToUInt16(b, body + 2);
                    rate = BitConverter.ToInt32(b, body + 4);
                    bits = BitConverter.ToUInt16(b, body + 14);
                    if (fmt == 0xFFFE && len >= 26) fmt = BitConverter.ToUInt16(b, body + 24);   // WAVE_FORMAT_EXTENSIBLE
                }
                else if (id == "data")
                {
                    dataOff = body;
                    dataLen = Math.Min(len, b.Length - body);
                    break;
                }
                p = body + len + (len & 1);
            }
            if (dataOff < 0 || channels <= 0 || rate <= 0) return null;
            int bytesPer = bits / 8;
            int frames = dataLen / (bytesPer * channels);
            var samples = new float[frames * channels];
            for (int i = 0; i < samples.Length; i++)
            {
                int o = dataOff + i * bytesPer;
                switch (bits)
                {
                    case 8: samples[i] = (b[o] - 128) / 128f; break;
                    case 16: samples[i] = BitConverter.ToInt16(b, o) / 32768f; break;
                    case 24: samples[i] = ((b[o] << 8 | b[o + 1] << 16 | b[o + 2] << 24) >> 8) / 8388608f; break;
                    case 32: samples[i] = fmt == 3 ? BitConverter.ToSingle(b, o) : BitConverter.ToInt32(b, o) / 2147483648f; break;
                    default: return null;
                }
            }
            var clip = AudioClip.Create(name, frames, channels, rate, false);
            clip.SetData(samples, 0);
            return clip;
        }
    }
}
