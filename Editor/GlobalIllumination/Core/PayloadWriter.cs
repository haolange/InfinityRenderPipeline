using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// Writes the cooked pages as a payload (PayloadFormat): a header, the section table and every section at a 16-byte
    /// aligned offset, little endian. Per-page arrays are contiguous per page in page order.
    /// </summary>
    public static class PayloadWriter
    {
        public static byte[] Write(List<BakePage> pages, List<BakeReflectionCapture> captures, IReadOnlyList<ulong> cookedLightHashes, in GlobalIlluminationProfile profile)
        {
            var pageEntries = new List<PayloadPage>();
            var index = new List<uint>();
            var bricks = new List<PayloadBrick>();
            var sources = new List<uint>();
            var statics = new List<uint>();
            var depth = new List<ushort>();
            var surfels = new List<SurfelRecord>();
            var captureRecords = new List<SurfelCaptureRecord>();
            var surfelAlbedo = new List<uint>();
            var surfelEmission = new List<uint>();
            var cellRanges = new List<uint>();
            var runs = new List<PayloadVisibilityRun>();
            var values = new List<byte>();
            var dependencies = new List<uint>();
            var seams = new List<ProbeSeamRecord>();
            var reflections = new List<ReflectionCaptureRecord>();
            var bindings = new List<ReflectionBinding>();

            foreach (BakePage page in pages)
            {
                var entry = new PayloadPage
                {
                    coordPacked = PageAddress.Pack(page.coord),
                    indexFirst = (uint)index.Count,
                    brickFirst = (uint)bricks.Count,
                    brickCount = (uint)page.bricks.Count,
                    surfelFirst = (uint)surfels.Count,
                    surfelCount = (uint)page.surfels.Count,
                    runFirst = (uint)runs.Count,
                    dependencyFirst = (uint)dependencies.Count,
                    seamFirst = (uint)seams.Count,
                    seamCount = (uint)page.seams.Count,
                };
                index.AddRange(page.index);
                cellRanges.AddRange(page.cellRanges);
                foreach (BakeBrick brick in page.bricks)
                {
                    bricks.Add(new PayloadBrick
                    {
                        levelOrigin = ProbeBrickRecord.Pack(0, brick.level, brick.originX, brick.originY, brick.originZ),
                        boundaryLow = (uint)brick.boundaryCells,
                        boundaryHigh = (uint)(brick.boundaryCells >> 32),
                    });
                    sources.AddRange(brick.sources);
                    float spacing = BrickLayout.Spacing(profile.finestSpacing, brick.level);
                    for (int p = 0; p < BrickLayout.ProbesPerBrick; ++p)
                    {
                        statics.Add(PackStatic(brick.virtualOffsets[p] / spacing, brick.valid[p]));
                    }
                    depth.AddRange(brick.depth);
                }
                foreach (BakeSurfel surfel in page.surfels)
                {
                    surfels.Add(PackSurfel(surfel, page.coord));
                    captureRecords.Add(new SurfelCaptureRecord { u = surfel.uv.X, v = surfel.uv.Y, uvDensity = surfel.uvDensity, vertexColor = surfel.vertexColor });
                    surfelAlbedo.Add(PackAlbedo(surfel.albedo));
                    surfelEmission.Add(PackedRadiance.Encode(surfel.emission));
                }
                int runCount = 0;
                for (int light = 0; light < page.visibility.Count; ++light)
                {
                    if (!page.lightReaches[light])
                    {
                        continue;
                    }
                    ++runCount;
                    byte[] lightValues = page.visibility[light];
                    runs.Add(new PayloadVisibilityRun
                    {
                        cookedLight = (uint)light,
                        valueFirst = (uint)values.Count,
                        surfelCount = (uint)page.surfels.Count,
                        constant = lightValues == null ? 1u : 0u,
                    });
                    if (lightValues != null)
                    {
                        values.AddRange(lightValues);
                    }
                }
                entry.runCount = (uint)runCount;
                if (page.dependencies.Count > PayloadFormat.MaxDependencies)
                {
                    throw new InvalidOperationException($"Page {page.coord} reads {page.dependencies.Count} other pages; at most {PayloadFormat.MaxDependencies} fit (transport distance above one page).");
                }
                foreach (PageCoord dependency in page.dependencies)
                {
                    dependencies.Add(PageAddress.Pack(dependency));
                }
                entry.dependencyCount = (uint)page.dependencies.Count;
                seams.AddRange(page.seams);
                pageEntries.Add(entry);
            }
            foreach (BakeReflectionCapture capture in captures)
            {
                reflections.Add(new ReflectionCaptureRecord
                {
                    centerX = capture.center.X, centerY = capture.center.Y, centerZ = capture.center.Z,
                    influenceRadius = capture.influenceRadius,
                    boxMinX = capture.boxMin.X, boxMinY = capture.boxMin.Y, boxMinZ = capture.boxMin.Z,
                    bindingBase = (uint)bindings.Count,
                    boxMaxX = capture.boxMax.X, boxMaxY = capture.boxMax.Y, boxMaxZ = capture.boxMax.Z,
                    resolution = (uint)profile.reflectionResolution,
                });
                bindings.AddRange(capture.bindings);
            }

            var sections = new List<(EPayloadSection section, byte[] bytes, int elementSize)>
            {
                Section(EPayloadSection.Pages, pageEntries),
                Section(EPayloadSection.Index, index),
                Section(EPayloadSection.Bricks, bricks),
                Section(EPayloadSection.ProbeSources, sources),
                Section(EPayloadSection.ProbeStatic, statics),
                Section(EPayloadSection.ProbeDepth, depth),
                Section(EPayloadSection.Surfels, surfels),
                Section(EPayloadSection.SurfelCaptures, captureRecords),
                Section(EPayloadSection.SurfelAlbedo, surfelAlbedo),
                Section(EPayloadSection.SurfelEmission, surfelEmission),
                Section(EPayloadSection.SurfelCellRanges, cellRanges),
                Section(EPayloadSection.VisibilityRuns, runs),
                (EPayloadSection.VisibilityValues, values.ToArray(), 1),
                Section(EPayloadSection.Dependencies, dependencies),
                Section(EPayloadSection.Seams, seams),
                Section(EPayloadSection.ReflectionCaptures, reflections),
                Section(EPayloadSection.ReflectionBindings, bindings),
                Section(EPayloadSection.CookedLightHashes, new List<ulong>(cookedLightHashes)),
            };

            int headerSize = Marshal.SizeOf<PayloadHeader>();
            int entrySize = Marshal.SizeOf<PayloadSectionEntry>();
            long total = headerSize + entrySize * sections.Count;
            foreach ((EPayloadSection section, byte[] bytes, int elementSize) section in sections)
            {
                total += section.bytes.Length + PayloadFormat.Alignment;
            }
            if (total > int.MaxValue)
            {
                throw new InvalidOperationException($"The cooked payload would be {total / 1048576} MiB; one payload holds at most 2047 MiB. Split the volume or bake a coarser profile.");
            }
            int offset = Align(headerSize + entrySize * sections.Count);
            var entries = new PayloadSectionEntry[sections.Count];
            for (int i = 0; i < sections.Count; ++i)
            {
                entries[i] = new PayloadSectionEntry { section = (uint)sections[i].section, offset = (uint)offset, length = (uint)sections[i].bytes.Length, elementSize = (uint)sections[i].elementSize };
                offset = Align(offset + sections[i].bytes.Length);
            }
            var payload = new byte[offset];
            var header = new PayloadHeader
            {
                magic = PayloadFormat.Magic,
                formatVersion = PayloadFormat.FormatVersion,
                profile = (uint)profile.profile,
                sectionCount = (uint)sections.Count,
                pageCount = (uint)pages.Count,
                gatherDirectionCount = (uint)profile.gatherDirectionCount,
                indexResolution = (uint)profile.indexResolution,
                reflectionResolution = (uint)profile.reflectionResolution,
            };
            MemoryMarshal.Cast<byte, PayloadHeader>(payload.AsSpan(0, headerSize))[0] = header;
            entries.AsSpan().CopyTo(MemoryMarshal.Cast<byte, PayloadSectionEntry>(payload.AsSpan(headerSize, entrySize * sections.Count)));
            for (int i = 0; i < sections.Count; ++i)
            {
                sections[i].bytes.CopyTo(payload, (int)entries[i].offset);
            }
            return payload;
        }

        static int Align(int value) => (value + PayloadFormat.Alignment - 1) / PayloadFormat.Alignment * PayloadFormat.Alignment;

        static (EPayloadSection, byte[], int) Section<T>(EPayloadSection section, List<T> items) where T : struct
        {
            T[] array = items.ToArray();
            return (section, MemoryMarshal.AsBytes(array.AsSpan()).ToArray(), Marshal.SizeOf<T>());
        }

        // sRGB-encoded RGBA8 of the albedo clamped to 0.95 (the capture's bound, so every bounce loses at least 5 %).
        internal static uint PackAlbedo(System.Numerics.Vector3 albedo)
        {
            uint Channel(float linear)
            {
                float value = Math.Clamp(linear, 0.0f, 0.95f);
                float encoded = value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1.0f / 2.4f) - 0.055f;
                return (uint)Math.Clamp((int)MathF.Round(encoded * 255.0f), 0, 255);
            }
            return Channel(albedo.X) | Channel(albedo.Y) << 8 | Channel(albedo.Z) << 16 | 255u << 24;
        }

        static uint PackStatic(System.Numerics.Vector3 offsetOverSpacing, bool valid)
        {
            uint SNorm(float value) => (uint)(sbyte)Math.Clamp((int)MathF.Round(Math.Clamp(value, -1.0f, 1.0f) * 127.0f), -127, 127) & 0xFFu;
            return SNorm(offsetOverSpacing.X) | SNorm(offsetOverSpacing.Y) << 8 | SNorm(offsetOverSpacing.Z) << 16 | (valid ? 127u : 0u) << 24;
        }

        internal static SurfelRecord PackSurfel(in BakeSurfel surfel, PageCoord page)
        {
            System.Numerics.Vector3 local = (surfel.position - PageAddress.OriginOf(page)) / PageAddress.PageSize;
            uint UNorm16(float value) => (uint)Math.Clamp((int)MathF.Round(value * 65535.0f), 0, 65535);
            uint SNorm16(float value) => (uint)(short)Math.Clamp((int)MathF.Round(value * 32767.0f), -32767, 32767) & 0xFFFFu;
            System.Numerics.Vector2 octahedral = OctahedralEncode(surfel.normal);
            uint UNorm8(float value) => (uint)Math.Clamp((int)MathF.Round(value * 255.0f), 0, 255);
            uint SNorm8(float value) => (uint)(sbyte)Math.Clamp((int)MathF.Round(Math.Clamp(value, -1.0f, 1.0f) * 127.0f), -127, 127) & 0xFFu;
            System.Numerics.Vector4 transfer = surfel.skyTransfer / SurfelRecord.SkyTransferScale;
            // Weights sum to exactly 255: the last bound probe takes the rounding remainder.
            Span<uint> weights = stackalloc uint[4] { UNorm8(surfel.probeWeights.X), UNorm8(surfel.probeWeights.Y), UNorm8(surfel.probeWeights.Z), UNorm8(surfel.probeWeights.W) };
            int bound = surfel.probe3 >= 0 ? 4 : surfel.probe2 >= 0 ? 3 : surfel.probe1 >= 0 ? 2 : surfel.probe0 >= 0 ? 1 : 0;
            uint others = 0;
            for (int i = 0; i < 4; ++i)
            {
                if (i >= bound) weights[i] = 0;
                else if (i < bound - 1) others += weights[i];
            }
            if (bound > 0)
            {
                weights[bound - 1] = (uint)Math.Clamp(255 - (int)others, 0, 255);
            }
            return new SurfelRecord
            {
                positionXY = UNorm16(local.X) | UNorm16(local.Y) << 16,
                positionZRadius = UNorm16(local.Z) | UNorm16(surfel.radius / SurfelRecord.RadiusRange) << 16,
                normalOct = SNorm16(octahedral.X) | SNorm16(octahedral.Y) << 16,
                ownerFlags = surfel.owner & 0xFFFFFFu,
                probeRef0 = (uint)Math.Max(surfel.probe0, 0),
                probeRef1 = (uint)Math.Max(surfel.probe1, 0),
                probeRef2 = (uint)Math.Max(surfel.probe2, 0),
                probeRef3 = (uint)Math.Max(surfel.probe3, 0),
                probeWeights = weights[0] | weights[1] << 8 | weights[2] << 16 | weights[3] << 24,
                skyTransfer = SNorm8(transfer.X) | SNorm8(transfer.Y) << 8 | SNorm8(transfer.Z) << 16 | SNorm8(transfer.W) << 24,
            };
        }

        static System.Numerics.Vector2 OctahedralEncode(System.Numerics.Vector3 n)
        {
            n /= MathF.Abs(n.X) + MathF.Abs(n.Y) + MathF.Abs(n.Z);
            if (n.Z < 0.0f)
            {
                float x = (1.0f - MathF.Abs(n.Y)) * (n.X >= 0.0f ? 1.0f : -1.0f);
                float y = (1.0f - MathF.Abs(n.X)) * (n.Y >= 0.0f ? 1.0f : -1.0f);
                return new System.Numerics.Vector2(x, y);
            }
            return new System.Numerics.Vector2(n.X, n.Y);
        }
    }
}
