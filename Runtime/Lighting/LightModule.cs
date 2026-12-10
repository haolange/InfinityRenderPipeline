using System;
using InfinityTech.Core;
using InfinityTech.Component;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MeshPipeline;

namespace InfinityTech.Rendering.LightPipeline
{
    /// <summary>
    /// The light module of the scene world. Persistent layer: the light table (light entity id to its additional data,
    /// derived from the component registry), the cookie atlas and the cached local shadow atlas. View layer: the light
    /// context, rebuilt for each camera from that camera's culling results and valid until the next camera builds it. Shadow
    /// casters are the members of the pipeline's shadow caster pass, which the module receives at construction.
    /// </summary>
    internal sealed class LightModule : IDisposable
    {
        public readonly SceneTable<InfinityAdditionalLightData> table = new SceneTable<InfinityAdditionalLightData>();
        public readonly LightCookieAtlas cookieAtlas;
        public readonly LocalShadowCache shadowCache;
        public readonly LightContext context;
        // The mesh pass whose members cast shadows, in the scene world's pass table; LightContext.Build reads it next to the
        // mesh world.
        public readonly MeshPassId shadowCasterPass;

        // The longest own shadow distance of the committed local lights and the version it was derived at: the table's
        // revision (membership) and the lights' shadow distance revision (edits).
        float m_LongestShadowDistance;
        int m_LongestShadowDistanceTableRevision = -1;
        int m_LongestShadowDistanceEditRevision = -1;

        public LightModule(ResourcePool resourcePool, MeshPassId shadowCasterPass)
        {
            this.shadowCasterPass = shadowCasterPass;
            cookieAtlas = new LightCookieAtlas(resourcePool);
            shadowCache = new LocalShadowCache(resourcePool);
            context = new LightContext();
        }

        public void Prepare() => table.Prepare(InfinityAdditionalLightData.s_Registry);

        public void Commit()
        {
            table.Commit();
            var removedLights = table.removedIds;
            for (int i = 0; i < removedLights.Count; ++i)
            {
                shadowCache.EvictLight(removedLights[i]);
            }
        }

        public void Rollback() => table.Rollback();

        /// <summary>
        /// The longest shadow distance a committed local light sets, 0 when none sets one. Culling reaches it so a light that
        /// outranges the asset's Shadow Distance keeps its casters. Derived again only when the table publishes a new
        /// membership or a light's shadow distance or shape is edited.
        /// </summary>
        public float ResolveLongestShadowDistance()
        {
            int editRevision = InfinityAdditionalLightData.s_ShadowDistanceRevision;
            if (m_LongestShadowDistanceTableRevision == table.revision && m_LongestShadowDistanceEditRevision == editRevision)
            {
                return m_LongestShadowDistance;
            }
            float longest = 0.0f;
            foreach (InfinityAdditionalLightData data in table.components)
            {
                // A light destroyed after the commit leaves the table at the next scene transaction; it no longer exists.
                if (!data)
                {
                    continue;
                }
                float own = InfinityAdditionalLightData.ResolveShadowDistance(data, 0.0f);
                if (own > longest && data.shape.kind == ELightKind.Local)
                {
                    longest = own;
                }
            }
            m_LongestShadowDistance = longest;
            m_LongestShadowDistanceTableRevision = table.revision;
            m_LongestShadowDistanceEditRevision = editRevision;
            return longest;
        }

        public void Dispose()
        {
            context.Dispose();
            shadowCache.Dispose();
            cookieAtlas.Dispose();
        }
    }
}
