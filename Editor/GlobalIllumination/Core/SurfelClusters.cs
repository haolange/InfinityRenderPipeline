using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The clusters of every page's surfels (SurfelClusterRecord). Level k = 1 .. GatherSamples.ClusterLevelCount bins the
    /// surfels and lower clusters by a voxel of 2^k surfel spacings, the dominant axis of their normal and whether they emit:
    /// a lamp is never averaged into the ceiling around it. A bin splits, from its largest piece, into groups that see that
    /// piece, as SurfelGeneration splits a surfel's voxel, so no cluster spans a wall or two storeys. A group of one makes no
    /// cluster. A voxel lies within one voxel of the next level, so the clusters nest and the page's surfels have an order in
    /// which each is one range.
    /// </summary>
    public static class SurfelClusters
    {
        private sealed class Node
        {
            // The page-local surfel, or the cluster's index and children.
            public int surfel, cluster = -1;
            public List<Node> children;
            public int count;
            public (int x, int y, int z) voxel;
            public Vector3 position, normal;
            public float area;
            public bool emissive;
        }

        public static void Build(List<BakePage> pages, IRayCaster caster, in GlobalIlluminationProfile profile)
        {
            foreach (BakePage page in pages)
            {
                Build(page, caster, profile.surfelSpacing);
            }
        }

        private static void Build(BakePage page, IRayCaster caster, float surfelSpacing)
        {
            Vector3 origin = PageAddress.OriginOf(page.coord);
            var nodes = new List<Node>(page.surfels.Count);
            for (int i = 0; i < page.surfels.Count; ++i)
            {
                BakeSurfel surfel = page.surfels[i];
                Vector3 local = (surfel.position + surfel.normal * PageAddress.SurfaceBias - origin) / surfelSpacing;
                nodes.Add(new Node
                {
                    surfel = i, count = 1, voxel = ((int)MathF.Floor(local.X), (int)MathF.Floor(local.Y), (int)MathF.Floor(local.Z)),
                    position = surfel.position, normal = surfel.normal, area = surfel.radius * surfel.radius, emissive = surfel.emission != Vector3.Zero,
                });
            }
            var parents = new uint[page.surfels.Count];
            var clusters = new List<Node>();
            var clusterParents = new List<uint>();
            for (int level = 1; level <= GatherSamples.ClusterLevelCount; ++level)
            {
                var bins = new Dictionary<(int, int, int, int, bool), List<Node>>();
                // Bins in the order their first node appears: the clusters are reproducible.
                var order = new List<List<Node>>();
                foreach (Node node in nodes)
                {
                    node.voxel = (node.voxel.x >> 1, node.voxel.y >> 1, node.voxel.z >> 1);
                    var key = (node.voxel.x, node.voxel.y, node.voxel.z, SurfelGeneration.DominantAxis(node.normal), node.emissive);
                    if (!bins.TryGetValue(key, out List<Node> bin))
                    {
                        bin = new List<Node>();
                        bins.Add(key, bin);
                        order.Add(bin);
                    }
                    bin.Add(node);
                }
                nodes.Clear();
                foreach (List<Node> bin in order)
                {
                    while (bin.Count > 0)
                    {
                        Node group = TakeGroup(bin, caster);
                        nodes.Add(group);
                        if (group.children == null || group.cluster >= 0)
                        {
                            continue;
                        }
                        group.cluster = clusters.Count;
                        clusters.Add(group);
                        clusterParents.Add(0u);
                        uint parent = SurfelClusterRecord.Parent(group.cluster, level);
                        foreach (Node child in group.children)
                        {
                            if (child.cluster >= 0)
                            {
                                clusterParents[child.cluster] = parent;
                            }
                            else
                            {
                                parents[child.surfel] = parent;
                            }
                        }
                    }
                }
            }

            page.clusters = new SurfelClusterRecord[page.surfels.Count + clusters.Count];
            for (int i = 0; i < page.surfels.Count; ++i)
            {
                page.clusters[i].parent = parents[i];
            }
            int next = 0;
            foreach (Node root in nodes)
            {
                Emit(page, root, clusterParents, ref next);
            }
        }

        // The bin's largest node with every other it sees, removed from the bin: the node itself when it sees none.
        private static Node TakeGroup(List<Node> bin, IRayCaster caster)
        {
            int largest = 0;
            for (int i = 1; i < bin.Count; ++i)
            {
                largest = bin[i].area > bin[largest].area ? i : largest;
            }
            Node seed = bin[largest];
            bin.RemoveAt(largest);
            Node group = null;
            for (int i = 0; i < bin.Count; ++i)
            {
                int count = (group ?? seed).count + bin[i].count;
                if (count > SurfelClusterRecord.MaxMembers || !SurfelGeneration.Visible(caster, seed.position, seed.normal, bin[i].position, bin[i].normal))
                {
                    continue;
                }
                group ??= new Node { children = new List<Node> { seed }, voxel = seed.voxel, emissive = seed.emissive };
                group.children.Add(bin[i]);
                group.count = count;
                bin.RemoveAt(i--);
            }
            if (group == null)
            {
                return seed;
            }
            foreach (Node child in group.children)
            {
                group.area += child.area;
                group.position += child.area * child.position;
                group.normal += child.area * child.normal;
            }
            group.position /= group.area;
            group.normal = Vector3.Normalize(group.normal);
            return group;
        }

        // Appends the node's surfels to the page's list, depth first: every cluster below it is a range.
        private static void Emit(BakePage page, Node node, List<uint> clusterParents, ref int next)
        {
            int first = next;
            if (node.children == null)
            {
                page.clusters[next++].members = (uint)node.surfel;
                return;
            }
            foreach (Node child in node.children)
            {
                Emit(page, child, clusterParents, ref next);
            }
            page.clusters[page.surfels.Count + node.cluster] = new SurfelClusterRecord { members = SurfelClusterRecord.Range(first, next - first), parent = clusterParents[node.cluster] };
        }
    }
}
