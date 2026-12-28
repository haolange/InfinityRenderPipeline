using System.Runtime.InteropServices;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>A resident page: where its data sits in the pool buffers and whether it shades and relights.</summary>
    // GPU-RECORD: ProbePageRecord Shaders/Library/GlobalIllumination/GlobalIlluminationRecords.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct ProbePageRecord
    {
        // PageAddress.Pack of the page coordinate.
        public uint coordPacked;
        // First index entry (indexResolution^3 entries), first surfel, surfel count, first visibility run, run count, first
        // surfel cell range (indexResolution^3), first dependency, first seam record, seam count, first brick.
        public uint indexBase;
        public uint surfelBase;
        public uint surfelCount;
        public uint runBase;
        public uint runCount;
        public uint cellRangeBase;
        public uint dependencyBase;
        public uint seamBase;
        public uint seamCount;
        public uint brickBase;
        // Bit 0: shading resident (its bricks are in the pool); bit 1: transport resident (its surfels relight).
        public uint flags;
        // The first runtime surfel (page-local): the cooked surfels come first, the runtime slots fill [runtimeSurfelFirst,
        // surfelCount).
        public uint runtimeSurfelFirst;

        public const uint ShadingResident = 1u;
        public const uint TransportResident = 2u;
    }

    /// <summary>A resident brick: where its gather sources start, its page, level and page-local origin, and its Boundary cells.</summary>
    // GPU-RECORD: ProbeBrickRecord Shaders/Library/GlobalIllumination/GlobalIlluminationRecords.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct ProbeBrickRecord
    {
        // First ProbeSources entry: probe p, direction i at sourceBase + p * N + i.
        public uint sourceBase;
        // Bits 0-11 page slot, 12-14 level, 15-29 origin index cell (3 x 5 bits).
        public uint packed;
        // Bit c of (boundaryHigh:boundaryLow) set: cell c (BrickLayout cell order) is Boundary.
        public uint boundaryLow;
        public uint boundaryHigh;

        public static uint Pack(int pageSlot, int level, int originX, int originY, int originZ)
            => (uint)pageSlot & 0xFFFu | ((uint)level & 7u) << 12 | ((uint)originX & 31u) << 15 | ((uint)originY & 31u) << 20 | ((uint)originZ & 31u) << 25;
    }

    /// <summary>
    /// A surfel: page-local position (UNorm16 of 32 m) and disc radius (UNorm16 of 4 m), octahedral normal (2 x SNorm16),
    /// owner (24 bits) and flags (8 bits: bit 0 disabled), four probe references with weights (UNorm8, sum 255) and the sky
    /// transfer (4 x SNorm8, T_i / 0.3257). In the payload a probe reference is the page-local probe (brick * 125 + probe);
    /// resident, it is the probe's atlas texel (3 x 10 bits) with bit 31 set. The payload's owner is an index into its volume's
    /// cooked owners, from 1; resident, it is the owner's identity in the scene (SurfelOwner).
    /// </summary>
    // GPU-RECORD: SurfelRecord Shaders/Library/GlobalIllumination/GlobalIlluminationRecords.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct SurfelRecord
    {
        public uint positionXY;
        public uint positionZRadius;
        public uint normalOct;
        public uint ownerFlags;
        public uint probeRef0;
        public uint probeRef1;
        public uint probeRef2;
        public uint probeRef3;
        public uint probeWeights;
        public uint skyTransfer;

        public const uint OwnerMask = 0xFFFFFFu;
        public const uint DisabledFlag = 1u << 24;
        public const uint ResidentProbeRef = 1u << 31;
        public const float SkyTransferScale = 0.3257f;
        public const float RadiusRange = 4.0f;
    }

    /// <summary>
    /// The surface attributes a material capture evaluates at a surfel: its owner's texture coordinate and RGBA8 vertex
    /// color interpolated at its position, and the surface's texture coordinate units per meter (the capture filters textures
    /// over radius x uvDensity).
    /// </summary>
    // GPU-RECORD: SurfelCaptureRecord Shaders/Library/GlobalIllumination/GlobalIlluminationRecords.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct SurfelCaptureRecord
    {
        public float u;
        public float v;
        public float uvDensity;
        public uint vertexColor;
    }

    /// <summary>The visibility of one light at the surfels of one page: VisibilityCache[offset + surfel], count surfels.</summary>
    // GPU-RECORD: SurfelVisibilityRun Shaders/Library/GlobalIllumination/GlobalIlluminationRecords.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct SurfelVisibilityRun
    {
        // Index of the light in the world light set.
        public uint lightIndex;
        public uint offset;
        // Bits 0-19 count, bit 20 weight (1: the relight uses it), bit 21 constant (the light casts no shadow: V = 1 without
        // reading the cache).
        public uint countState;
        public uint pageSlot;

        public const uint WeightBit = 1u << 20;
        public const uint ConstantBit = 1u << 21;
    }

    /// <summary>A fine brick face probe that takes its value from the coarser neighbour it lies on.</summary>
    // GPU-RECORD: ProbeSeamRecord Shaders/Library/GlobalIllumination/GlobalIlluminationRecords.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct ProbeSeamRecord
    {
        // Destination atlas texel (3 x 10 bits).
        public uint destinationTexel;
        // SeamSource: the coarse brick in its page, that page's offset from the destination's and the destination's position
        // in half coarse cells. Resident records keep it as cooked; the seam kernel resolves the page.
        public uint source;
    }

    /// <summary>
    /// A relit reflection capture: where it was captured, the first of its 6 x reflectionResolution^2 texel bindings (face,
    /// row, column order) and its box, which is both its influence and its projection proxy: per axis direction, the nearest
    /// surface within ReflectionPlacement.InfluenceRadius. Read by the module only.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ReflectionCaptureRecord
    {
        public float centerX, centerY, centerZ;
        public uint bindingBase;
        public float boxMinX, boxMinY, boxMinZ;
        public float boxMaxX, boxMaxY, boxMaxZ;
    }

    /// <summary>
    /// One capture texel: the surfel it shows, how its own albedo differs from the surfel's, and its sky fraction. The texel's
    /// radiance is (albedo ratio x surfel albedo) x surfel incoming + surfel emission + sky fraction x sky (RelightReflection).
    /// </summary>
    // GPU-RECORD: ReflectionBinding Shaders/Library/GlobalIllumination/GlobalIlluminationRecords.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct ReflectionBinding
    {
        // ProbeSourceReference encoding (a surfel, the sky or nothing).
        public uint surfelReference;
        // RGBA8: rgb = texel albedo / surfel albedo in [0, 2] as UNorm, a = sky fraction.
        public uint detail;
    }
}
