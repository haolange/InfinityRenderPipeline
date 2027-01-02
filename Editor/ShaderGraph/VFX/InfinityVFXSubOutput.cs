using UnityEditor.VFX;
using UnityEngine;
using static UnityEditor.VFX.VFXAbstractRenderedOutput;
using System.Collections.Generic;

namespace UnityEditor.Rendering.Infinity.ShaderGraph
{
    internal sealed class InfinityVFXSubOutput : VFXSRPSubOutput
    {
        internal enum EParticleStage { T0, T2 }
        internal enum EParticleLighting { Unlit, Lit }

        [VFXSetting, SerializeField] private EParticleStage stage = EParticleStage.T2;
        [VFXSetting, SerializeField] private bool halfResolution = false;
        [VFXSetting, SerializeField] private EParticleLighting lighting = EParticleLighting.Unlit;

        public override bool supportsSortingPriority => !halfResolution || owner.isBlendModeOpaque;

        public override string GetRenderQueueStr()
        {
            if (owner.isBlendModeOpaque)
                return base.GetRenderQueueStr();
            if (halfResolution)
                return "Transparent+2000";

            // Infinity reserves queues below Transparent for opaque geometry.
            int priority = Mathf.Clamp(owner.GetMaterialSortingPriority(), -50, 50);
            return $"Transparent+{priority + 50}";
        }

        public override string GetBlendModeStr() => owner.blendMode switch
        {
            BlendMode.Additive => "Blend SrcAlpha One, Zero One",
            BlendMode.Alpha => "Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha",
            _ => base.GetBlendModeStr()
        };

        public override IEnumerable<KeyValuePair<string, VFXShaderWriter>> GetStencilStateOverridesStr()
        {
            var defines = new VFXShaderWriter();
            if (lighting == EParticleLighting.Lit)
                defines.WriteLine("#define INFINITY_PARTICLE_LIT 1");
            if (!owner.isBlendModeOpaque && stage == EParticleStage.T0)
            {
                defines.WriteLine("#pragma multi_compile _ _VOLUMETRIC_FOG");
                defines.WriteLine("#pragma multi_compile _ _AERIAL_PERSPECTIVE");
            }
            yield return new KeyValuePair<string, VFXShaderWriter>("${InfinityParticleDefines}", defines);
            var passName = new VFXShaderWriter();
            passName.Write(owner.isBlendModeOpaque ? "\"RasterForwardPass\"" : $"\"RasterTranslucent{stage}Pass\"");
            yield return new KeyValuePair<string, VFXShaderWriter>("${VFXPassForward}", passName);
        }

        public override string GetRenderPipelineTagStr() => InfinityTarget.kPipelineTag;
    }
}
