using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Component.Editor
{
    [InitializeOnLoad]
    public static class InfinityLightFactory
    {
        static InfinityLightFactory()
        {
            ObjectFactory.componentWasAdded += OnComponentAdded;
            // The world light records read facts the native Light owns (baking output, indirect multiplier, culling mask): a
            // bake, cleared lighting data and any published property edit (Inspector, Lighting Explorer, Preset, Undo) pack
            // them again. Edit rate; the repack is the whole light set.
            Lightmapping.bakeCompleted += InfinityAdditionalLightData.NotifyNativeLightsChanged;
            Lightmapping.lightingDataCleared += InfinityAdditionalLightData.NotifyNativeLightsChanged;
            Lightmapping.lightingDataUpdated += InfinityAdditionalLightData.NotifyNativeLightsChanged;
            ObjectChangeEvents.changesPublished += OnChangesPublished;
        }

        private static void OnChangesPublished(ref ObjectChangeEventStream stream)
        {
            for (int i = 0; i < stream.length; ++i)
            {
                if (stream.GetEventType(i) == ObjectChangeKind.ChangeGameObjectOrComponentProperties)
                {
                    InfinityAdditionalLightData.NotifyNativeLightsChanged();
                    return;
                }
            }
        }

        // Additional data is the only per-Camera/Light Infinity storage. It is added with Undo when the
        // user (or a GameObject menu) adds the native component, never during asset load.
        private static void OnComponentAdded(UnityEngine.Component component)
        {
            if (component == null
                || !(GraphicsSettings.currentRenderPipeline is InfinityRenderPipelineAsset)
                || !component.gameObject.scene.IsValid()
                || (component.hideFlags & HideFlags.DontSave) != 0
                || (component.gameObject.hideFlags & HideFlags.DontSave) != 0)
            {
                return;
            }

            if (component is Light light)
            {
                InfinityAdditionalLightData.GetOrCreate(light, true);
            }
            else if (component is Camera camera)
            {
                InfinityAdditionalCameraData.GetOrCreate(camera, true);
            }
            else if (component is WindZone windZone)
            {
                InfinityAdditionalWindZoneData.GetOrCreate(windZone, true);
            }
        }
    }
}
