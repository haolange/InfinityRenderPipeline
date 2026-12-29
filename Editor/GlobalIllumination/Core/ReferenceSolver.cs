using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The CPU reference of the runtime solver on cooked pages. One iteration is the GPU's relight then gather:
    /// relight: surfel incoming E/pi = sum of lights (E/pi x cooked visibility) + the probe feedback (sum of bound probes'
    /// E/pi, never negative, when the pages shade) + the sky transfer times the binding weight no probe covers (all of it when
    /// the pages do not shade); outgoing radiance =
    /// albedo x incoming + emission, and a cluster's is its members' mean. gather: probe L0, L1 from the radiance of its sources
    /// (a surfel's or cluster's outgoing, the sky), weighed as <see cref="ProbeGather"/> does. Each mode counts the sky once.
    /// Quantized mode stores surfel incoming and cluster radiance as B10G11R11 and the probe moments as half floats, as the
    /// GPU does.
    /// </summary>
    public sealed class ReferenceSolver
    {
        private readonly BakeScene m_Scene;
        private readonly List<BakePage> m_Pages;
        private readonly GlobalIlluminationProfile m_Profile;
        private readonly bool m_Quantized;
        private readonly Dictionary<PageCoord, int> m_PageIndex = new Dictionary<PageCoord, int>();
        private readonly Vector3[][] m_Incoming;
        private readonly Vector3[][] m_Outgoing;
        private readonly Vector3[][] m_Clusters;
        private readonly ProbeCoefficients[][] m_Probes;
        private float m_EmissionScale = 1.0f;
        private float m_LightScale = 1.0f;

        // True: the pages shade (relight reads probe feedback); false: transport only (relight reads the sky transfer).
        public bool probeFeedback = true;

        public ReferenceSolver(BakeScene scene, List<BakePage> pages, in GlobalIlluminationProfile profile, bool quantized)
        {
            m_Scene = scene;
            m_Pages = pages;
            m_Profile = profile;
            m_Quantized = quantized;
            m_Incoming = new Vector3[pages.Count][];
            m_Outgoing = new Vector3[pages.Count][];
            m_Clusters = new Vector3[pages.Count][];
            m_Probes = new ProbeCoefficients[pages.Count][];
            for (int i = 0; i < pages.Count; ++i)
            {
                m_PageIndex.Add(pages[i].coord, i);
                m_Incoming[i] = new Vector3[pages[i].surfels.Count];
                m_Outgoing[i] = new Vector3[pages[i].surfels.Count];
                m_Clusters[i] = new Vector3[pages[i].clusterCount];
                m_Probes[i] = new ProbeCoefficients[pages[i].bricks.Count * BrickLayout.ProbesPerBrick];
            }
        }

        public void SetEmissionScale(float scale) => m_EmissionScale = scale;
        public void SetLightScale(float scale) => m_LightScale = scale;

        public Vector3 SurfelOutgoing(int page, int surfel) => m_Outgoing[page][surfel];
        public Vector3 SurfelIncoming(int page, int surfel) => m_Incoming[page][surfel];
        public ProbeCoefficients Probe(int page, int probe) => m_Probes[page][probe];

        // Sum over surfels of outgoing radiance times surfel area (the energy the surfaces send).
        public double ResolveOutgoingEnergy()
        {
            double sum = 0.0;
            for (int p = 0; p < m_Pages.Count; ++p)
            {
                for (int s = 0; s < m_Pages[p].surfels.Count; ++s)
                {
                    float radius = m_Pages[p].surfels[s].radius;
                    Vector3 outgoing = m_Outgoing[p][s];
                    sum += (outgoing.X + outgoing.Y + outgoing.Z) * MathF.PI * radius * radius;
                }
            }
            return sum;
        }

        public void Iterate(int count)
        {
            for (int i = 0; i < count; ++i)
            {
                Relight();
                AverageClusters();
                Gather();
            }
        }

        private void Relight()
        {
            for (int p = 0; p < m_Pages.Count; ++p)
            {
                BakePage page = m_Pages[p];
                for (int s = 0; s < page.surfels.Count; ++s)
                {
                    BakeSurfel surfel = page.surfels[s];
                    Vector3 incoming = DirectLight(page, s, surfel) * m_LightScale;
                    // The share of the binding no probe covers reads the sky transfer, as the runtime relight does.
                    float covered = 0.0f;
                    if (probeFeedback)
                    {
                        incoming += Feedback(p, surfel);
                        covered = Covered(surfel);
                    }
                    incoming += Math.Clamp(1.0f - covered, 0.0f, 1.0f) * SkyTransfer(surfel);
                    if (m_Quantized)
                    {
                        incoming = PackedRadiance.Quantize(incoming);
                    }
                    m_Incoming[p][s] = incoming;
                    m_Outgoing[p][s] = surfel.albedo * incoming + surfel.emission * m_EmissionScale;
                }
            }
        }

        // Each cluster's outgoing radiance: its members' averaged by area.
        private void AverageClusters()
        {
            for (int p = 0; p < m_Pages.Count; ++p)
            {
                BakePage page = m_Pages[p];
                for (int c = 0; c < page.clusterCount; ++c)
                {
                    uint members = page.clusters[page.surfels.Count + c].members;
                    int first = SurfelClusterRecord.First(members), end = first + SurfelClusterRecord.Count(members);
                    Vector3 sum = Vector3.Zero;
                    float area = 0.0f;
                    for (int i = first; i < end; ++i)
                    {
                        int surfel = (int)page.clusters[i].members;
                        float weight = page.surfels[surfel].radius * page.surfels[surfel].radius;
                        sum += weight * m_Outgoing[p][surfel];
                        area += weight;
                    }
                    Vector3 mean = sum / area;
                    m_Clusters[p][c] = m_Quantized ? PackedRadiance.Quantize(mean) : mean;
                }
            }
        }

        private Vector3 DirectLight(BakePage page, int surfelIndex, in BakeSurfel surfel)
        {
            Vector3 sum = Vector3.Zero;
            for (int l = 0; l < m_Scene.lights.Count; ++l)
            {
                BakeLight light = m_Scene.lights[l];
                float cosine;
                float attenuation;
                if (light.kind == EBakeLightKind.Directional)
                {
                    cosine = MathF.Max(0.0f, Vector3.Dot(surfel.normal, -light.direction));
                    attenuation = 1.0f;
                }
                else
                {
                    Vector3 delta = light.position - surfel.position;
                    float distanceSquared = delta.LengthSquared();
                    if (light.range > 0.0f && distanceSquared > light.range * light.range)
                    {
                        continue;
                    }
                    cosine = MathF.Max(0.0f, Vector3.Dot(surfel.normal, delta / MathF.Sqrt(distanceSquared)));
                    // The runtime's d^2 / max(d^2, r^2) bound of a source of radius r.
                    attenuation = 1.0f / MathF.Max(distanceSquared, light.size * light.size);
                }
                byte[] visibility = page.visibility.Count > l ? page.visibility[l] : null;
                float v = visibility == null ? 1.0f : visibility[surfelIndex] / 255.0f;
                sum += light.intensity * (cosine * attenuation * v);
            }
            return sum;
        }

        private Vector3 Feedback(int pageIndex, in BakeSurfel surfel)
        {
            Vector3 sum = Vector3.Zero;
            sum += Bound(pageIndex, surfel.probe0, surfel.probeWeights.X, surfel.normal);
            sum += Bound(pageIndex, surfel.probe1, surfel.probeWeights.Y, surfel.normal);
            sum += Bound(pageIndex, surfel.probe2, surfel.probeWeights.Z, surfel.normal);
            sum += Bound(pageIndex, surfel.probe3, surfel.probeWeights.W, surfel.normal);
            return sum;
        }

        private static float Covered(in BakeSurfel surfel)
        {
            float covered = 0.0f;
            covered += surfel.probe0 >= 0 ? surfel.probeWeights.X : 0.0f;
            covered += surfel.probe1 >= 0 ? surfel.probeWeights.Y : 0.0f;
            covered += surfel.probe2 >= 0 ? surfel.probeWeights.Z : 0.0f;
            covered += surfel.probe3 >= 0 ? surfel.probeWeights.W : 0.0f;
            return covered;
        }

        private Vector3 Bound(int pageIndex, int probe, float weight, Vector3 normal)
        {
            if (probe < 0 || weight <= 0.0f)
            {
                return Vector3.Zero;
            }
            return weight * Vector3.Max(Vector3.Zero, m_Probes[pageIndex][probe].EvaluateIrradianceOverPi(normal));
        }

        // E_sky/pi = sum T_i L_i with the uniform sky's radiance coefficients L_00 = 4pi Y00 L, L_1m = 0.
        private Vector3 SkyTransfer(in BakeSurfel surfel)
        {
            float l00 = 4.0f * MathF.PI * 0.2820947917f;
            return MathF.Max(0.0f, surfel.skyTransfer.X * l00) * m_Scene.skyRadiance;
        }

        private void Gather()
        {
            int count = m_Profile.sourcesPerProbe;
            for (int p = 0; p < m_Pages.Count; ++p)
            {
                BakePage page = m_Pages[p];
                for (int b = 0; b < page.bricks.Count; ++b)
                {
                    BakeBrick brick = page.bricks[b];
                    for (int probe = 0; probe < BrickLayout.ProbesPerBrick; ++probe)
                    {
                        var gather = new ProbeGather();
                        for (int i = 0; i < count; ++i)
                        {
                            ProbeSourceRecord source = brick.sources[probe * count + i];
                            gather.Add(source, SourceRadiance(page, source.reference));
                        }
                        ProbeCoefficients coefficients = gather.Resolve(GatherSamples.RayCount(count));
                        int global = b * BrickLayout.ProbesPerBrick + probe;
                        m_Probes[p][global] = m_Quantized ? ProbeCoefficientEncoding.Quantize(coefficients) : coefficients;
                    }
                }
            }
        }

        private Vector3 SourceRadiance(BakePage page, uint source)
        {
            if (!ProbeSourceReference.IsSurface(source))
            {
                return source == ProbeSourceReference.Sky ? m_Scene.skyRadiance : Vector3.Zero;
            }
            int dependency = ProbeSourceReference.Dependency(source);
            int sourcePage = m_PageIndex[dependency == 0 ? page.coord : page.dependencies[dependency - 1]];
            return (ProbeSourceReference.IsCluster(source) ? m_Clusters : m_Outgoing)[sourcePage][ProbeSourceReference.Index(source)];
        }
    }
}
