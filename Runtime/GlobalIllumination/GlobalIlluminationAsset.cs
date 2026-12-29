using Unity.Collections;
using UnityEngine;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// One cooked global illumination payload of a scene volume at one profile. The payload is a binary TextAsset the
    /// runtime maps without copying (PayloadReader over TextAsset.GetData); the baker writes it, nothing else does.
    /// </summary>
    [HelpURL(InfinityTech.Core.InfinityDocumentation.BaseUrl + "global-illumination.md")]
    public sealed class GlobalIlluminationAsset : ScriptableObject
    {
        [SerializeField] private EGlobalIlluminationProfile m_Profile;
        [SerializeField] private TextAsset m_Payload;

        public EGlobalIlluminationProfile profile => m_Profile;

        public TextAsset payload => m_Payload;

        /// <summary>The payload bytes, valid while the TextAsset lives and is not reimported.</summary>
        public NativeArray<byte> ReadPayload() => m_Payload.GetData<byte>();

        internal void Assign(EGlobalIlluminationProfile cookedProfile, TextAsset cookedPayload)
        {
            m_Profile = cookedProfile;
            m_Payload = cookedPayload;
        }
    }
}
