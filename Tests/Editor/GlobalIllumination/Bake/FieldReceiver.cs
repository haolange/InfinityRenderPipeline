using System;
using System.Collections.Generic;
using System.Numerics;
using InfinityTech.Rendering.GlobalIllumination.Editor;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    // What a surface point reads of a solved field: SampleGlobalIllumination and EvaluateProbeMoments
    // (GlobalIlluminationSampling.hlsl, GlobalIlluminationCommon.hlsl) on the reference solver's probes.
    internal sealed class FieldReceiver
    {
        // GlobalIlluminationUniform.biasParams, in finest spacings.
        private const float NormalBias = 0.3f, ViewBias = 0.1f;

        private readonly BakeResult m_Result;
        private readonly ReferenceSolver m_Solver;
        private readonly GlobalIlluminationProfile m_Profile;
        private readonly Dictionary<PageCoord, int> m_Pages = new Dictionary<PageCoord, int>();

        public FieldReceiver(BakeResult result, ReferenceSolver solver, in GlobalIlluminationProfile profile)
        {
            m_Result = result;
            m_Solver = solver;
            m_Profile = profile;
            for (int i = 0; i < result.pages.Count; ++i)
            {
                m_Pages.Add(result.pages[i].coord, i);
            }
        }

        // E / pi, red channel.
        public float Sample(Vector3 surface, Vector3 normal, Vector3 view)
        {
            Vector3 position = surface + normal * (NormalBias * m_Profile.finestSpacing) + view * (ViewBias * m_Profile.finestSpacing);
            PageCoord coord = PageAddress.CoordOf(position);
            int pageIndex = m_Pages[coord];
            BakePage page = m_Result.pages[pageIndex];
            Vector3 pageOrigin = PageAddress.OriginOf(coord), local = position - pageOrigin;
            (int x, int y, int z) cell = BrickLayout.IndexCell(local, m_Profile.finestBrickSize, m_Profile.indexResolution);
            BrickLayout.TryDecodeIndexEntry(page.index[BrickLayout.IndexOf(cell.x, cell.y, cell.z, m_Profile.indexResolution)], out int brickIndex, out int level, out _);
            BakeBrick brick = page.bricks[brickIndex];
            float spacing = BrickLayout.Spacing(m_Profile.finestSpacing, level);
            Vector3 brickOrigin = new Vector3(brick.originX, brick.originY, brick.originZ) * m_Profile.finestBrickSize;
            Vector3 uvw = Vector3.Clamp((local - brickOrigin) / spacing, Vector3.Zero, new Vector3(4.0f));
            int cx = Math.Min((int)uvw.X, 3), cy = Math.Min((int)uvw.Y, 3), cz = Math.Min((int)uvw.Z, 3);
            Vector3 f = uvw - new Vector3(cx, cy, cz);
            bool boundary = ((brick.boundaryCells >> (cx + 4 * (cy + 4 * cz))) & 1ul) != 0ul;
            Span<ProbeCorner> corners = stackalloc ProbeCorner[8];
            var fast = new ProbeCoefficients();
            uint readable = brick.cellWalls[cx + 4 * (cy + 4 * cz)].Readable(uvw);
            for (int c = 0; c < 8; ++c)
            {
                int ox = c & 1, oy = (c >> 1) & 1, oz = c >> 2;
                int probe = BrickLayout.ProbeIndex(cx + ox, cy + oy, cz + oz);
                Vector3 toCorner = brick.probePositions[probe] + brick.virtualOffsets[probe] - position;
                float distance = toCorner.Length();
                Vector3 direction = distance > 1e-4f ? toCorner / distance : normal;
                ushort depth = brick.depth[probe * 16 + DepthTexel(-direction)];
                corners[c] = new ProbeCorner
                {
                    coefficients = m_Solver.Probe(pageIndex, brickIndex * BrickLayout.ProbesPerBrick + probe),
                    trilinear = (ox == 1 ? f.X : 1.0f - f.X) * (oy == 1 ? f.Y : 1.0f - f.Y) * (oz == 1 ? f.Z : 1.0f - f.Z),
                    valid = brick.valid[probe] && ((readable >> c) & 1u) != 0u,
                    depthMean = (depth & 0xFF) / 255.0f,
                    depthMeanSquare = (depth >> 8) / 255.0f,
                    distance = distance,
                    facing = Vector3.Dot(direction, normal),
                };
                fast.zeroOrder += corners[c].trilinear * corners[c].coefficients.zeroOrder;
                fast.firstOrderRed += corners[c].trilinear * corners[c].coefficients.firstOrderRed;
            }
            ProbeCoefficients moments = boundary ? ProbeInterpolation.BlendBoundary(corners, spacing) : fast;
            return MathF.Max(0.0f, moments.EvaluateIrradianceOverPi(normal).X);
        }

        // EncodeProbeOctahedral's texel of the 4 x 4 depth map.
        private static int DepthTexel(Vector3 d)
        {
            d /= MathF.Abs(d.X) + MathF.Abs(d.Y) + MathF.Abs(d.Z);
            float x = d.X, y = d.Y;
            if (d.Z < 0.0f)
            {
                x = (1.0f - MathF.Abs(d.Y)) * (d.X >= 0.0f ? 1.0f : -1.0f);
                y = (1.0f - MathF.Abs(d.X)) * (d.Y >= 0.0f ? 1.0f : -1.0f);
            }
            return Math.Min((int)((y * 0.5f + 0.5f) * 4.0f), 3) * 4 + Math.Min((int)((x * 0.5f + 0.5f) * 4.0f), 3);
        }
    }
}
