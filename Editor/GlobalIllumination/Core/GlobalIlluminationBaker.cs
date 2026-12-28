using System.Collections.Generic;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    // The result of a bake: the cooked pages (for the reference solver and the report), the captures and the payload.
    public sealed class BakeResult
    {
        public List<BakePage> pages;
        public List<BakeReflectionCapture> captures;
        public byte[] payload;
        public BakeReport report;
    }

    /// <summary>
    /// Cooks a bake scene in stage order: surfels, probe placement, surfel clusters, probe statics, transport (with invalid-probe repair),
    /// surfel binding, sky transfer, light visibility, seams, reflection captures (<see cref="BakeTransport"/>, the ray stages,
    /// free of any engine), then the materials at the surfels and the payload (<see cref="WritePayload"/>). The Editor runs the
    /// ray stages on a worker thread and the rest on the main thread, where its material evaluator renders.
    /// </summary>
    public static class GlobalIlluminationBaker
    {
        public static BakeResult Bake(BakeScene scene, IRayCaster caster, in BakeSettings settings)
        {
            BakeResult result = BakeTransport(scene, caster, settings);
            WritePayload(result, scene, settings, null);
            return result;
        }

        public static BakeResult BakeTransport(BakeScene scene, IRayCaster caster, in BakeSettings settings)
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(settings.profile);
            var report = new BakeReport();
            List<BakeSurfel> surfels = SurfelGeneration.Generate(scene, caster, profile.surfelSpacing);
            List<BakePage> pages = ProbePlacement.Place(scene, surfels, profile);
            SurfelClusters.Build(pages, caster, profile);
            ProbeStaticBake.Bake(pages, caster, profile, settings);
            TransportBake.Bake(scene, pages, caster, profile, settings, report);
            SurfelBinding.Bind(pages, caster, profile);
            SkyTransferBake.Bake(pages, caster, settings.skyTransferRayCount);
            VisibilityBake.Bake(scene, pages, caster, settings);
            SeamGeneration.Generate(pages, profile);
            List<BakeReflectionCapture> captures = ReflectionPlacement.Place(scene, pages, caster, profile, settings.maxReflectionCaptures);

            report.pageCount = pages.Count;
            foreach (BakePage page in pages)
            {
                report.brickCount += page.bricks.Count;
                report.surfelCount += page.surfels.Count;
                report.clusterCount += page.clusterCount;
                report.seamCount += page.seams.Count;
                foreach (BakeBrick brick in page.bricks)
                {
                    foreach (bool valid in brick.valid)
                    {
                        report.invalidProbeCount += valid ? 0 : 1;
                    }
                }
            }
            report.probeCount = report.brickCount * BrickLayout.ProbesPerBrick;
            report.reflectionCaptureCount = captures.Count;
            return new BakeResult { pages = pages, captures = captures, report = report };
        }

        /// <param name="materials">Evaluates the materials at the surfels first; null keeps the constants.</param>
        public static void WritePayload(BakeResult result, BakeScene scene, in BakeSettings settings, IMaterialEvaluator materials)
        {
            materials?.Evaluate(result.pages);
            var hashes = new List<ulong>(scene.lights.Count);
            foreach (BakeLight light in scene.lights)
            {
                hashes.Add(light.visibilityHash);
            }
            result.payload = PayloadWriter.Write(result.pages, result.captures, hashes, GlobalIlluminationProfile.Create(settings.profile), settings.transportDistance);
            result.report.payloadBytes = result.payload.Length;
        }
    }
}
