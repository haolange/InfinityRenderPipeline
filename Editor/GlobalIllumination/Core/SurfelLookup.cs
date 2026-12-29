using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The cooked surfel a ray's hit reads (SurfelGrid): the hit moves along its surface's normal by PageAddress.SurfaceBias as
    /// a surfel does, its page is the one it then lies in, and the surfel is the nearest one on the hit's side of the
    /// hit's capture owner. A hit without a matching surfel absorbs.
    /// </summary>
    internal sealed class SurfelLookup
    {
        private readonly Dictionary<PageCoord, BakePage> m_Pages = new Dictionary<PageCoord, BakePage>();
        private readonly Dictionary<PageCoord, SurfelPoint[]> m_Points = new Dictionary<PageCoord, SurfelPoint[]>();
        private readonly GlobalIlluminationProfile m_Profile;

        public SurfelLookup(List<BakePage> pages, in GlobalIlluminationProfile profile)
        {
            m_Profile = profile;
            foreach (BakePage page in pages)
            {
                Vector3 origin = PageAddress.OriginOf(page.coord);
                var points = new SurfelPoint[page.surfels.Count];
                for (int i = 0; i < points.Length; ++i)
                {
                    BakeSurfel surfel = page.surfels[i];
                    points[i] = new SurfelPoint { position = surfel.position - origin, normal = surfel.normal, owner = surfel.owner };
                }
                m_Pages.Add(page.coord, page);
                m_Points.Add(page.coord, points);
            }
        }

        // RayHit.normal is on the side the ray came from.
        private static Vector3 FrontSide(in RayHit hit) => hit.position + hit.normal * PageAddress.SurfaceBias;

        public static PageCoord PageOf(in RayHit hit) => PageAddress.CoordOf(FrontSide(hit));

        public bool TryGetPage(PageCoord coord, out BakePage page) => m_Pages.TryGetValue(coord, out page);

        // The hit's surfel in its page, a cooked one, or SurfelGrid.NoSurfel.
        public int Select(PageCoord hitPage, in RayHit hit, Vector3 direction)
        {
            return SurfelGrid.Select(FrontSide(hit) - PageAddress.OriginOf(hitPage), hit.normal, direction, hit.owner, m_Pages[hitPage].cellRanges,
                m_Points[hitPage], m_Profile.surfelSpacing, m_Profile.finestBrickSize, m_Profile.indexResolution);
        }
    }
}
