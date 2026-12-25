using System;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Component;
using InfinityTech.Core;

namespace InfinityTech.Rendering.LightPipeline
{
    internal struct ShadowAllocatorSettings
    {
        public int cascadeMapResolution;
        // The resolved per-frame local atlas (ShadowAllocator.ResolveLocalAtlasSize).
        public int localAtlasWidth;
        public int localAtlasHeight;
        public float shadowDistance;
        public Vector3 cascadeRatios;
        public int maxLocalLights;
        public int cascadeCount;
        public float cascadeBlendWidth;
        // Texels of filter footprint kept inside each local tile frustum, so filtering never reads past a cube face.
        public int filterGuardTexels;
    }

    internal struct LocalShadowSlice
    {
        public int visibleLightIndex;
        public int recordIndex;
        public int face;
        public int matrixIndex;
        public bool isSpot;
        public bool cachedSampling;
        public bool skipCacheSave;
        public BatchCullingProjectionType projectionType;
        public Vector4 atlasPixelRect;
        public Vector4 atlasUVRect;
        public Matrix4x4 shadowMatrix;
        public Vector4 casterBias;
        public ShadowSplitData splitData;
        // EShadowFilter of the owning record; VSM / EVSM slices get moments.
        public int shadowFilter;
        public float far;
        public bool valid;
    }

    internal static class ShadowPCSSShapeMode
    {
        public const float IsotropicDisk = 0.0f;
        public const float OrientedRect = 1.0f;
        public const float OrientedCapsule = 2.0f;
    }

    // Per local shadow slice data the shaders read (SRV_LocalShadowRects).
    // GPU-RECORD: LocalShadowSlice Shaders/Library/ShadowSampling.hlsl
    [StructLayout(LayoutKind.Sequential)]
    internal struct LocalShadowSliceGPU
    {
        // xy = atlas UV origin, zw = atlas UV size.
        public Vector4 atlasRect;
        // x, y = m22, m23 of the GPU projection (linear depth from stored depth); z = world texel size at unit depth
        // (perspective) or world texel size (orthographic); w = 1 for orthographic.
        public Vector4 depthParams;
        // x = 1 / far: normalizes linear depth for VSM / EVSM moments; y = virtual-apex offset behind the emitter plane.
        public Vector4 momentParams;
        // xyz = origin used to select cube faces; w = PCSS effective emitter size (enables Line/Tube/Rect/Disk/Sphere).
        public Vector4 shadowOriginSize;
        // xy = unit slice view-XY direction of emitter U axis; z = half-extent along U; w = ShadowPCSSShapeMode.
        public Vector4 emitterAxisU;
        // xy = unit slice view-XY direction of emitter V axis; z = half-extent along V; w = |m11| / max(|m00|, 1e-6).
        public Vector4 emitterAxisV;
    }

    internal struct CascadeShadowSlice
    {
        public int cullingSplitIndex;
        public Matrix4x4 cullingMatrix;
        public Matrix4x4 shadowMatrix;
        public Vector4 atlasPixelRect;
        public Vector4 atlasUVRect;
        public Vector4 casterBias;
        public ShadowSplitData splitData;
        public bool valid;
    }

    /// <summary>
    /// Cascades: up to 4 tiles in a 2x2 atlas for the first shadowed directional light. Local atlas: point, sphere,
    /// line and tube lights take 6 cube faces; cone, pyramid and box spots, rects and disks one tile. Every local
    /// frustum is built here (not by Unity's light-type helpers) so every shape shadows the same way, and its culling
    /// planes go to CullShadowCasters. Writes atlas / matrix indices back into LightRecord before the GPU upload.
    /// </summary>
    internal sealed partial class ShadowAllocator
    {
        public const int CascadeCount = 4;
        internal static readonly Vector3 DefaultCascadeRatios = new Vector3(0.067f, 0.2f, 0.467f);
        // Rect and disk shadows cover a 120 degree cone in front of the emitter.
        internal const float PlanarShadowFieldOfView = 120.0f;

        // Split ratios must be strictly increasing inside (0, 1). The RP Asset keeps them ordered in OnValidate;
        // a script that writes an invalid value fails at record time instead of rendering unordered cascades.
        internal static Vector3 ValidateCascadeRatios(Vector3 ratios)
        {
            bool valid = ratios.x > 0.0f && ratios.y > ratios.x && ratios.z > ratios.y && ratios.z < 1.0f;
            if (!valid)
                throw new ArgumentOutOfRangeException(nameof(ratios), $"InfinityRP: cascade split ratios {ratios} must be strictly increasing inside (0, 1).");
            return ratios;
        }

        public int CascadeVisibleLightIndex { get; private set; } = -1;
        public int CascadeRecordIndex { get; private set; } = -1;
        public int CascadeAllocatedCount
        {
            get;
            private set;
        }
        // Cascades requested by the asset (1-4); slices past it stay invalid.
        public int ActiveCascadeCount { get; private set; } = CascadeCount;
        public Vector4 CascadeSplitDistances
        {
            get;
            private set;
        }
        public readonly CascadeShadowSlice[] CascadeSlices = new CascadeShadowSlice[CascadeCount];
        public readonly Matrix4x4[] CascadeMatrices = new Matrix4x4[CascadeCount];
        public readonly Vector4[] CascadeSpheres = new Vector4[CascadeCount];
        // x = world texel size, y, z = m22, m23 of the GPU projection, w = blend width (fraction of the cascade).
        public readonly Vector4[] CascadeParams = new Vector4[CascadeCount];

        // Shadow filter of the cascaded light (EShadowFilter), -1 without one.
        public int CascadeShadowFilter { get; private set; } = -1;
        public bool CascadeUsesMoments => CascadeAllocatedCount > 0 && UsesMoments(CascadeShadowFilter);
        // Valid local slices whose light filters with VSM / EVSM.
        public int LocalMomentSliceCount
        {
            get;
            private set;
        }

