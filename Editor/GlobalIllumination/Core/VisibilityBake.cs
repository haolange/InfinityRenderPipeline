using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The cooked visibility of every shadow-casting light at every surfel: the fraction of shadow rays from the surfel
    /// (offset half its radius along its normal) that reach the light, area-like lights with more rays spread over the source.
    /// Only occluders block a ray (BakeSurface.Occludes: a shadow-casting surface the light's culling mask and caster layers
    /// take), and a ray passes at most four excluded surfaces, as the runtime ray producer does.
    /// A light that casts no shadow stores no values (its runs are constant), and a local light whose range does not touch the
    /// page has no run (the runtime creates runs by the same rule). The runtime's visibility backends produce the same
    /// quantity into the same cache; a cooked run is its initial value.
    /// </summary>
    public static class VisibilityBake
    {
        const float DirectionalShadowDistance = 1e5f;
        const int FilterPasses = 4;

        static bool Blocked(BakeScene scene, IRayCaster caster, in BakeLight light, Vector3 origin, Vector3 direction, float distance)
        {
            float start = 0.0f;
            for (int attempt = 0; attempt < FilterPasses; ++attempt)
            {
                if (!caster.TraceClosest(origin + direction * start, direction, distance - start, out RayHit hit))
                {
                    return false;
                }
                if (scene.surfaces[hit.triangle].Occludes(light))
                {
                    return true;
                }
                start += hit.distance + 1e-3f;
                if (start >= distance)
                {
                    return false;
                }
            }
            return false;
        }

        public static void Bake(BakeScene scene, List<BakePage> pages, IRayCaster caster, in BakeSettings settings)
        {
            foreach (BakePage page in pages)
            {
                page.visibility.Clear();
                page.lightReaches.Clear();
                Vector3 pageMin = PageAddress.OriginOf(page.coord);
                Vector3 pageMax = pageMin + new Vector3(PageAddress.PageSize);
                foreach (BakeLight light in scene.lights)
                {
                    Vector3 outside = Vector3.Max(Vector3.Max(pageMin - light.position, light.position - pageMax), Vector3.Zero);
                    bool reaches = light.kind == EBakeLightKind.Directional || outside.LengthSquared() <= light.range * light.range;
                    page.lightReaches.Add(reaches);
                    if (!light.castShadows || !reaches)
                    {
                        page.visibility.Add(null);
                        continue;
                    }
                    var values = new byte[page.surfels.Count];
                    int rays = light.size > 0.0f ? settings.areaVisibilityRays : settings.punctualVisibilityRays;
                    for (int s = 0; s < values.Length; ++s)
                    {
                        BakeSurfel surfel = page.surfels[s];
                        Vector3 origin = surfel.position + surfel.normal * (0.5f * surfel.radius + 1e-3f);
                        int lit = 0;
                        for (int r = 0; r < rays; ++r)
                        {
                            Vector3 jitter = ProbeDirections.Fibonacci(r, rays) * light.size;
                            if (light.kind == EBakeLightKind.Directional)
                            {
                                Vector3 toLight = Vector3.Normalize(-light.direction + jitter);
                                // A directional shadow reaches across the whole scene, like the runtime ray producer's.
                                lit += Blocked(scene, caster, light, origin, toLight, DirectionalShadowDistance) ? 0 : 1;
                            }
                            else
                            {
                                Vector3 delta = light.position + jitter - origin;
                                float distance = delta.Length();
                                lit += distance <= 1e-4f || !Blocked(scene, caster, light, origin, delta / distance, distance - 1e-3f) ? 1 : 0;
                            }
                        }
                        values[s] = (byte)Math.Clamp((int)MathF.Round(lit * 255.0f / rays), 0, 255);
                    }
                    page.visibility.Add(values);
                }
            }
        }
    }
}
