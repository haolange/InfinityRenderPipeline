using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using InfinityTech.Component;
using InfinityTech.Core;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The pages the registered volumes cooked at the pipeline's profile, merged into one residency directory: each page's
    /// source (volume, asset, payload page) and its dependencies as directory indices, and each reflection capture with the
    /// directory page that holds it. With the runtime transport producer every cooked page also holds the profile's runtime
    /// surfel slots after its cooked surfels, and the pages <see cref="PageSynthesis"/> synthesizes around the viewers follow
    /// the cooked ones (no source, every surfel a runtime slot, the shared synthesized layout, the neighbours in the directory as
    /// dependencies). Created when the volume table publishes
    /// a new membership. A volume whose asset is missing, invalid, cooked at another profile or claims a page another volume
    /// already holds contributes nothing and is counted; the first registered claimant keeps the page.
    /// </summary>
    internal sealed class GlobalIlluminationDirectory
    {
        public readonly struct Source
        {
            public readonly GlobalIlluminationComponent component;
            public readonly GlobalIlluminationAsset asset;
            public readonly NativeArray<byte> payload;
            // The reach its gather sources were traced to (PayloadHeader.transportDistance).
            public readonly float transportDistance;
            // Per cooked owner (surfel owner o is entry o - 1) the identity ray tracing instances carry for it
            // (SurfelOwner): a cooked owner counts within its volume only.
            public readonly uint[] surfelOwners;

            public Source(GlobalIlluminationComponent component, GlobalIlluminationAsset asset, NativeArray<byte> payload, float transportDistance, uint[] surfelOwners)
            {
                this.surfelOwners = surfelOwners;
                this.component = component;
                this.asset = asset;
                this.payload = payload;
                this.transportDistance = transportDistance;
            }
        }

        public readonly struct PageOrigin
        {
            public readonly int source;
            public readonly int payloadPage;

            public PageOrigin(int source, int payloadPage)
            {
                this.source = source;
                this.payloadPage = payloadPage;
            }
        }

        // A cooked reflection capture: its source, its index in that source's ReflectionCaptures and the page that holds it.
        public readonly struct ReflectionOrigin
        {
            public readonly int source;
            public readonly int capture;
            public readonly int page;

            public ReflectionOrigin(int source, int capture, int page)
            {
                this.source = source;
                this.capture = capture;
                this.page = page;
            }
        }

        public readonly List<Source> sources = new List<Source>();
        public ResidencyPage[] pages = Array.Empty<ResidencyPage>();
        public PageOrigin[] origins = Array.Empty<PageOrigin>();
        // Each directory page's payload entry, read once when the directory is created.
        public PayloadPage[] payloadPages = Array.Empty<PayloadPage>();
        public int[] dependencies = Array.Empty<int>();
        public ReflectionOrigin[] reflections = Array.Empty<ReflectionOrigin>();
        public int pageCount;
        // Pages [0, cookedPageCount) come from sources; the rest are synthesized.
        public int cookedPageCount;
        // Runtime surfel slots per page (0 without the runtime transport producer).
        public int runtimeSurfels;
        public int componentsWithoutAsset;
        public int componentsRejected;

        public static readonly GlobalIlluminationDirectory Empty = new GlobalIlluminationDirectory();

        public bool IsSynthesized(int page) => page >= cookedPageCount;

        public static GlobalIlluminationDirectory Create(IEnumerable<GlobalIlluminationComponent> components, in GlobalIlluminationProfile profile, int runtimeSurfels)
        {
            var directory = new GlobalIlluminationDirectory { runtimeSurfels = runtimeSurfels };
            var ordered = new List<GlobalIlluminationComponent>();
            foreach (GlobalIlluminationComponent component in components)
            {
                // A volume destroyed after the commit leaves the table at the next scene transaction.
                if (component)
                {
                    ordered.Add(component);
                }
            }
            ordered.Sort((left, right) => left.registryId.CompareTo(right.registryId));

            var indexByCoord = new Dictionary<PageCoord, int>();
            var pages = new List<ResidencyPage>();
            var origins = new List<PageOrigin>();
            var payloadEntries = new List<PayloadPage>();
            var dependencyCoords = new List<PageCoord>();
            var reflections = new List<ReflectionOrigin>();
            foreach (GlobalIlluminationComponent component in ordered)
            {
                GlobalIlluminationAsset asset = component.ResolveAsset(profile.profile);
                if (asset == null || asset.payload == null)
                {
                    ++directory.componentsWithoutAsset;
                    continue;
                }
                NativeArray<byte> payload = asset.ReadPayload();
                if (!TryReadPages(component, payload, profile, indexByCoord, out PayloadPage[] payloadPages, out PageCoord[] payloadDependencies, out float transportDistance))
                {
                    ++directory.componentsRejected;
                    continue;
                }
                int source = directory.sources.Count;
                directory.sources.Add(new Source(component, asset, payload, transportDistance, CreateSurfelOwners(component.ResolveCookedOwners(profile.profile))));
                for (int payloadPage = 0; payloadPage < payloadPages.Length; ++payloadPage)
                {
                    PayloadPage entry = payloadPages[payloadPage];
                    PageCoord coord = PageAddress.Unpack(entry.coordPacked);
                    indexByCoord.Add(coord, pages.Count);
                    pages.Add(new ResidencyPage
                    {
                        coord = coord,
                        surfelCount = (int)entry.surfelCount + runtimeSurfels,
                        clusterCount = (int)entry.clusterCount,
                        brickCount = (int)entry.brickCount,
                        seamCount = (int)entry.seamCount,
                        dependencyFirst = dependencyCoords.Count,
                        dependencyCount = (int)entry.dependencyCount,
                    });
                    origins.Add(new PageOrigin(source, payloadPage));
                    payloadEntries.Add(entry);
                    for (int i = 0; i < entry.dependencyCount; ++i)
                    {
                        dependencyCoords.Add(payloadDependencies[entry.dependencyFirst + i]);
                    }
                }
                // The baker places a capture inside a page it cooked (ReflectionPlacement).
                ReadOnlySpan<ReflectionCaptureRecord> captures = new PayloadReader(payload.AsReadOnlySpan()).Read<ReflectionCaptureRecord>(EPayloadSection.ReflectionCaptures);
                for (int capture = 0; capture < captures.Length; ++capture)
                {
                    PageCoord coord = PageAddress.CoordOf(new System.Numerics.Vector3(captures[capture].centerX, captures[capture].centerY, captures[capture].centerZ));
                    reflections.Add(new ReflectionOrigin(source, capture, indexByCoord[coord]));
                }
            }

            directory.pages = pages.ToArray();
            directory.origins = origins.ToArray();
            directory.payloadPages = payloadEntries.ToArray();
            directory.pageCount = pages.Count;
            directory.cookedPageCount = pages.Count;
            directory.reflections = reflections.ToArray();
            directory.dependencies = new int[dependencyCoords.Count];
            for (int i = 0; i < dependencyCoords.Count; ++i)
            {
                directory.dependencies[i] = indexByCoord.TryGetValue(dependencyCoords[i], out int page) ? page : -1;
            }
            return directory;
        }

        /// <summary>
        /// A directory with this one's sources and cooked pages and the given synthesized pages after them (in coordinate
        /// order), and for each of its pages the index the page had here (-1 for a page this directory does not hold).
        /// </summary>
        public GlobalIlluminationDirectory Synthesize(HashSet<PageCoord> coords, in GlobalIlluminationProfile profile, out int[] previousOf)
        {
            var synthesized = new List<PageCoord>(coords);
            synthesized.Sort((left, right) => left.x != right.x ? left.x.CompareTo(right.x) : left.y != right.y ? left.y.CompareTo(right.y) : left.z.CompareTo(right.z));
            var directory = new GlobalIlluminationDirectory
            {
                runtimeSurfels = runtimeSurfels,
                cookedPageCount = cookedPageCount,
                pageCount = cookedPageCount + synthesized.Count,
                reflections = reflections,
                componentsWithoutAsset = componentsWithoutAsset,
                componentsRejected = componentsRejected,
            };
            directory.sources.AddRange(sources);
            var indexByCoord = new Dictionary<PageCoord, int>(directory.pageCount);
            var previousByCoord = new Dictionary<PageCoord, int>(pageCount - cookedPageCount);
            for (int page = 0; page < cookedPageCount; ++page)
            {
                indexByCoord.Add(pages[page].coord, page);
            }
            for (int page = cookedPageCount; page < pageCount; ++page)
            {
                previousByCoord.Add(pages[page].coord, page);
            }
            for (int i = 0; i < synthesized.Count; ++i)
            {
                indexByCoord.Add(synthesized[i], cookedPageCount + i);
            }
            directory.pages = new ResidencyPage[directory.pageCount];
            directory.origins = new PageOrigin[directory.pageCount];
            directory.payloadPages = new PayloadPage[directory.pageCount];
            previousOf = new int[directory.pageCount];
            Array.Copy(pages, directory.pages, cookedPageCount);
            Array.Copy(origins, directory.origins, cookedPageCount);
            Array.Copy(payloadPages, directory.payloadPages, cookedPageCount);
            var dependencyList = new List<int>(dependencies.Length + 26 * synthesized.Count);
            dependencyList.AddRange(new ArraySegment<int>(dependencies, 0, CookedDependencyCount()));
            for (int page = 0; page < cookedPageCount; ++page)
            {
                previousOf[page] = page;
            }
            int brickCount = PageSynthesis.BrickCount(profile);
            for (int i = 0; i < synthesized.Count; ++i)
            {
                int page = cookedPageCount + i;
                PageCoord coord = synthesized[i];
                // One dependency per direction, in a fixed order, -1 for a neighbour the directory does not hold (the page then
                // never shades): a source's dependency index names the same neighbour whatever the directory holds.
                int first = dependencyList.Count;
                for (int z = -1; z <= 1; ++z)
                    for (int y = -1; y <= 1; ++y)
                        for (int x = -1; x <= 1; ++x)
                        {
                            if ((x | y | z) != 0)
                            {
                                dependencyList.Add(indexByCoord.TryGetValue(new PageCoord(coord.x + x, coord.y + y, coord.z + z), out int neighbour) ? neighbour : -1);
                            }
                        }
                directory.pages[page] = new ResidencyPage
                {
                    coord = coord,
                    surfelCount = runtimeSurfels,
                    brickCount = brickCount,
                    seamCount = 0,
                    dependencyFirst = first,
                    dependencyCount = dependencyList.Count - first,
                };
                directory.origins[page] = new PageOrigin(-1, -1);
                previousOf[page] = previousByCoord.TryGetValue(coord, out int previous) ? previous : -1;
            }
            directory.dependencies = dependencyList.ToArray();
            return directory;
        }

        // An owner whose renderer cannot be referenced, deleted or in another scene, has no identity here (SurfelOwner.None): the
        // hit of an instance without surfels of its own still takes its surfels (GlobalIlluminationTransport.urtshader).
        internal static uint[] CreateSurfelOwners(GlobalIlluminationComponent.CookedOwner[] owners)
        {
            var surfelOwners = new uint[owners.Length];
            for (int i = 0; i < owners.Length; ++i)
            {
                surfelOwners[i] = SurfelOwner.Of(owners[i].renderer != null ? UnityEntityId.ToUInt64(owners[i].renderer) : 0ul, owners[i].submesh);
            }
            return surfelOwners;
        }

        // The cooked pages' dependencies come first in the list.
        private int CookedDependencyCount() => cookedPageCount == pageCount ? dependencies.Length
            : pages[cookedPageCount].dependencyFirst;

        private static bool TryReadPages(GlobalIlluminationComponent component, NativeArray<byte> payload, in GlobalIlluminationProfile profile,
            Dictionary<PageCoord, int> claimed, out PayloadPage[] pages, out PageCoord[] dependencies, out float transportDistance)
        {
            pages = null;
            dependencies = null;
            transportDistance = 0.0f;
            PayloadReader reader;
            try
            {
                reader = new PayloadReader(payload.AsReadOnlySpan());
            }
            catch (InvalidOperationException error)
            {
                Report(component, error.Message);
                return false;
            }
            if (reader.header.profile != (uint)profile.profile || reader.header.sourcesPerProbe != (uint)profile.sourcesPerProbe
                || reader.header.indexResolution != (uint)profile.indexResolution || reader.header.reflectionResolution != (uint)profile.reflectionResolution)
            {
                Report(component, $"its {profile.profile} asset was cooked with another profile layout. Bake the scene again.");
                return false;
            }
            transportDistance = reader.header.transportDistance;
            pages = reader.Read<PayloadPage>(EPayloadSection.Pages).ToArray();
            foreach (PayloadPage page in pages)
            {
                PageCoord coord = PageAddress.Unpack(page.coordPacked);
                if (claimed.ContainsKey(coord))
                {
                    Report(component, $"page {coord} is already cooked by another volume.");
                    return false;
                }
            }
            ReadOnlySpan<uint> packed = reader.Read<uint>(EPayloadSection.Dependencies);
            dependencies = new PageCoord[packed.Length];
            for (int i = 0; i < packed.Length; ++i)
            {
                dependencies[i] = PageAddress.Unpack(packed[i]);
            }
            return true;
        }

        private static void Report(GlobalIlluminationComponent component, string reason)
        {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            Debug.LogError($"InfinityRP: global illumination volume '{component.name}' is not used: {reason}", component);
#endif
        }
    }
}