        public static bool UsesMoments(int shadowFilter) => shadowFilter == (int)EShadowFilter.VSM || shadowFilter == (int)EShadowFilter.EVSM;

        public int LocalSliceCount
        {
            get;
            private set;
        }
        public int LocalMinTileResolution { get; private set; }
        public int LocalMaxTileResolution { get; private set; }
        public float LocalAtlasOccupancy { get; private set; }
        public int LocalDowngradedLightCount { get; private set; }
        public int LocalDroppedLightCount { get; private set; }
        public int LocalTileCount1024 { get; private set; }
        public int LocalTileCount512 { get; private set; }
        public int LocalTileCount256 { get; private set; }
        public int LocalTileCount128OrSmaller { get; private set; }

        private readonly ShadowAtlasLayout m_FrameLayout = new ShadowAtlasLayout();
        private readonly ShadowResolutionHistory m_ResolutionHistory = new ShadowResolutionHistory();
        public LocalShadowSlice[] LocalSlices = Array.Empty<LocalShadowSlice>();
        public Matrix4x4[] LocalMatrices = Array.Empty<Matrix4x4>();
        public LocalShadowSliceGPU[] LocalGPU = Array.Empty<LocalShadowSliceGPU>();

        public void Reset()
        {
            CascadeVisibleLightIndex = -1;
            CascadeRecordIndex = -1;
            CascadeAllocatedCount = 0;
            CascadeSplitDistances = Vector4.zero;
            CascadeShadowFilter = -1;
            LocalSliceCount = 0;
            LocalMomentSliceCount = 0;
            LocalAtlasOccupancy = 0f;
            LocalDowngradedLightCount = 0;
            LocalDroppedLightCount = 0;
            LocalTileCount1024 = 0;
            LocalTileCount512 = 0;
            LocalTileCount256 = 0;
            LocalTileCount128OrSmaller = 0;
            m_FrameLayout.Reset();
            for (int i = 0; i < CascadeCount; ++i)
            {
                CascadeSlices[i] = default;
                CascadeMatrices[i] = Matrix4x4.identity;
                CascadeSpheres[i] = Vector4.zero;
                CascadeParams[i] = Vector4.zero;
            }
        }

        // Each dimension snaps down to a power of two of at least 64; a height of 0 makes the atlas square.
        internal static void ResolveLocalAtlasSize(int requestedWidth, int requestedHeight, out int width, out int height)
        {
            width = ShadowAtlasLayout.PreviousPowerOfTwo(math.max(64, requestedWidth));
            height = requestedHeight > 0 ? ShadowAtlasLayout.PreviousPowerOfTwo(math.max(64, requestedHeight)) : width;
        }

        // Tile tiers follow the shorter side, so a 2:1 atlas holds twice the tiles of its square side at the same tiers.
        internal static void ResolveLocalTileBounds(int atlasWidth, int atlasHeight, out int minTileResolution, out int maxTileResolution)
        {
            int clampedAtlas = math.min(atlasWidth, atlasHeight);
            int floorBound = Mathf.Min(64, clampedAtlas);
            minTileResolution = ShadowAtlasLayout.ClampPowerOfTwo(Mathf.Max(floorBound, clampedAtlas / 16), floorBound, Mathf.Max(floorBound, clampedAtlas / 4));
            maxTileResolution = ShadowAtlasLayout.ClampPowerOfTwo(Mathf.Max(minTileResolution, clampedAtlas / 2), minTileResolution, clampedAtlas);
        }

        public void Allocate(
            NativeList<LightRecord> records,
            in CullingResults cullingResults,
            InfinityAdditionalLightData[] additionalData,
            Camera camera,
            in ShadowAllocatorSettings settings, MeshWorld meshWorld, MeshPassId shadowPass, int frame, double realtime, LocalShadowCache shadowCache = null)
        {
            if (camera == null)
            {
                throw new ArgumentNullException(nameof(camera));
            }
            if (meshWorld == null)
            {
                throw new ArgumentNullException(nameof(meshWorld));
            }
            Reset();

            int cascadeRes = math.max(1, settings.cascadeMapResolution);
            int atlasWidth = settings.localAtlasWidth;
            int atlasHeight = settings.localAtlasHeight;
            ResolveLocalTileBounds(atlasWidth, atlasHeight, out int minTileResolution, out int maxTileResolution);
            LocalMinTileResolution = minTileResolution;
            LocalMaxTileResolution = maxTileResolution;
            m_FrameLayout.Configure(atlasWidth, atlasHeight, minTileResolution, maxTileResolution);
            int maxLocalLights = math.max(1, settings.maxLocalLights);
            Vector3 cameraPosition = camera != null ? camera.transform.position : Vector3.zero;
            ActiveCascadeCount = settings.cascadeCount > 0 ? math.clamp(settings.cascadeCount, 1, CascadeCount) : 0;
            // Opened before any early return: a frame that grants no local tile still ends what this camera's lights held.
            ulong cameraId = UnityEntityId.ToUInt64(camera);
            ShadowResolutionHistory.Allocation allocation = m_ResolutionHistory.BeginAllocation(cameraId, frame);

            if (settings.shadowDistance <= 0)
            {
                return;
            }

            using (LightCpuMarkers.s_CollectCasters.Auto())
            {
                m_MeshCasters.Collect(meshWorld, shadowPass, frame);
            }

            using (LightCpuMarkers.s_FitCascade.Auto())
            {
                AllocateCascade(records, cullingResults, camera, settings, cascadeRes);
            }
            using (LightCpuMarkers.s_AllocateLocal.Auto())
            {
                AllocateLocal(records, cullingResults, additionalData, camera, cameraId, allocation, cameraPosition, settings, atlasWidth, atlasHeight, minTileResolution, maxTileResolution, maxLocalLights, frame, realtime, shadowCache);
            }
        }

