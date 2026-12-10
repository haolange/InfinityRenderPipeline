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
    /// Cooks a bake scene in stage order: surfels, probe placement, probe statics, transport (with invalid-probe repair),
    /// surfel binding, sky transfer, light visibility, seams, reflection captures, payload.
    /// </summary>
    public static class GlobalIlluminationBaker
    {
        public static BakeResult Bake(BakeScene scene, IRayCaster caster, in BakeSettings settings)
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(settings.profile);
            var report = new BakeReport();
            List<BakeSurfel> surfels = SurfelGeneration.Generate(scene, caster, profile.surfelSpacing);
            List<BakePage> pages = ProbePlacement.Place(scene, surfels, profile);
            ProbeStaticBake.Bake(pages, caster, profile, settings);
            TransportBake.Bake(pages, caster, profile, settings, report);
            SurfelBinding.Bind(pages, caster, profile);
            SkyTransferBake.Bake(pages, caster, settings.skyTransferRayCount, settings.transportDistance);
            VisibilityBake.Bake(scene, pages, caster, settings);
            SeamGeneration.Generate(pages, profile);
            List<BakeReflectionCapture> captures = ReflectionPlacement.Place(scene, pages, caster, profile, settings.maxReflectionCaptures);
            var hashes = new List<ulong>(scene.lights.Count);
            foreach (BakeLight light in scene.lights)
            {
                hashes.Add(light.visibilityHash);
            }
            byte[] payload = PayloadWriter.Write(pages, captures, hashes, profile);

            report.pageCount = pages.Count;
            foreach (BakePage page in pages)
            {
                report.brickCount += page.bricks.Count;
                report.surfelCount += page.surfels.Count;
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
            report.payloadBytes = payload.Length;
            return new BakeResult { pages = pages, captures = captures, payload = payload, report = report };
        }
    }
}
