using System;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Core;

namespace InfinityTech.Rendering.Pipeline
{
    // Environment lighting source for cameras without physical atmosphere (Preview).
    // Resolves visible preview probes -> global unity_SpecCube0 -> non-placeholder custom reflection cubemap -> studio procedural fallback.
    internal readonly struct PreviewEnvironmentSource : IEquatable<PreviewEnvironmentSource>
    {
        private static readonly int s_UnitySpecCube0ID = Shader.PropertyToID("unity_SpecCube0");
        private static readonly int s_UnitySpecCube0HDRID = Shader.PropertyToID("unity_SpecCube0_HDR");
        private const string PlaceholderPrefabCubemapName = "DefaultReflectionForPrefabMode";

        internal readonly Texture cubemap;
        internal readonly Vector4 hdrDecodeValues;
        internal readonly ulong textureId;
        internal readonly uint updateCount;

        internal bool hasCubemap => cubemap != null;

        private PreviewEnvironmentSource(Texture cubemap, Vector4 hdrDecodeValues)
        {
            this.cubemap = cubemap;
            this.hdrDecodeValues = NormalizeHDRDecode(hdrDecodeValues);
            textureId = cubemap != null ? UnityEntityId.ToUInt64(cubemap) : 0ul;
            updateCount = cubemap != null ? cubemap.updateCount : 0u;
        }

        internal static PreviewEnvironmentSource Resolve(in CullingResults cullingResults)
        {
            var visibleProbes = cullingResults.visibleReflectionProbes;
            for (int i = 0; i < visibleProbes.Length; ++i)
            {
                Texture probeTexture = visibleProbes[i].texture;
                if (IsUsableCubemap(probeTexture))
                {
                    return new PreviewEnvironmentSource(probeTexture, visibleProbes[i].hdrData);
                }
            }

            Texture globalCube = Shader.GetGlobalTexture(s_UnitySpecCube0ID);
            if (IsUsableCubemap(globalCube))
            {
                return new PreviewEnvironmentSource(globalCube, Shader.GetGlobalVector(s_UnitySpecCube0HDRID));
            }

            Texture customCube = RenderSettings.customReflectionTexture;
            if (IsUsableCubemap(customCube)
                && !ReferenceEquals(customCube, ReflectionProbe.defaultTexture)
                && !string.Equals(customCube.name, PlaceholderPrefabCubemapName, StringComparison.Ordinal))
            {
                return new PreviewEnvironmentSource(customCube, CubeFilterUtilityData.LinearHDRDecode);
            }

            return default;
        }

        private static bool IsUsableCubemap(Texture texture)
            => texture != null && texture.dimension == TextureDimension.Cube && texture.width >= 8;

        private static Vector4 NormalizeHDRDecode(Vector4 decode)
            => decode.x == 0.0f && decode.y == 0.0f ? CubeFilterUtilityData.LinearHDRDecode : decode;

        public bool Equals(PreviewEnvironmentSource other)
        {
            return textureId == other.textureId
                && updateCount == other.updateCount
                && hdrDecodeValues.Equals(other.hdrDecodeValues);
        }

        public override bool Equals(object obj) => obj is PreviewEnvironmentSource other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 23 + textureId.GetHashCode();
                hash = hash * 23 + updateCount.GetHashCode();
                hash = hash * 23 + hdrDecodeValues.GetHashCode();
                return hash;
            }
        }
    }
}
