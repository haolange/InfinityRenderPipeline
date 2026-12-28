namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    // What a bake produced and what it could not represent; the Editor runner writes it beside the asset.
    public sealed class BakeReport
    {
        public int pageCount;
        public int brickCount;
        public int probeCount;
        public int invalidProbeCount;
        public int surfelCount;
        public int clusterCount;
        public int seamCount;
        public int reflectionCaptureCount;
        // Of the transport rays (GatherSamples), how many found nothing that relights, by reason.
        public long backFaceAbsorptions;
        public long noSurfelAbsorptions;
        public long outsideVolumeAbsorptions;
        // Rays that left the transport distance but hit a caster farther away: absorbed, not counted as sky.
        public long farOcclusionAbsorptions;
        public int payloadBytes;
    }
}
