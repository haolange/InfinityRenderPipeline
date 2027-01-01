using System;
using InfinityTech.Core;
using InfinityTech.Component;
using InfinityTech.Rendering.Decal;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.SceneModules
{
    /// <summary>
    /// The decal module of the scene world: persistent table and the clustered decals' texture arrays. Per-camera
    /// <see cref="DecalContext"/> instances covering DBuffer, Direct GBuffer, and Clustered decals are owned per camera
    /// state.
    /// </summary>
    internal sealed class DecalModule : IDisposable
    {
        public readonly SceneTable<DecalComponent> table = new SceneTable<DecalComponent>();
        public readonly DecalTextureArray textures;

        public DecalModule(ResourcePool resourcePool)
        {
            textures = new DecalTextureArray(resourcePool);
        }

        public void Prepare() => table.Prepare(DecalComponent.s_Registry);

        public void Commit() => table.Commit();

        public void Rollback() => table.Rollback();

        public void Dispose()
        {
            textures.Dispose();
        }
    }
}
