using System.Runtime.InteropServices;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The binary layout of a cooked payload, little endian: a PayloadHeader, sectionCount PayloadSectionEntry records, then
    /// the sections at 16-byte aligned offsets from the payload start. The baker writes it (PayloadWriter) and the runtime maps
    /// it without copying (PayloadReader). formatVersion names the layout of this data snapshot; a reader rejects any other.
    /// </summary>
    public static class PayloadFormat
    {
        // "IGIP".
        public const uint Magic = 0x50494749u;
        public const uint FormatVersion = 1u;
        public const int Alignment = 16;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PayloadHeader
    {
        public uint magic;
        public uint formatVersion;
        public uint profile;
        public uint sectionCount;
        // The page count and the gather direction count the probe sources were cooked with.
        public uint pageCount;
        public uint gatherDirectionCount;
        public uint indexResolution;
        public uint reflectionResolution;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PayloadSectionEntry
    {
        public uint section;
        public uint offset;
        public uint length;
        public uint elementSize;
    }
}
