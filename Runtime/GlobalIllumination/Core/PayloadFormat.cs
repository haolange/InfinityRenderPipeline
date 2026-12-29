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
        public const uint FormatVersion = 5u;
        public const int Alignment = 16;
        // Other pages one page's gather sources may read: a resident page holds 1 + MaxDependencies dependency slots, and a
        // transport distance of at most one page reaches at most the 26 neighbours.
        public const int MaxDependencies = 31;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PayloadHeader
    {
        public uint magic;
        public uint formatVersion;
        public uint profile;
        public uint sectionCount;
        // The page count and the length of each probe's source list.
        public uint pageCount;
        public uint sourcesPerProbe;
        public uint indexResolution;
        public uint reflectionResolution;
        // The transport distance the gather sources were traced to (meters); the runtime transport traces the same reach.
        public float transportDistance;
        public uint pad0, pad1, pad2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PayloadSectionEntry
    {
        public uint section;
        public uint offset;
        public uint length;
        public uint elementSize;
    }

    // One page of the payload: its coordinate and the first element and count of its data in each per-page section. A page's
    // index entries are indexResolution^3 from indexFirst, its probes ProbesPerBrick per brick from brickFirst * 125, its
    // probe sources sourcesPerProbe per probe, its cell walls 64 per brick, its surfel cell ranges indexResolution^3 from
    // indexFirst, and its cluster records one per surfel and then one per cluster from clusterFirst.
    [StructLayout(LayoutKind.Sequential)]
    public struct PayloadPage
    {
        public uint coordPacked;
        public uint indexFirst;
        public uint brickFirst;
        public uint brickCount;
        public uint surfelFirst;
        public uint surfelCount;
        public uint runFirst;
        public uint runCount;
        public uint dependencyFirst;
        public uint dependencyCount;
        public uint seamFirst;
        public uint seamCount;
        public uint clusterFirst;
        public uint clusterCount;
    }

    // One brick of the payload: level, page-local origin index cell and the walls bit (ProbeBrickRecord packing with page slot
    // 0) and its Boundary cells.
    [StructLayout(LayoutKind.Sequential)]
    public struct PayloadBrick
    {
        public uint levelOrigin;
        public uint boundaryLow;
        public uint boundaryHigh;
        public uint pad;
    }

    // One cooked visibility run of a page: the cooked light (index into CookedLightHashes) and its first value in
    // VisibilityValues (one per surfel of the page).
    [StructLayout(LayoutKind.Sequential)]
    public struct PayloadVisibilityRun
    {
        public uint cookedLight;
        public uint valueFirst;
        public uint surfelCount;
        // 1 when the light casts no shadow (every value is 1 and none is stored).
        public uint constant;
    }
}
