using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    // A generated surfel in world space with the surface it samples.
    public struct BakeSurfel
    {
        public Vector3 position;
        public Vector3 normal;
        public float radius;
        public Vector3 albedo;
        public Vector3 emission;
        public uint owner;
        // What the material capture evaluates (SurfelCaptureRecord): the owner's interpolated texture coordinate,
        // its texture coordinate units per meter and RGBA8 vertex color at the surfel position.
        public Vector2 uv;
        public float uvDensity;
        public uint vertexColor;
        public PageCoord page;
        // Index within its page, in cell order (after packing).
        public int pageIndex;
        // Four probe references (page-local probe index: brick * 125 + probe, -1 for none) and weights summing to 1.
        public int probe0, probe1, probe2, probe3;
        public Vector4 probeWeights;
        // Sky transfer (L0, L1 y, z, x) of the surfel: (1/pi) integral V max(n.w, 0) Y_i.
        public Vector4 skyTransfer;
    }

    // A brick of one page: level, page-local origin index cell and its 125 probes.
    public sealed class BakeBrick
    {
        public int level;
        public int originX, originY, originZ;
        // Probe world positions, virtual offsets (world), validity, directional depth moments (16 texels each: low byte the
        // mean, high byte the mean square of the hit distance over 2 sqrt3 spacing).
        public readonly Vector3[] probePositions = new Vector3[BrickLayout.ProbesPerBrick];
        public readonly Vector3[] virtualOffsets = new Vector3[BrickLayout.ProbesPerBrick];
        public readonly bool[] valid = new bool[BrickLayout.ProbesPerBrick];
        public readonly ushort[] depth = new ushort[BrickLayout.ProbesPerBrick * 16];
        // Boundary cells: bit c of (high:low).
        public ulong boundaryCells;
        // The walls that keep each cell's probes apart, if any (a cell with walls is Boundary).
        public readonly CellWallRecord[] cellWalls = new CellWallRecord[BrickLayout.CellsPerBrick];
        public bool hasWalls;
        // Gather sources: probe p, source i at p * N + i.
        public ProbeSourceRecord[] sources;
    }

    // A page of the cooked volume.
    public sealed class BakePage
    {
        public PageCoord coord;
        public readonly List<BakeBrick> bricks = new List<BakeBrick>();
        // indexResolution^3 entries: page-local brick index + 1 (0: none), level in bits 20-22, all Fast in bit 23.
        public uint[] index;
        public readonly List<BakeSurfel> surfels = new List<BakeSurfel>();
        public uint[] cellRanges;
        // One record per surfel, then one per cluster (SurfelClusterRecord).
        public SurfelClusterRecord[] clusters;
        public int clusterCount => clusters.Length - surfels.Count;
        // Pages that this page's probe sources reference (dependency d + 1 in a source).
        public readonly List<PageCoord> dependencies = new List<PageCoord>();
        public readonly List<ProbeSeamRecord> seams = new List<ProbeSeamRecord>();
        // Cooked visibility per light (index into BakeScene.lights): one value per surfel, or null for a light without shadows.
        public readonly List<byte[]> visibility = new List<byte[]>();
        // Per light: false when a local light's range does not touch the page; it then has no cooked run.
        public readonly List<bool> lightReaches = new List<bool>();

        public int ResolveDependency(PageCoord other)
        {
            if (other.Equals(coord))
            {
                return 0;
            }
            int index = dependencies.IndexOf(other);
            if (index < 0)
            {
                index = dependencies.Count;
                dependencies.Add(other);
            }
            return index + 1;
        }
    }
}
