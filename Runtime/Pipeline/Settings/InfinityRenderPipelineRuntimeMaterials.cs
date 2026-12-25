using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    [Serializable]
    [SupportedOnRenderPipeline(typeof(InfinityRenderPipelineAsset))]
    public sealed class InfinityRenderPipelineRuntimeMaterials : IRenderPipelineResources, IRenderPipelineGraphicsSettings
    {
        [SerializeField] private int m_Version = 1;
        public int version => m_Version;
        public bool isAvailableInPlayerBuild => true;

        [ResourcePath("Runtime/Resources/Materials/M_Blit.mat")]
        public Material blitMaterial;

        [ResourcePath("Shaders/Surface/Surface.infinityshader")]
        public Shader defaultLitShader;

        [ResourcePath("Shaders/Surface/Unlit.infinityshader")]
        public Shader defaultUnlitShader;

        [ResourcePath("Runtime/Resources/Materials/M_DefaultUnlit.mat")]
        public Material defaultUnlitMaterial;
    }
}
