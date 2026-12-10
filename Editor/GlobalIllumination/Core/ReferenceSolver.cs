using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The CPU reference of the runtime solver on cooked pages. One iteration is the GPU's relight then gather:
    /// relight: surfel incoming E/pi = sum of lights (E/pi x cooked visibility) + either the probe feedback (sum of bound
    /// probes' max(0, L0 + 2 L1.n), when the pages shade) or the sky transfer (when they do not); outgoing radiance =
    /// albedo x incoming + emission. gather: probe L0, L1 = averages of the radiance along its sources (the sky, nothing, or a
    /// surfel's outgoing). Each mode counts the sky once. Quantized mode stores surfel incoming and L0 as B10G11R11 and L1 as
    /// the dithered UNorm8 ratio, as the GPU does.
    /// </summary>
    public sealed class ReferenceSolver
    {
        readonly BakeScene m_Scene;
        readonly List<BakePage> m_Pages;
        readonly GlobalIlluminationProfile m_Profile;
        readonly bool m_Quantized;
        readonly Dictionary<PageCoord, int> m_PageIndex = new Dictionary<PageCoord, int>();
        readonly Vector3[][] m_Incoming;
        readonly Vector3[][] m_Outgoing;
        readonly ProbeCoefficients[][] m_Probes;
        float m_EmissionScale = 1.0f;
        float m_LightScale = 1.0f;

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
            m_Probes = new ProbeCoefficients[pages.Count][];
            for (int i = 0; i < pages.Count; ++i)
            {
                m_PageIndex.Add(pages[i].coord, i);
                m_Incoming[i] = new Vector3[pages[i].surfels.Count];
                m_Outgoing[i] = new Vector3[pages[i].surfels.Count];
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
                Gather();
            }
        }

        void Relight()
        {
            for (int p = 0; p < m_Pages.Count; ++p)
            {
                BakePage page = m_Pages[p];
                for (int s = 0; s < page.surfels.Count; ++s)
                {
                    BakeSurfel surfel = page.surfels[s];
                    Vector3 incoming = DirectLight(page, s, surfel) * m_LightScale;
                    if (probeFeedback)
                    {
                        incoming += Feedback(p, surfel);
                    }
                    else
                    {
                        incoming += SkyTransfer(surfel);
                    }
                    if (m_Quantized)
                    {
                        incoming = PackedRadiance.Quantize(incoming);
                    }
                    m_Incoming[p][s] = incoming;
                    m_Outgoing[p][s] = surfel.albedo * incoming + surfel.emission * m_EmissionScale;
                }
            }
        }

        Vector3 DirectLight(BakePage page, int surfelIndex, in BakeSurfel surfel)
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

        Vector3 Feedback(int pageIndex, in BakeSurfel surfel)
        {
            Vector3 sum = Vector3.Zero;
            sum += Bound(pageIndex, surfel.probe0, surfel.probeWeights.X, surfel.normal);
            sum += Bound(pageIndex, surfel.probe1, surfel.probeWeights.Y, surfel.normal);
            sum += Bound(pageIndex, surfel.probe2, surfel.probeWeights.Z, surfel.normal);
            sum += Bound(pageIndex, surfel.probe3, surfel.probeWeights.W, surfel.normal);
            return sum;
        }

        Vector3 Bound(int pageIndex, int probe, float weight, Vector3 normal)
        {
            if (probe < 0 || weight <= 0.0f)
            {
                return Vector3.Zero;
            }
            return weight * Vector3.Max(Vector3.Zero, m_Probes[pageIndex][probe].EvaluateIrradianceOverPi(normal));
        }

        // E_sky/pi = sum T_i L_i with the uniform sky's radiance coefficients L_00 = 4pi Y00 L, L_1m = 0.
        Vector3 SkyTransfer(in BakeSurfel surfel)
        {
            float l00 = 4.0f * MathF.PI * 0.2820947917f;
            return MathF.Max(0.0f, surfel.skyTransfer.X * l00) * m_Scene.skyRadiance;
        }

        void Gather()
        {
            int count = m_Profile.gatherDirectionCount;
            for (int p = 0; p < m_Pages.Count; ++p)
            {
                BakePage page = m_Pages[p];
                for (int b = 0; b < page.bricks.Count; ++b)
                {
                    BakeBrick brick = page.bricks[b];
                    for (int probe = 0; probe < BrickLayout.ProbesPerBrick; ++probe)
                    {
                        int rotation = TransportBake.LatticeRotation(brick.probePositions[probe], m_Profile.finestSpacing);
                        var accumulator = new SphericalAccumulator();
                        for (int i = 0; i < count; ++i)
                        {
                            uint source = brick.sources[probe * count + i];
                            accumulator.Add(SourceRadiance(page, source), ProbeDirections.Direction(i, count, rotation));
                        }
                        ProbeCoefficients coefficients = accumulator.Resolve();
                        int global = b * BrickLayout.ProbesPerBrick + probe;
                        m_Probes[p][global] = m_Quantized ? Quantize(coefficients, global) : coefficients;
                    }
                }
            }
        }

        Vector3 SourceRadiance(BakePage page, uint source)
        {
            if (source == ProbeSourceReference.Sky)
            {
                return m_Scene.skyRadiance;
            }
            if (source == ProbeSourceReference.Absorb)
            {
                return Vector3.Zero;
            }
            int dependency = ProbeSourceReference.Dependency(source);
            PageCoord coord = dependency == 0 ? page.coord : page.dependencies[dependency - 1];
            return m_Outgoing[m_PageIndex[coord]][ProbeSourceReference.SurfelIndex(source)];
        }

        static ProbeCoefficients Quantize(in ProbeCoefficients coefficients, int texel)
        {
            Vector3 zeroOrder = PackedRadiance.Quantize(coefficients.zeroOrder);
            int x = texel % 64, y = texel / 64 % 64, z = texel / 4096;
            float dither = RatioEncoding.DitherOffset(x, y, z);
            Vector3 Channel(Vector3 firstOrder, float zero, float rawZero)
            {
                Vector3 ratio = RatioEncoding.Ratio(firstOrder, rawZero);
                var decoded = new Vector3(
                    RatioEncoding.Decode(RatioEncoding.Encode(ratio.X, dither)),
                    RatioEncoding.Decode(RatioEncoding.Encode(ratio.Y, dither)),
                    RatioEncoding.Decode(RatioEncoding.Encode(ratio.Z, dither)));
                return decoded * zero;
            }
            return new ProbeCoefficients
            {
                zeroOrder = zeroOrder,
                firstOrderRed = Channel(coefficients.firstOrderRed, zeroOrder.X, coefficients.zeroOrder.X),
                firstOrderGreen = Channel(coefficients.firstOrderGreen, zeroOrder.Y, coefficients.zeroOrder.Y),
                firstOrderBlue = Channel(coefficients.firstOrderBlue, zeroOrder.Z, coefficients.zeroOrder.Z),
            };
        }
    }
}
