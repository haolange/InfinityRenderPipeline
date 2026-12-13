using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using InfinityTech.Component;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The pages the registered volumes cooked at the pipeline's profile, merged into one residency directory: each page's
    /// source (volume, asset, payload page) and its dependencies as directory indices, and each reflection capture with the
    /// directory page that holds it. Created when the volume table publishes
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

            public Source(GlobalIlluminationComponent component, GlobalIlluminationAsset asset, NativeArray<byte> payload)
            {
                this.component = component;
                this.asset = asset;
                this.payload = payload;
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
        public int componentsWithoutAsset;
        public int componentsRejected;

        public static readonly GlobalIlluminationDirectory Empty = new GlobalIlluminationDirectory();

        public static GlobalIlluminationDirectory Create(IEnumerable<GlobalIlluminationComponent> components, in GlobalIlluminationProfile profile)
        {
            var directory = new GlobalIlluminationDirectory();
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
                if (!TryReadPages(component, payload, profile, indexByCoord, out PayloadPage[] payloadPages, out PageCoord[] payloadDependencies))
                {
                    ++directory.componentsRejected;
                    continue;
                }
                int source = directory.sources.Count;
                directory.sources.Add(new Source(component, asset, payload));
                for (int payloadPage = 0; payloadPage < payloadPages.Length; ++payloadPage)
                {
                    PayloadPage entry = payloadPages[payloadPage];
                    PageCoord coord = PageAddress.Unpack(entry.coordPacked);
                    indexByCoord.Add(coord, pages.Count);
                    pages.Add(new ResidencyPage
                    {
                        coord = coord,
                        surfelCount = (int)entry.surfelCount,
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
            directory.reflections = reflections.ToArray();
            directory.dependencies = new int[dependencyCoords.Count];
            for (int i = 0; i < dependencyCoords.Count; ++i)
            {
                directory.dependencies[i] = indexByCoord.TryGetValue(dependencyCoords[i], out int page) ? page : -1;
            }
            return directory;
        }

        static bool TryReadPages(GlobalIlluminationComponent component, NativeArray<byte> payload, in GlobalIlluminationProfile profile,
            Dictionary<PageCoord, int> claimed, out PayloadPage[] pages, out PageCoord[] dependencies)
        {
            pages = null;
            dependencies = null;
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
            if (reader.header.profile != (uint)profile.profile || reader.header.gatherDirectionCount != (uint)profile.gatherDirectionCount
                || reader.header.indexResolution != (uint)profile.indexResolution || reader.header.reflectionResolution != (uint)profile.reflectionResolution)
            {
                Report(component, $"its {profile.profile} asset was cooked with another profile layout. Bake the scene again.");
                return false;
            }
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

        static void Report(GlobalIlluminationComponent component, string reason)
        {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            Debug.LogError($"InfinityRP: global illumination volume '{component.name}' is not used: {reason}", component);
#endif
        }
    }
}