        // Local shadow budget, in descending score (record order on ties). Admission first: each candidate takes a
        // minTileResolution tile while the light count and the atlas area allow, so a light is dropped only when even the
        // smallest tiles do not fit. Then upgrades: each admitted light takes the largest power-of-two tier up to its
        // desired one whose extra area still fits; a light that cannot reach its tier does not stop later ones.
        private readonly struct ShadowBudgetComparer : System.Collections.Generic.IComparer<int>
        {
            private readonly NativeArray<float> m_Scores;
            private readonly NativeArray<int> m_Records;
            internal ShadowBudgetComparer(NativeArray<float> scores, NativeArray<int> records)
            {
                m_Scores = scores;
                m_Records = records;
            }
            public int Compare(int a, int b)
            {
                int cmp = m_Scores[b].CompareTo(m_Scores[a]);
                return cmp != 0 ? cmp : m_Records[a].CompareTo(m_Records[b]);
            }
        }

        private readonly struct ShadowTierPackComparer : System.Collections.Generic.IComparer<int>
        {
            private readonly NativeArray<int> m_Resolutions;
            private readonly NativeArray<int> m_Indices;
            internal ShadowTierPackComparer(NativeArray<int> resolutions, NativeArray<int> indices)
            {
                m_Resolutions = resolutions;
                m_Indices = indices;
            }
            public int Compare(int a, int b)
            {
                int cmp = m_Resolutions[b].CompareTo(m_Resolutions[a]);
                return cmp != 0 ? cmp : m_Indices[a].CompareTo(m_Indices[b]);
            }
        }

        internal static int SelectWithinBudget(NativeArray<float> scores, NativeArray<int> recordIndices, NativeArray<int> faceCounts, int maxLocalLights, int tileBudget,
            NativeArray<int> acceptedRecords, int count, out int tilesUsed, out int dropped)
        {
            using var desired = new NativeArray<int>(math.max(1, count), Allocator.Temp);
            using var acceptedRes = new NativeArray<int>(math.max(1, acceptedRecords.Length), Allocator.Temp);
            var writableDesired = desired;
            for (int i = 0; i < count; ++i)
                writableDesired[i] = 1;
            int accepted = SelectWithinVariableBudget(scores, recordIndices, faceCounts, desired, maxLocalLights, tileBudget, 1,
                acceptedRecords, acceptedRes, count, out long texelsUsed, out _, out dropped);
            tilesUsed = (int)texelsUsed;
            return accepted;
        }

        internal static int SelectWithinVariableBudget(
            NativeArray<float> scores,
            NativeArray<int> recordIndices,
            NativeArray<int> faceCounts,
            NativeArray<int> desiredResolutions,
            int maxLocalLights,
            long totalAtlasTexels,
            int minTileResolution,
            NativeArray<int> acceptedRecords,
            NativeArray<int> acceptedResolutions,
            int count,
            out long texelsUsed,
            out int downgraded,
            out int dropped)
        {
            texelsUsed = 0;
            downgraded = 0;
            dropped = 0;
            if (count <= 0 || maxLocalLights <= 0 || totalAtlasTexels <= 0 || acceptedRecords.Length == 0)
                return 0;

            using var order = new NativeArray<int>(count, Allocator.Temp);
            var writableOrder = order;
            for (int i = 0; i < count; ++i)
                writableOrder[i] = i;
            order.Sort(new ShadowBudgetComparer(scores, recordIndices));

            using var admitted = new NativeArray<int>(math.min(count, acceptedRecords.Length), Allocator.Temp);
            var writableAdmitted = admitted;
            long minTileTexels = (long)minTileResolution * minTileResolution;
            long remaining = totalAtlasTexels;
            int accepted = 0;
            for (int o = 0; o < count; ++o)
            {
                int candidate = order[o];
                long cost = math.max(1, faceCounts[candidate]) * minTileTexels;
                if (accepted >= maxLocalLights || accepted >= admitted.Length || cost > remaining)
                {
                    dropped++;
                    continue;
                }
                writableAdmitted[accepted++] = candidate;
                remaining -= cost;
            }

            for (int a = 0; a < accepted; ++a)
            {
                int candidate = admitted[a];
                int faces = math.max(1, faceCounts[candidate]);
                int desired = math.max(minTileResolution, desiredResolutions[candidate]);
                int assigned = desired;
                while (assigned > minTileResolution && faces * ((long)assigned * assigned - minTileTexels) > remaining)
                    assigned >>= 1;
                if (assigned < desired)
                    downgraded++;

                remaining -= faces * ((long)assigned * assigned - minTileTexels);
                acceptedRecords[a] = recordIndices[candidate];
                acceptedResolutions[a] = assigned;
            }
            texelsUsed = totalAtlasTexels - remaining;
            return accepted;
        }

        // cos(45°): the half angle past which a spot's reference plane stops approaching the light.
        private const float ReferenceCosine = 0.70710678f;

        // The world-space half extent a local shadow tile must resolve. A spot's perspective tile spans 2·h·tan(half angle) at
        // axial distance h, so the reference plane sits at range·cos(half angle) up to 45° (the cone's end cap, where the
        // half width is range·sin) and stays at range·cos(45°) beyond: wider cones then grow with tan, as their projection
        // does over a receiver at a fixed distance, instead of with sin, which undercounts them by 1/cos(half angle).
        internal static float ProjectedExtent(in LightRecord record)
        {
            float range = math.max(record.positionRange.w, 0.1f);
            int flags = record.flags;
            if ((flags & LightRecordFlags.SpotBox) != 0)
            {
                return math.max(0.25f, math.max(record.area.x, record.area.y));
            }
            if ((flags & LightRecordFlags.SpotCone) != 0)
            {
                float cosineHalfAngle = math.clamp(record.forward.w, 1e-4f, 0.9999f);
                float tangentHalfAngle = math.sqrt(1f - cosineHalfAngle * cosineHalfAngle) / cosineHalfAngle;
                return math.max(0.25f, range * math.max(cosineHalfAngle, ReferenceCosine) * tangentHalfAngle);
            }
            if ((flags & LightRecordFlags.SpotPyramid) != 0)
            {
                float tangentHalfAngle = math.max(record.area.x, record.area.y);
                float cosineHalfAngle = math.rsqrt(1f + tangentHalfAngle * tangentHalfAngle);
                return math.max(0.25f, range * math.max(cosineHalfAngle, ReferenceCosine) * tangentHalfAngle);
            }
            if ((flags & LightRecordFlags.Planar) != 0)
            {
                float emitterSize = record.area.x > 0 && record.area.y > 0 ? math.max(record.area.x, record.area.y) : record.shape.x * 2f;
                return math.max(emitterSize, range * 0.75f);
            }
            return range;
        }

