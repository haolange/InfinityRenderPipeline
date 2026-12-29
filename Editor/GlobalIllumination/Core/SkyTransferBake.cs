using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The sky transfer of each surfel: T_i = (1/pi) integral V(w) max(n.w, 0) Y_i(w) dw for the band 0 and band 1 real SH
    /// (InitSH2Table order: Y0, Y1 ~ y, Y2 ~ z, Y3 ~ x), estimated with cosine-weighted rays (the cosine over pi cancels the
    /// pdf). V is open sky: no caster at any distance, not only within the transport distance. A surfel whose page relights
    /// without probe feedback, or whose probe binding does not cover it, reads the sky through it, E_sky/pi = sum T_i L_i.
    /// </summary>
    public static class SkyTransferBake
    {
        public static void Bake(List<BakePage> pages, IRayCaster caster, int rayCount)
        {
            foreach (BakePage page in pages)
            {
                for (int s = 0; s < page.surfels.Count; ++s)
                {
                    BakeSurfel surfel = page.surfels[s];
                    Vector3 origin = surfel.position + surfel.normal * 1e-3f;
                    Vector4 sum = Vector4.Zero;
                    for (int i = 0; i < rayCount; ++i)
                    {
                        Vector3 w = BakeSampling.CosineHemisphere(i, rayCount, surfel.normal);
                        if (!caster.TraceAny(origin, w, TransportBake.FarDistance))
                        {
                            sum += new Vector4(0.2820947917f, 0.4886025119f * w.Y, 0.4886025119f * w.Z, 0.4886025119f * w.X);
                        }
                    }
                    surfel.skyTransfer = sum / rayCount;
                    page.surfels[s] = surfel;
                }
            }
        }
    }
}
