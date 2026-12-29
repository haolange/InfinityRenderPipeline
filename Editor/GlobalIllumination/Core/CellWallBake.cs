using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The walls of a probe cell (CellWallRecord). Every two of its valid corners that do not see each other are kept apart by a
    /// surface; the walls are the planes of such surfaces, at most three, chosen one by one for the most pairs they still keep
    /// apart. A plane counts for a pair only where one of the scene's surfaces stands at the pair's crossing: the front of a
    /// cabinet does not become the wall behind it. The planes cut the cell into parts, and a receiver in a part reads the
    /// corners in it and those they see. A part without a corner reads all, by their depth moments.
    /// </summary>
    public static class CellWallBake
    {
        private const int PairCount = 28;
        // Of the distance between two corners: how far from a plane the surface that belongs to it may stand (curved walls).
        private const float CrossingTolerance = 0.08f;

        /// <param name="brickOrigin">The brick's first lattice point, where the record's planes count from.</param>
        /// <returns>Whether any two corners, valid or not, are kept apart.</returns>
        public static bool Resolve(IRayCaster caster, ReadOnlySpan<Vector3> corners, ReadOnlySpan<bool> valid, Vector3 brickOrigin, float spacing, out CellWallRecord walls)
        {
            walls = default;
            // Bit j of open[i]: valid corners i and j see each other.
            Span<uint> open = stackalloc uint[8];
            Span<(int first, int second)> pairs = stackalloc (int, int)[PairCount];
            Span<(Vector3 normal, float offset)> planes = stackalloc (Vector3, float)[2 * PairCount];
            open.Clear();
            int pairCount = 0, planeCount = 0;
            bool blocked = false;
            for (int i = 0; i < 8; ++i)
                for (int j = i + 1; j < 8; ++j)
                {
                    Vector3 delta = corners[j] - corners[i];
                    float length = delta.Length();
                    if (length <= 1e-5f || !caster.TraceClosest(corners[i], delta / length, length, out RayHit hit))
                    {
                        if (valid[i] && valid[j])
                        {
                            open[i] |= 1u << j;
                            open[j] |= 1u << i;
                        }
                        continue;
                    }
                    blocked = true;
                    if (!valid[i] || !valid[j])
                    {
                        continue;
                    }
                    pairs[pairCount++] = (i, j);
                    AddPlane(planes, ref planeCount, hit, spacing);
                    if (caster.TraceClosest(corners[j], -delta / length, length, out hit))
                    {
                        AddPlane(planes, ref planeCount, hit, spacing);
                    }
                }
            if (pairCount == 0)
            {
                return blocked;
            }

            // Bit p of keeps[k]: plane k keeps pair p apart.
            Span<uint> keeps = stackalloc uint[planeCount];
            for (int k = 0; k < planeCount; ++k)
            {
                keeps[k] = 0u;
                for (int p = 0; p < pairCount; ++p)
                {
                    keeps[k] |= KeepsApart(caster, planes[k], corners[pairs[p].first], corners[pairs[p].second]) ? 1u << p : 0u;
                }
            }
            Span<(Vector3 normal, float offset)> chosen = stackalloc (Vector3, float)[CellWallRecord.MaxPlanes];
            int chosenCount = 0;
            uint remaining = uint.MaxValue;
            while (chosenCount < CellWallRecord.MaxPlanes)
            {
                int best = -1, most = 0;
                for (int k = 0; k < planeCount; ++k)
                {
                    int count = CountSetBits(keeps[k] & remaining);
                    if (count > most)
                    {
                        most = count;
                        best = k;
                    }
                }
                if (best < 0)
                {
                    break;
                }
                remaining &= ~keeps[best];
                chosen[chosenCount++] = planes[best];
            }
            if (chosenCount == 0)
            {
                return blocked;
            }

            Span<uint> parts = stackalloc uint[8];
            uint all = 0u;
            for (int i = 0; i < 8; ++i)
            {
                parts[i] = 0u;
                for (int k = 0; k < chosenCount; ++k)
                {
                    parts[i] |= Vector3.Dot(chosen[k].normal, corners[i]) > chosen[k].offset ? 1u << k : 0u;
                }
                all |= valid[i] ? 1u << i : 0u;
            }
            ulong readable = 0ul;
            bool any = false;
            for (int part = 0; part < 8; ++part)
            {
                uint seen = 0u;
                for (int i = 0; i < 8; ++i)
                {
                    seen |= valid[i] && parts[i] == part ? 1u << i | open[i] : 0u;
                }
                any |= seen != 0u && seen != all;
                readable |= (ulong)(seen != 0u ? seen : 0xFFu) << (8 * part);
            }
            if (any)
            {
                for (int k = 0; k < chosenCount; ++k)
                {
                    walls.SetPlane(k, chosen[k].normal, (chosen[k].offset - Vector3.Dot(chosen[k].normal, brickOrigin)) / spacing);
                }
                walls.SetReadable(readable);
            }
            return blocked;
        }

        private static int CountSetBits(uint value)
        {
            int count = 0;
            while (value != 0u)
            {
                value &= value - 1u;
                ++count;
            }
            return count;
        }

        private static void AddPlane(Span<(Vector3 normal, float offset)> planes, ref int count, in RayHit hit, float spacing)
        {
            float offset = Vector3.Dot(hit.normal, hit.position);
            for (int k = 0; k < count; ++k)
            {
                if (Vector3.Dot(planes[k].normal, hit.normal) > 0.9999f && MathF.Abs(planes[k].offset - offset) < 1e-3f * spacing)
                {
                    return;
                }
            }
            planes[count++] = (hit.normal, offset);
        }

        private static bool KeepsApart(IRayCaster caster, (Vector3 normal, float offset) plane, Vector3 a, Vector3 b)
        {
            float first = Vector3.Dot(plane.normal, a) - plane.offset, second = Vector3.Dot(plane.normal, b) - plane.offset;
            if (first > 0.0f == second > 0.0f)
            {
                return false;
            }
            float crossing = first / (first - second);
            float from = MathF.Max(crossing - CrossingTolerance, 0.0f), to = MathF.Min(crossing + CrossingTolerance, 1.0f);
            Vector3 delta = b - a;
            float length = delta.Length();
            return caster.TraceAny(a + from * delta, delta / length, (to - from) * length);
        }
    }
}
