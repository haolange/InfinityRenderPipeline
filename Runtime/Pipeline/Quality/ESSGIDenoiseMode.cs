using System;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    public enum ESSGIDenoiseMode
    {
        SVGF = 0,
        TwoPhase = 1
    }

    [Serializable]
    public sealed class SSGIDenoiseModeParameter : VolumeParameter<ESSGIDenoiseMode>
    {
        public SSGIDenoiseModeParameter(ESSGIDenoiseMode value, bool overrideState = false)
            : base(value, overrideState)
        {
        }
    }
}
