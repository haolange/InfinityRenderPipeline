using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    internal static class VisibleLightTestUtility
    {
        // Builds the snapshot culling would capture for the light.
        public static VisibleLight FromLight(Light light)
        {
            Color tint = light.useColorTemperature ? Mathf.CorrelatedColorTemperatureToRGB(light.colorTemperature) : Color.white;
            return new VisibleLight
            {
                lightType = light.type,
                localToWorldMatrix = light.transform.localToWorldMatrix,
                range = light.range,
                spotAngle = light.spotAngle,
                finalColor = light.color.linear * tint * light.intensity,
            };
        }

        // The camera record LightContext.Build makes of a visible light: its world record (PackWorld at the culled pose)
        // turned into the camera's record (ApplyView). False for an invalid shape or a light faded out by distance.
        public static bool Pack(in VisibleLight visible, InfinityAdditionalLightData data, int visibleIndex, Vector3 cameraPosition, out LightRecord record)
        {
            return LightRecordPack.PackWorld(data, visible.localToWorldMatrix, out record) && LightRecordPack.ApplyView(ref record, data, visibleIndex, cameraPosition);
        }
    }
}
