using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using InfinityTech.Rendering.GlobalIllumination.Editor;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class SurfelClustersTests
    {
        private static readonly GlobalIlluminationProfile s_Standard = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Standard);

        private static List<BakePage> Build(BakeScene scene)
        {
            var caster = new BvhRayCaster(scene);
            List<BakePage> pages = ProbePlacement.Place(scene, SurfelGeneration.Generate(scene, caster, s_Standard.surfelSpacing), s_Standard);
            SurfelClusters.Build(pages, caster, s_Standard);
            return pages;
        }

        private static List<BakeSurfel> Members(BakePage page, int cluster)
        {
            uint range = page.clusters[page.surfels.Count + cluster].members;
            var members = new List<BakeSurfel>();
            for (int i = 0; i < SurfelClusterRecord.Count(range); ++i)
            {
                members.Add(page.surfels[(int)page.clusters[SurfelClusterRecord.First(range) + i].members]);
            }
            return members;
        }

        // Every surfel is in the page's list once, and lies in the range of its parent, of that one's parent, and so on.
        [Test]
        public void Clusters_NestAsRangesOfTheSurfelList()
        {
            int clusters = 0, deepest = 0;
            foreach (BakePage page in Build(BakeTestScenes.Furnace(Vector3.Zero)))
            {
                clusters += page.clusterCount;
                var places = new int[page.surfels.Count];
                System.Array.Fill(places, -1);
                for (int i = 0; i < page.surfels.Count; ++i)
                {
                    Assert.AreEqual(-1, places[page.clusters[i].members]);
                    places[page.clusters[i].members] = i;
                }
                for (int s = 0; s < page.surfels.Count; ++s)
                {
                    int level = 0;
                    for (uint parent = page.clusters[s].parent; parent != 0u; parent = page.clusters[page.surfels.Count + SurfelClusterRecord.ParentCluster(parent)].parent)
                    {
                        Assert.Greater(SurfelClusterRecord.ParentLevel(parent), level);
                        level = SurfelClusterRecord.ParentLevel(parent);
                        uint range = page.clusters[page.surfels.Count + SurfelClusterRecord.ParentCluster(parent)].members;
                        Assert.That(places[s], Is.InRange(SurfelClusterRecord.First(range), SurfelClusterRecord.First(range) + SurfelClusterRecord.Count(range) - 1));
                    }
                    deepest = System.Math.Max(deepest, level);
                }
            }
            Assert.Greater(clusters, 0);
            Assert.AreEqual(GatherSamples.ClusterLevelCount, deepest);
        }

        // A cluster holds surfaces of one facing that see each other: none spans the thin wall between two rooms that share a
        // floor, and the lamp panel is never averaged with the ceiling.
        [Test]
        public void Clusters_KeepWallsAndLampsApart()
        {
            foreach (BakePage page in Build(BakeTestScenes.DividedRoom(0.3f, 0.05f, false)))
            {
                for (int c = 0; c < page.clusterCount; ++c)
                {
                    List<BakeSurfel> members = Members(page, c);
                    foreach (BakeSurfel surfel in members)
                    {
                        Assert.Greater(Vector3.Dot(surfel.normal, members[0].normal), 0.5f);
                        bool inside = surfel.position.Y > -0.1f && surfel.position.Y < 4.1f && members[0].position.Y > -0.1f && members[0].position.Y < 4.1f;
                        if (inside && System.MathF.Abs(surfel.normal.X) < 0.5f && System.MathF.Abs(surfel.position.Z) < 5.0f && System.MathF.Abs(members[0].position.Z) < 5.0f)
                        {
                            Assert.AreEqual(members[0].position.X < 0.3f, surfel.position.X < 0.3f, $"cluster {c} spans the wall at {surfel.position}");
                        }
                    }
                }
            }
            foreach (BakePage page in Build(BakeTestScenes.Furnace(Vector3.Zero)))
            {
                for (int c = 0; c < page.clusterCount; ++c)
                {
                    List<BakeSurfel> members = Members(page, c);
                    Assert.IsTrue(members.TrueForAll(surfel => surfel.emission != Vector3.Zero == (members[0].emission != Vector3.Zero)));
                }
            }
        }
    }
}
