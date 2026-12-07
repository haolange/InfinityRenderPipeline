using System;
using Unity.Mathematics;
using InfinityTech.Core.Geometry;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>
    /// What an entity's world box derives from: its mesh bounds in object space and a margin in world meters (the vertex
    /// displacement of its materials). The margin grows the transformed box, so it holds at any scale and rotation.
    /// </summary>
    public struct MeshEntityBounds : IEquatable<MeshEntityBounds>
    {
        public BoundingBox local;
        public float worldMargin;

        public MeshEntityBounds(in BoundingBox local, float worldMargin)
        {
            this.local = local;
            this.worldMargin = worldMargin;
        }

        public BoundingBox ToWorld(in float4x4 localToWorld)
        {
            BoundingBox world = BoundingBox.Transform(local, localToWorld);
            world.extents += worldMargin;
            return world;
        }

        public bool Equals(MeshEntityBounds other) => local.Equals(other.local) && worldMargin == other.worldMargin;

        public override bool Equals(object other) => other is MeshEntityBounds bounds && Equals(bounds);

        public override int GetHashCode() => local.GetHashCode() ^ worldMargin.GetHashCode();
    }
}
