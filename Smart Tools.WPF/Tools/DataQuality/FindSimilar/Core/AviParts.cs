using System.Buffers.Binary;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Finds the pictures and the sound in an AVI file as ffmpeg writes it into a pipe (one of each at most, not compressed).</summary>
    public static class AviParts
    {
        private const int HeaderSize = 12;   // "RIFF" size "AVI ", or "LIST" size and what it lists

        public static IEnumerable<(bool Sound, int From, int Count)> Of(byte[] avi)
        {
            bool inside = false;
            for (int at = HeaderSize; at + 8 <= avi.Length;)
            {
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(avi.AsSpan(at + 4));
                if (Is(avi, at, "LIST"u8) && Is(avi, at + 8, "movi"u8))
                {
                    // Written before its size was known: go in instead of over it.
                    (inside, at) = (true, at + HeaderSize);
                    continue;
                }
                if (size > avi.Length - at - 8) yield break;   // cut off
                bool picture = Is(avi, at, "00dc"u8) || Is(avi, at, "00db"u8), sound = Is(avi, at, "01wb"u8);
                if (inside && size > 0 && (picture || sound)) yield return (sound, at + 8, (int)size);
                at += 8 + (int)size + (int)(size & 1);
            }
        }

        private static bool Is(byte[] avi, int at, ReadOnlySpan<byte> name) => avi.AsSpan(Math.Min(at, avi.Length)).StartsWith(name);
    }
}
