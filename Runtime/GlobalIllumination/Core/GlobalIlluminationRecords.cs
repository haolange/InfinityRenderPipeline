using System;
using System.Numerics;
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
        // The page's clusters, whose records follow its surfels in the pool (surfelBase + surfelCount on).
        public uint clusterCount;

        public const uint ShadingResident = 1u;
        public const uint TransportResident = 2u;
    }

    /// <summary>A resident brick: where its gather sources start, its page, level and page-local origin, and its Boundary cells.</summary>
    // GPU-RECORD: ProbeBrickRecord Shaders/Library/GlobalIllumination/GlobalIlluminationRecords.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct ProbeBrickRecord
    {
        // First ProbeSources entry: probe p, source i at sourceBase + p * N + i.
        public uint sourceBase;
        // Bits 0-11 page slot, 12-14 level, 15-29 origin index cell (3 x 5 bits), 30 set when a cell has a wall (CellWallRecord).
        public uint packed;
        // Bit c of (boundaryHigh:boundaryLow) set: cell c (BrickLayout cell order) is Boundary.
        public uint boundaryLow;
        public uint boundaryHigh;

        public const uint WallsBit = 1u << 30;

        public static uint Pack(int pageSlot, int level, int originX, int originY, int originZ)
            => (uint)pageSlot & 0xFFFu | ((uint)level & 7u) << 12 | ((uint)originX & 31u) << 15 | ((uint)originY & 31u) << 20 | ((uint)originZ & 31u) << 25;
    }

    /// <summary>
    /// One gather source of a probe: what it reads (ProbeSourceReference) and the rays it stands for, their count (bits 0-9,
    /// less one) and their mean direction as an octahedral unit vector (bits 10-25) and its length (bits 26-31), which is below
    /// one when the rays spread. The rays' radiance moments are then count x radiance x (1, mean direction).
    /// </summary>
    // GPU-RECORD: ProbeSourceRecord Shaders/Library/GlobalIllumination/GlobalIlluminationRecords.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct ProbeSourceRecord
    {
        public uint reference;
        public uint rays;

        /// <param name="directionSum">The sum of the rays' unit directions.</param>
        public static ProbeSourceRecord Create(uint reference, int rayCount, Vector3 directionSum)
        {
            float length = directionSum.Length();
            Vector2 octahedral = length > 1e-6f ? Octahedral.Encode(directionSum / length) : Vector2.Zero;
            uint UNorm8(float value) => (uint)Math.Clamp((int)MathF.Round((value * 0.5f + 0.5f) * 255.0f), 0, 255);
            uint spread = (uint)Math.Clamp((int)MathF.Round(length / rayCount * 63.0f), 0, 63);
            return new ProbeSourceRecord
            {
                reference = reference,
                rays = (uint)Math.Clamp(rayCount - 1, 0, 1023) | UNorm8(octahedral.X) << 10 | UNorm8(octahedral.Y) << 18 | spread << 26,
            };
        }

        public int RayCount() => (int)(rays & 1023u) + 1;

        public Vector3 Direction() => Octahedral.Decode(new Vector2(((rays >> 10) & 255u) / 255.0f, ((rays >> 18) & 255u) / 255.0f) * 2.0f - Vector2.One);

        public Vector3 MeanDirection() => Direction() * ((rays >> 26) / 63.0f);
    }

    /// <summary>
    /// The clusters of a page's surfels: coplanar neighbours that see each other, at one of a few sizes (GatherSamples), read by
    /// sources too far away to tell them apart. A page has one record per surfel and, after its runtime slots, one per cluster.
    /// The page's cooked surfels in cluster order form a list, record i holding its entry i, in which every cluster is one
    /// range. The relight averages a cluster's members by area into its radiance.
    /// </summary>
    // GPU-RECORD: SurfelClusterRecord Shaders/Library/GlobalIllumination/GlobalIlluminationRecords.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct SurfelClusterRecord
    {
        // A surfel's record: entry i of the page's list, a page-local surfel. A cluster's: its range of the list, first (bits
        // 0-19) and count (bits 20-31).
        public uint members;
        // The next larger cluster around the surfel or cluster: its index among the page's clusters plus one (bits 0-19, 0: none)
        // and its level (bits 20-21).
        public uint parent;
        // A cluster's mean outgoing radiance (PackedRadiance), written on the GPU.
        public uint radiance;

        public const int MaxMembers = 4095;

        public static uint Range(int first, int count) => (uint)first | (uint)count << 20;
        public static uint Parent(int cluster, int level) => (uint)(cluster + 1) | (uint)level << 20;
        public static int First(uint members) => (int)(members & 0xFFFFFu);
        public static int Count(uint members) => (int)(members >> 20);
        // -1 for none.
        public static int ParentCluster(uint parent) => (int)(parent & 0xFFFFFu) - 1;
        public static int ParentLevel(uint parent) => (int)(parent >> 20);
    }

    /// <summary>
    /// The walls that keep the probes of a cell apart: up to three planes, which cut the cell into parts, and for each part the
    /// probes a receiver in it may read. The depth moments of a probe close to a thin wall cannot tell its two sides.
    /// </summary>
    // GPU-RECORD: CellWallRecord Shaders/Library/GlobalIllumination/GlobalIlluminationRecords.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct CellWallRecord
    {
        // Each plane's octahedral normal (2 x SNorm16) and its distance along the normal from the brick's origin in the brick's
        // probe spacings, as the bits of the float distance + OffsetBias; 0 for an unused plane. The first is used in a cell
        // with walls.
        public uint normal0, offset0;
        public uint normal1, offset1;
        public uint normal2, offset2;
        // Eight bits per part, one per corner of the cell: parts 0-3 and 4-7. A part's bit k is set in front of plane k.
        public uint readableLow, readableHigh;

        public const int MaxPlanes = 3;
        // Above the largest distance within a brick, so a plane's offset is never 0.
        public const float OffsetBias = 16.0f;

        public bool isEmpty => offset0 == 0u;

        /// <param name="offset">The plane's distance along the normal from the brick's origin, in probe spacings.</param>
        public void SetPlane(int index, Vector3 normal, float offset)
        {
            Vector2 octahedral = Octahedral.Encode(normal);
            uint SNorm16(float value) => (uint)(short)Math.Clamp((int)MathF.Round(value * 32767.0f), -32767, 32767) & 0xFFFFu;
            uint packedNormal = SNorm16(octahedral.X) | SNorm16(octahedral.Y) << 16;
            uint packedOffset = (uint)BitConverter.SingleToInt32Bits(offset + OffsetBias);
            switch (index)
            {
                case 0: (normal0, offset0) = (packedNormal, packedOffset); break;
                case 1: (normal1, offset1) = (packedNormal, packedOffset); break;
                case 2: (normal2, offset2) = (packedNormal, packedOffset); break;
                default: throw new ArgumentOutOfRangeException(nameof(index));
            }
        }

        public void SetReadable(ulong readable) => (readableLow, readableHigh) = ((uint)readable, (uint)(readable >> 32));

        /// <summary>
        /// The corners (bit x + 2 y + 4 z) a receiver may read, at a position in probe spacings from the brick's origin.
        /// </summary>
        public uint Readable(Vector3 position)
        {
            if (isEmpty)
            {
                return 0xFFu;
            }
            int part = Front(normal0, offset0, position) + 2 * Front(normal1, offset1, position) + 4 * Front(normal2, offset2, position);
            return ((part < 4 ? readableLow : readableHigh) >> (8 * (part & 3))) & 0xFFu;
        }

        private static int Front(uint normalBits, uint offsetBits, Vector3 position)
        {
            if (offsetBits == 0u)
            {
                return 0;
            }
            Vector3 normal = Octahedral.Decode(new Vector2((short)(normalBits & 0xFFFFu), (short)(normalBits >> 16)) / 32767.0f);
            return Vector3.Dot(normal, position) > BitConverter.Int32BitsToSingle((int)offsetBits) - OffsetBias ? 1 : 0;
        }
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