        private static float ComputeProjectedPixels(in LightRecord record, Camera camera, float distance, int minTileResolution, int localRes)
        {
            float extent = ProjectedExtent(record);
            float screenHeight = camera != null ? math.max(1f, camera.pixelHeight) : 1080f;
            float projScale = 1.7320508f;
            float coverage = 1f;
            if (camera != null)
            {
                if (camera.orthographic)
                    coverage = extent / math.max(0.1f, camera.orthographicSize);
                else
                {
                    projScale = 1.0f / math.max(0.1f, math.tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad));
                    coverage = (extent / math.max(distance, 0.1f)) * (projScale * 0.5f);
                }
            }
            else
            {
                coverage = (extent / math.max(distance, 0.1f)) * (projScale * 0.5f);
            }
            return math.clamp(coverage * screenHeight, minTileResolution, localRes);
        }

        private static readonly Plane[] s_CullingPlanes = new Plane[6];

        private void AllocateLocal(
            NativeList<LightRecord> records,
            in CullingResults cullingResults,
            InfinityAdditionalLightData[] additionalData,
            Camera camera, ulong cameraId, in ShadowResolutionHistory.Allocation allocation, Vector3 cameraPosition,
            in ShadowAllocatorSettings settings,
            int atlasWidth,
            int atlasHeight,
            int minTileResolution,
            int maxTileResolution,
            int maxLocalLights, int frame, double realtime, LocalShadowCache shadowCache)
        {
            // A cached record's sampling occupies up to six entries at recordIndex * MaxLocalFaces; cachedFaces holds their
            // count, 0 when the record is not served from the cache. Both live until this call returns (AGENTS R17).
            var cachedSampling = new NativeArray<LocalShadowCache.SamplingState>(math.max(1, records.Length * MaxLocalFaces), Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var cachedFaces = new NativeArray<int>(math.max(1, records.Length), Allocator.Temp);
            // Tile tiers and the cube cap read the shorter side; atlas UVs read each dimension.
            int localRes = math.min(atlasWidth, atlasHeight);
            ulong sceneMask = CameraSceneCulling.Mask(camera);
            if (shadowCache != null)
                for (int i = 0; i < records.Length; ++i)
                {
                    var record = records[i];
                    if (record.IsDirectional || record.visibleLightIndex < 0)
                    {
                        continue;
                    }
                    Light light = cullingResults.visibleLights[record.visibleLightIndex].light;
                    InfinityAdditionalLightData additionalLightData = additionalData[record.visibleLightIndex];
                    if (light != null && light.shadows != LightShadows.None
                        && additionalLightData != null
                        && additionalLightData.shadowUpdateMode != EShadowUpdateMode.EveryFrame)
                        cachedFaces[i] = shadowCache.ResolveSampling(UnityEntityId.ToUInt64(light), sceneMask, additionalLightData.shadowCacheVersion, frame,
                            cachedSampling.AsSpan().Slice(i * MaxLocalFaces, MaxLocalFaces));
                }

            // A candidate's shadow distance and distance fade (fade 0 for a record that is not a candidate). Live until this
            // call returns.
            var candidateDistances = new NativeArray<float>(math.max(1, records.Length), Allocator.Temp);
            var candidateFades = new NativeArray<float>(math.max(1, records.Length), Allocator.Temp);
            int candidateCount = 0;
            for (int i = 0; i < records.Length; ++i)
            {
                LightRecord record = records[i];
                InfinityAdditionalLightData additionalLightData = record.visibleLightIndex >= 0 ? additionalData[record.visibleLightIndex] : null;
                float shadowDistance = InfinityAdditionalLightData.ResolveShadowDistance(additionalLightData, settings.shadowDistance);
                float fade = ShadowDistanceFade(record, cameraPosition, shadowDistance);
                if (fade > 0.0f && (cachedFaces[i] != 0 || IsLocalShadowCandidate(record, cullingResults, camera, minTileResolution, settings.filterGuardTexels)))
                {
                    candidateDistances[i] = shadowDistance;
                    candidateFades[i] = fade;
                    candidateCount++;
                }
            }

            var scores = new NativeArray<float>(math.max(1, candidateCount), Allocator.Temp);
            var recordIndices = new NativeArray<int>(math.max(1, candidateCount), Allocator.Temp);
            var desiredResolutions = new NativeArray<int>(math.max(1, candidateCount), Allocator.Temp);
            var requestedResolutions = new NativeArray<int>(math.max(1, candidateCount), Allocator.Temp);
            var faceCounts = new NativeArray<int>(math.max(1, candidateCount), Allocator.Temp);
            var lightIds = new NativeArray<ulong>(math.max(1, candidateCount), Allocator.Temp);
            int write = 0;
            for (int i = 0; i < records.Length; ++i)
            {
                float fade = candidateFades[i];
                if (fade <= 0.0f)
                {
                    continue;
                }

                LightRecord record = records[i];
                VisibleLight visible = cullingResults.visibleLights[record.visibleLightIndex];
                ulong lightId = UnityEntityId.ToUInt64(visible.light);
                Vector3 lightPosition = visible.localToWorldMatrix.GetColumn(3);
                float distance = math.max(0.01f, Vector3.Distance(cameraPosition, lightPosition));
                // Luminance-aware visual priority over distance, faded with the shadow; single-tile shapes win ties
                // against six-face shapes.
                int faces = FaceCount(cachedFaces[i], record);
                float luminance = math.max(0.1f, visible.finalColor.r * 0.2126f + visible.finalColor.g * 0.7152f + visible.finalColor.b * 0.0722f);
                float score = visible.light.shadowStrength * math.sqrt(luminance) / distance;
                if (faces == 1)
                {
                    score += 1e-4f;
                }

                int desiredRes;
                if (cachedFaces[i] != 0)
                {
                    LocalShadowCache.SamplingState cachedFirst = cachedSampling[i * MaxLocalFaces];
                    int rawCachedRes = cachedFirst.tileResolution > 0 ? cachedFirst.tileResolution : (int)cachedFirst.slice.atlasPixelRect.z;
                    int cachedTileRes = ShadowAtlasLayout.PreviousPowerOfTwo(math.max(minTileResolution, rawCachedRes));
                    desiredRes = ShadowResolutionHistory.CapResolutionForFaceCount(math.min(maxTileResolution, cachedTileRes), minTileResolution, localRes, faces);
                }
                else
                {
                    float projectedPixels = ComputeProjectedPixels(record, camera, distance, minTileResolution, localRes);
                    desiredRes = m_ResolutionHistory.Resolve(lightId, cameraId, projectedPixels, faces,
                        minTileResolution, maxTileResolution, localRes, realtime, frame);
                }
                requestedResolutions[write] = desiredRes;
                desiredRes = m_ResolutionHistory.CapUpgrade(lightId, cameraId, allocation, desiredRes, realtime, out bool incumbent);

                scores[write] = score * fade * (incumbent ? ShadowResolutionHistory.IncumbentScoreBias : 1.0f);
                recordIndices[write] = i;
                faceCounts[write] = faces;
                desiredResolutions[write] = desiredRes;
                lightIds[write] = lightId;
                write++;
            }

            int acceptedCapacity = math.max(1, math.min(maxLocalLights, write));
            var acceptedRecords = new NativeArray<int>(acceptedCapacity, Allocator.Temp);
            var acceptedResolutions = new NativeArray<int>(acceptedCapacity, Allocator.Temp);
            int accepted = SelectWithinVariableBudget(scores, recordIndices, faceCounts, desiredResolutions, maxLocalLights, m_FrameLayout.TotalTexels,
                minTileResolution, acceptedRecords, acceptedResolutions, write, out _, out _, out int droppedLights);
            LocalDroppedLightCount = droppedLights;
            // The tile each record finally packed at, 0 when it got none.
            var packedResolutions = new NativeArray<int>(math.max(1, records.Length), Allocator.Temp);

            // Pack descending by assigned tile resolution so power-of-two quadtree packing incurs zero fragmentation.
            using var packOrder = new NativeArray<int>(math.max(1, accepted), Allocator.Temp);
            var writablePackOrder = packOrder;
            for (int a = 0; a < accepted; ++a)
                writablePackOrder[a] = a;
            if (accepted > 1)
                packOrder.GetSubArray(0, accepted).Sort(new ShadowTierPackComparer(acceptedResolutions, acceptedRecords));

            int maxRequiredSlices = 0;
            for (int a = 0; a < accepted; ++a)
                maxRequiredSlices += FaceCount(cachedFaces[acceptedRecords[a]], records[acceptedRecords[a]]);
            EnsureLocalCapacity(math.max(1, maxRequiredSlices));

            LocalSliceCount = 0;
            int nextSlice = 0;
            float guard = math.max(0, settings.filterGuardTexels);
            for (int p = 0; p < accepted; ++p)
            {
                int a = packOrder[p];
                int recordIndex = acceptedRecords[a];
                int tileResolution = acceptedResolutions[a];
                LightRecord record = records[recordIndex];
                int faces = FaceCount(cachedFaces[recordIndex], record);
                int visibleIndex = record.visibleLightIndex;
                Light light = cullingResults.visibleLights[visibleIndex].light;

                // Only OnDemand lights reuse frozen geometry/depth directly when resolution matches; downgraded OnDemand
                // lights render a temporary frame tile with skipCacheSave so the cached snapshot stays intact.
                InfinityAdditionalLightData sliceExt = additionalData[visibleIndex];
                bool isOnDemand = sliceExt != null && sliceExt.shadowUpdateMode == EShadowUpdateMode.OnDemand;
                LocalShadowCache.SamplingState firstCached = cachedSampling[recordIndex * MaxLocalFaces];
                int cachedProductionRes = firstCached.tileResolution > 0 ? firstCached.tileResolution : (int)firstCached.slice.atlasPixelRect.z;
                bool useCached = isOnDemand && cachedFaces[recordIndex] != 0 && cachedProductionRes == tileResolution;
                if (!useCached && cachedFaces[recordIndex] != 0)
                {
                    faces = LightRecordPack.LocalShadowSliceCount(record);
                }

                // Allocate all faces cleanly (if a quadtree boundary prevents allocation, step down or roll back this light).
                bool allocatedAll = true;
                while (true)
                {
                    allocatedAll = true;
                    EnsureLocalCapacity(math.max(1, nextSlice + faces));
                    for (int face = 0; face < faces; ++face)
                    {
                        if (!m_FrameLayout.TryAllocate(tileResolution, out int handle, out Vector4 pixelRect))
                        {
                            for (int undo = 0; undo < face; ++undo)
                                m_FrameLayout.Free((int)LocalSlices[nextSlice + undo].matrixIndex);
                            allocatedAll = false;
                            break;
                        }
                        // Temporarily stash layout handle in matrixIndex until slices are populated below.
                        LocalSlices[nextSlice + face].matrixIndex = handle;
                        LocalSlices[nextSlice + face].atlasPixelRect = pixelRect;
                    }
                    if (allocatedAll || tileResolution <= minTileResolution)
                        break;
                    tileResolution >>= 1;
                    useCached = false;
                    faces = LightRecordPack.LocalShadowSliceCount(record);
                }
                if (!allocatedAll)
                {
                    LocalDroppedLightCount++;
                    continue;
                }
                packedResolutions[recordIndex] = tileResolution;

                int firstSlice = nextSlice;
                if (useCached)
                    shadowCache.PinSampling(UnityEntityId.ToUInt64(light), sceneMask, faces, frame);

                for (int face = 0; face < faces; ++face)
                {
                    int slice = nextSlice + face;
                    Vector4 pixelRect = LocalSlices[slice].atlasPixelRect;
                    LocalShadowSlice local = default;
                    local.visibleLightIndex = visibleIndex;
                    local.recordIndex = recordIndex;
                    local.face = face;
                    local.matrixIndex = slice;
                    local.isSpot = faces == 1;
                    local.skipCacheSave = isOnDemand && cachedFaces[recordIndex] != 0 && !useCached;
                    local.shadowFilter = record.shadowFilter;
                    local.atlasPixelRect = pixelRect;
                    local.atlasUVRect = new Vector4(pixelRect.x / atlasWidth, pixelRect.y / atlasHeight, pixelRect.z / atlasWidth, pixelRect.w / atlasHeight);

                    LocalShadowViewProjection frustum = LocalShadowFrustum(record, light, face, tileResolution, guard);
                    local.projectionType = frustum.orthographic ? BatchCullingProjectionType.Orthographic : BatchCullingProjectionType.Perspective;
                    local.valid = frustum.valid;
                    local.shadowMatrix = Matrix4x4.identity;
                    var gpu = new LocalShadowSliceGPU
                    {
                        atlasRect = local.atlasUVRect,
                        depthParams = new Vector4(0, 1, 1, 0),
                        momentParams = new Vector4(1, 0, 0, 0),
                        emitterAxisU = new Vector4(1, 0, 0, ShadowPCSSShapeMode.IsotropicDisk),
                        emitterAxisV = new Vector4(0, 1, 0, 1)
                    };
                    if (frustum.valid)
                    {
                        Matrix4x4 gpuProjection = GL.GetGPUProjectionMatrix(frustum.projection, true);
                        local.shadowMatrix = gpuProjection * frustum.view;
                        float texelSize = 2f / (Mathf.Abs(frustum.projection.m00) * tileResolution);
                        local.casterBias = new Vector4(-light.shadowBias * texelSize, -light.shadowNormalBias * texelSize, 0, 0);
                        local.splitData = CullingSplit(frustum.projection * frustum.view, frustum.near);
                        gpu.depthParams = new Vector4(gpuProjection.m22, gpuProjection.m23, texelSize, frustum.orthographic ? 1 : 0);
                        gpu.momentParams = new Vector4(1.0f / math.max(frustum.far, 1e-4f), frustum.apexOffset, 0, 0);
                        local.far = frustum.far;
                    }

                    PackEmitterShadowShape(record, frustum, out gpu.shadowOriginSize, out gpu.emitterAxisU, out gpu.emitterAxisV);
                    if (useCached)
                    {
                        var snapshot = cachedSampling[recordIndex * MaxLocalFaces + face];
                        local.cachedSampling = true;
                        // Keep this camera's atlas layout and light record identity; depth geometry is the production's.
                        Matrix4x4 matrix = snapshot.slice.shadowMatrix;
                        local.shadowMatrix = matrix;
                        local.casterBias = snapshot.slice.casterBias;
                        local.splitData = snapshot.slice.splitData;
                        local.projectionType = snapshot.slice.projectionType;
                        local.far = snapshot.slice.far;
                        local.valid = snapshot.slice.valid;
                        Vector4 atlasRect = gpu.atlasRect;
                        gpu = snapshot.gpu;
                        gpu.atlasRect = atlasRect;
                    }
                    if (local.valid && UsesMoments(local.shadowFilter))
                    {
                        LocalMomentSliceCount++;
                    }
                    if (tileResolution >= 1024)
                        LocalTileCount1024++;
                    else if (tileResolution >= 512)
                        LocalTileCount512++;
                    else if (tileResolution >= 256)
                        LocalTileCount256++;
                    else
                        LocalTileCount128OrSmaller++;

                    LocalSlices[slice] = local;
                    LocalMatrices[slice] = local.shadowMatrix;
                    LocalGPU[slice] = gpu;
                }

                record.shadowAtlasRect = LocalSlices[firstSlice].atlasUVRect;
                record.shadowMatrixIndex = firstSlice;
                record.shadowSliceCount = faces;
                record.misc.y = candidateFades[recordIndex];
                record.misc.w = candidateDistances[recordIndex];
                record.flags |= LightRecordFlags.EnableShadow;
                records[recordIndex] = record;
                nextSlice += faces;
            }

            // Count against the desired tier before the temporary upgrade cap; a light with no packed tile is dropped.
            int downgradedLights = 0;
            for (int c = 0; c < write; ++c)
            {
                int packed = packedResolutions[recordIndices[c]];
                if (IsPackedBelowDesiredTier(packed, requestedResolutions[c]))
                {
                    downgradedLights++;
                }
                m_ResolutionHistory.CommitAssigned(lightIds[c], cameraId, allocation, packed, realtime, frame);
            }
            LocalDowngradedLightCount = downgradedLights;

            LocalSliceCount = nextSlice;
            LocalAtlasOccupancy = m_FrameLayout.Occupancy;
            scores.Dispose();
            recordIndices.Dispose();
            desiredResolutions.Dispose();
            requestedResolutions.Dispose();
            faceCounts.Dispose();
            lightIds.Dispose();
            acceptedRecords.Dispose();
            acceptedResolutions.Dispose();
            packedResolutions.Dispose();
            candidateFades.Dispose();
            candidateDistances.Dispose();
            cachedFaces.Dispose();
            cachedSampling.Dispose();
        }

        private const int MaxLocalFaces = 6;

        private static int FaceCount(int cachedFaceCount, in LightRecord record)
            => cachedFaceCount != 0 ? cachedFaceCount : LightRecordPack.LocalShadowSliceCount(record);

        internal static bool IsPackedBelowDesiredTier(int packedResolution, int desiredResolution)
            => packedResolution > 0 && packedResolution < desiredResolution;

        // 1 while the light's nearest point is within 90% of its shadow distance (InfinityAdditionalLightData.ResolveShadowDistance),
        // falling linearly to 0 at the distance, so a light leaving it fades instead of popping. MixBakedAndRealtimeShadow joins
        // it with the receiver's view-depth fade against the same distance (LightRecord.misc.w). 0 excludes the light.
        // Without a shadow distance there is nothing to fade by.
        internal static float ShadowDistanceFade(in LightRecord record, Vector3 cameraPosition, float shadowDistance)
        {
            if (shadowDistance <= 0.0f)
            {
                return 1.0f;
            }
            Vector3 lightPosition = new Vector3(record.positionRange.x, record.positionRange.y, record.positionRange.z);
            float nearest = Vector3.Distance(cameraPosition, lightPosition) - math.max(0.0f, record.positionRange.w);
            return math.saturate((shadowDistance - nearest) / (0.1f * shadowDistance));
        }

        private bool IsLocalShadowCandidate(in LightRecord record, in CullingResults cullingResults, Camera camera, int tileResolution, float guardTexels)
        {
            if (record.IsDirectional || record.visibleLightIndex < 0 || LightRecordPack.LocalShadowSliceCount(record) <= 0)
            {
                return false;
            }
            Light light = cullingResults.visibleLights[record.visibleLightIndex].light;
            return light != null && light.shadows != LightShadows.None && (cullingResults.GetShadowCasterBounds(record.visibleLightIndex, out _)
                || m_MeshCasters.HasLocalCaster(record, light, camera, tileResolution, guardTexels));
        }

        internal struct LocalShadowViewProjection
        {
            public Matrix4x4 view;
            public Matrix4x4 projection;
            public float near;
            public float far;
            public float apexOffset;
            public bool orthographic;
            public bool valid;
        }

        // Projects emitter dimensions into this slice's view XY frame for shape-aware anisotropic PCSS.
        internal static void PackEmitterShadowShape(in LightRecord record, in LocalShadowViewProjection frustum,
            out Vector4 shadowOriginSize, out Vector4 emitterAxisU, out Vector4 emitterAxisV)
        {
            Vector3 origin = new Vector3(record.positionRange.x, record.positionRange.y, record.positionRange.z);
            float texelScaleY = frustum.valid
                ? Mathf.Abs(frustum.projection.m11) / Mathf.Max(Mathf.Abs(frustum.projection.m00), 1e-6f)
                : 1.0f;
            int flags = record.flags;
            bool isPlanar = (flags & LightRecordFlags.Planar) != 0;
            bool isSpot = (flags & (LightRecordFlags.SpotCone | LightRecordFlags.SpotPyramid | LightRecordFlags.SpotBox)) != 0;

            if (isPlanar && !isSpot && record.area.x > 0 && record.area.y > 0)
            {
                Vector3 worldForward = new Vector3(record.forward.x, record.forward.y, record.forward.z);
                Vector3 worldRight = new Vector3(record.right.x, record.right.y, record.right.z);
                Vector3 worldUp = Vector3.Cross(worldForward, worldRight);
                Vector3 viewRight = frustum.valid ? frustum.view.MultiplyVector(worldRight) : Vector3.right;
                Vector3 viewUp = frustum.valid ? frustum.view.MultiplyVector(worldUp) : Vector3.up;
                Vector2 axisU = new Vector2(viewRight.x, viewRight.y);
                Vector2 axisV = new Vector2(viewUp.x, viewUp.y);
                axisU = axisU.sqrMagnitude > 1e-8f ? axisU.normalized : Vector2.right;
                axisV = axisV.sqrMagnitude > 1e-8f ? axisV.normalized : Vector2.up;
                float halfWidth = 0.5f * record.area.x;
                float halfHeight = 0.5f * record.area.y;
                shadowOriginSize = new Vector4(origin.x, origin.y, origin.z, Mathf.Max(halfWidth, halfHeight));
                emitterAxisU = new Vector4(axisU.x, axisU.y, halfWidth, ShadowPCSSShapeMode.OrientedRect);
                emitterAxisV = new Vector4(axisV.x, axisV.y, halfHeight, texelScaleY);
                return;
            }

            if (!isPlanar && !isSpot && record.shape.z > 0)
            {
                Vector3 worldRight = new Vector3(record.right.x, record.right.y, record.right.z);
                Vector3 viewAxis = frustum.valid ? frustum.view.MultiplyVector(worldRight) : Vector3.right;
                float projectedScale = Mathf.Sqrt(viewAxis.x * viewAxis.x + viewAxis.y * viewAxis.y);
                Vector2 axisU = projectedScale > 1e-4f
                    ? new Vector2(viewAxis.x, viewAxis.y) / projectedScale
                    : Vector2.right;
                Vector2 axisV = new Vector2(-axisU.y, axisU.x);
                float halfLength = 0.5f * record.shape.z * projectedScale;
                float radius = Mathf.Max(0.0f, record.shape.x);
                shadowOriginSize = new Vector4(origin.x, origin.y, origin.z, Mathf.Max(radius, halfLength));
                emitterAxisU = new Vector4(axisU.x, axisU.y, halfLength, ShadowPCSSShapeMode.OrientedCapsule);
                emitterAxisV = new Vector4(axisV.x, axisV.y, radius, texelScaleY);
                return;
            }

            float isotropicRadius = Mathf.Max(0.0f, record.shape.x);
            shadowOriginSize = new Vector4(origin.x, origin.y, origin.z, isotropicRadius);
            emitterAxisU = new Vector4(1.0f, 0.0f, isotropicRadius, ShadowPCSSShapeMode.IsotropicDisk);
            emitterAxisV = new Vector4(0.0f, 1.0f, isotropicRadius, texelScaleY);
        }

        // Cube faces in SelectPointShadowFace order: +X, -X, +Y, -Y, +Z, -Z.
        private static readonly Vector3[] s_FaceForward = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        private static readonly Vector3[] s_FaceUp = { Vector3.up, Vector3.up, Vector3.back, Vector3.forward, Vector3.up, Vector3.up };

        // The view and projection of one local shadow tile, built from the record's shape flags.
        internal static LocalShadowViewProjection LocalShadowFrustum(in LightRecord record, Light light, int face, int tileResolution, float guardTexels)
        {
            var frustum = new LocalShadowViewProjection();
            Vector3 position = new Vector3(record.positionRange.x, record.positionRange.y, record.positionRange.z);
            float range = math.max(record.positionRange.w, 0.02f);
            float near = math.clamp(light != null ? light.shadowNearPlane : 0.1f, 0.01f, range * 0.5f);
            Vector3 forward = new Vector3(record.forward.x, record.forward.y, record.forward.z);
            Vector3 right = new Vector3(record.right.x, record.right.y, record.right.z);
            Vector3 up = Vector3.Cross(forward, right);
            // Widen each frustum by the filter footprint so tents and PCSS kernels stay inside the rendered area.
            float guardScale = (tileResolution + 2.0f * guardTexels) / math.max(1.0f, tileResolution);
            int flags = record.flags;

            if ((flags & (LightRecordFlags.SpotCone | LightRecordFlags.SpotPyramid | LightRecordFlags.SpotBox | LightRecordFlags.Planar)) == 0)
            {
                float fov = 2.0f * Mathf.Atan(guardScale) * Mathf.Rad2Deg;
                frustum.view = WorldToView(position, s_FaceForward[face], s_FaceUp[face]);
                frustum.projection = Matrix4x4.Perspective(fov, 1, near, range);
            }
            else if ((flags & LightRecordFlags.SpotCone) != 0)
            {
                float cosOuter = record.forward.w;
                float halfTan = (cosOuter > 0.0f && cosOuter < 1.0f
                    ? Mathf.Sqrt(1.0f - cosOuter * cosOuter) / cosOuter
                    : Mathf.Tan(Mathf.Clamp(light != null ? light.spotAngle : 60, 1, 179) * 0.5f * Mathf.Deg2Rad)) * guardScale;
                float apexOffset = (flags & LightRecordFlags.Planar) != 0 ? math.max(record.shape.y, 0.01f) : 0.0f;
                if (apexOffset > 0.0f)
                {
                    near = apexOffset;
                    frustum.far = range + apexOffset;
                }
                frustum.apexOffset = apexOffset;
                frustum.view = WorldToView(position - forward * apexOffset, forward, up);
                frustum.projection = Matrix4x4.Perspective(2.0f * Mathf.Atan(halfTan) * Mathf.Rad2Deg, 1, near, range + apexOffset);
            }
            else if ((flags & LightRecordFlags.SpotPyramid) != 0)
            {
                float tanX = record.area.x * guardScale, tanY = record.area.y * guardScale;
                frustum.view = WorldToView(position, forward, up);
                frustum.projection = Matrix4x4.Perspective(2.0f * Mathf.Atan(tanY) * Mathf.Rad2Deg, tanX / math.max(tanY, 1e-4f), near, range);
            }
            else if ((flags & LightRecordFlags.SpotBox) != 0)
            {
                float halfW = 0.5f * record.area.x * guardScale, halfH = 0.5f * record.area.y * guardScale;
                frustum.view = WorldToView(position, forward, up);
                frustum.projection = Matrix4x4.Ortho(-halfW, halfW, -halfH, halfH, 0.0f, range);
                frustum.orthographic = true;
                near = 0.0f;
            }
            else
            {
                // Rect or disk: a perspective frustum whose apex sits behind the emitter, so the emitter fills the near
                // plane of a PlanarShadowFieldOfView cone.
                float halfExtent = record.area.x > 0 && record.area.y > 0
                    ? 0.5f * Mathf.Sqrt(record.area.x * record.area.x + record.area.y * record.area.y)
                    : record.shape.x;
                float halfTan = Mathf.Tan(PlanarShadowFieldOfView * 0.5f * Mathf.Deg2Rad);
                float apexOffset = math.max(halfExtent / halfTan, 0.01f);
                frustum.apexOffset = apexOffset;
                frustum.view = WorldToView(position - forward * apexOffset, forward, up);
                near = apexOffset;
                frustum.projection = Matrix4x4.Perspective(2.0f * Mathf.Atan(halfTan * guardScale) * Mathf.Rad2Deg, 1, near, range + apexOffset);
                frustum.far = range + apexOffset;
            }

            if (frustum.far <= 0)
            {
                frustum.far = range;
            }
            frustum.near = near;
            frustum.valid = true;
            return frustum;
        }

        // Unity view space looks down -Z.
        private static Matrix4x4 WorldToView(Vector3 position, Vector3 forward, Vector3 up)
        {
            Matrix4x4 lookAt = Matrix4x4.TRS(position, Quaternion.LookRotation(forward, up), new Vector3(1, 1, -1));
            return lookAt.inverse;
        }

        private static ShadowSplitData CullingSplit(Matrix4x4 cullingMatrix, float near)
        {
            var split = new ShadowSplitData();
            Plane[] planes = s_CullingPlanes;
            GeometryUtility.CalculateFrustumPlanes(cullingMatrix, planes);
            split.cullingPlaneCount = planes.Length;
            for (int i = 0; i < planes.Length; ++i)
            {
                split.SetCullingPlane(i, planes[i]);
            }
            split.cullingMatrix = cullingMatrix;
            split.cullingNearPlane = near;
            return split;
        }

        private static Matrix4x4 MakeShadowMatrix(Matrix4x4 projection, Matrix4x4 view) => GL.GetGPUProjectionMatrix(projection, true) * view;

        private void EnsureLocalCapacity(int sliceCount)
        {
            if (LocalSlices.Length < sliceCount)
            {
                LocalSlices = new LocalShadowSlice[sliceCount];
                LocalMatrices = new Matrix4x4[sliceCount];
                LocalGPU = new LocalShadowSliceGPU[sliceCount];
            }
        }
    }
}
