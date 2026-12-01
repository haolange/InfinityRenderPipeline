using System;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Volume
{
    public enum ESpecularOcclusionMode
    {
        None = 0,
        RoughnessAware = 1,
        BentNormal = 2
    }

    [Serializable]
    public sealed class SpecularOcclusionModeParameter : VolumeParameter<ESpecularOcclusionMode>
    {
        public SpecularOcclusionModeParameter(ESpecularOcclusionMode value, bool overrideState = false)
            : base(value, overrideState)
        {
        }
    }
}
