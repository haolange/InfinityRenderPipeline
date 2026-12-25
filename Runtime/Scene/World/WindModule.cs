using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using InfinityTech.Core;
using InfinityTech.Component;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.SceneModules
{
    // One frame of the scene's wind: the directional zone and up to four spherical zones (WindDeformation.hlsl WindFrame).
    internal struct WindFrame
    {
        // xyz = direction times main strength, w = turbulence.
        public Vector4 directional;
        // x = pulse magnitude, y = pulse frequency (Hz), z = gust wave number (radians per meter), w = time (seconds, wrapped).
        public Vector4 parameters;
        // xyz = center, w = radius.
        public Vector4 sphere0, sphere1, sphere2, sphere3;
        // x = main strength, y = turbulence, z = pulse magnitude, w = pulse frequency (Hz).
        public Vector4 sphereParameters0, sphereParameters1, sphereParameters2, sphereParameters3;
        // Gust wave number of each spherical zone.
        public Vector4 sphereWaveNumbers;
        public int sphereCount;
    }

    // This frame's wind and the previous frame's, bound for every pass of every camera.
    // GPU-RECORD: WindUniform Shaders/Library/Geometry/WindDeformation.hlsl
    [StructLayout(LayoutKind.Sequential)]
    internal struct WindUniform
    {
        public Vector4 directional;
        public Vector4 parameters;
        public Vector4 sphere0, sphere1, sphere2, sphere3;
        public Vector4 sphereParameters0, sphereParameters1, sphereParameters2, sphereParameters3;
        public Vector4 sphereWaveNumbers;
        public Vector4 previousDirectional;
        public Vector4 previousParameters;
        public Vector4 previousSphere0, previousSphere1, previousSphere2, previousSphere3;
        public Vector4 previousSphereParameters0, previousSphereParameters1, previousSphereParameters2, previousSphereParameters3;
        public Vector4 previousSphereWaveNumbers;
        // x = spherical zones this frame, y = the previous frame's.
        public Vector4 counts;
    }

    /// <summary>
    /// The wind module of the scene world: the table of registered wind zones (InfinityAdditionalWindZoneData) and the
    /// wind they make. It is scene state, the same for every camera, so shared shadows do not depend on the camera: one
    /// directional zone (the strongest, the smallest entity id among equals) and up to four spherical zones (by strength,
    /// then entity id). The wind is built once per frame; the previous frame's is the one the last submitted frame
    /// committed, so motion vectors see the deformation that frame drew (a rolled-back frame commits nothing).
    /// </summary>
    internal sealed class WindModule : IFrameTransaction
    {
        public const int MaxSpheres = 4;
        // Shader time wraps so a float keeps millisecond resolution; the wrap is one discontinuity every 68 minutes.
        public const double TimeWrap = 4096.0;

        private struct SphereCandidate
        {
            public InfinityAdditionalWindZoneData data;
            public float strength;
            public ulong entityId;
        }

        private static readonly Comparison<SphereCandidate> s_ByStrength = (a, b) =>
        {
            int order = b.strength.CompareTo(a.strength);
            return order != 0 ? order : a.entityId.CompareTo(b.entityId);
        };

        public readonly SceneTable<InfinityAdditionalWindZoneData> table = new SceneTable<InfinityAdditionalWindZoneData>();
        private readonly List<SphereCandidate> m_Spheres = new List<SphereCandidate>();
        private WindFrame m_Current;
        private WindFrame m_Previous;
        private WindFrame m_Committed;
        private bool m_HasCommitted;
        private int m_Frame = int.MinValue;

        public void Prepare() => table.Prepare(InfinityAdditionalWindZoneData.s_Registry);

        public void Commit() => table.Commit();

        public void Rollback() => table.Rollback();

        // The wind time: game time in Play mode, real time in the Editor so the Scene view animates.
        public static double SceneTime() => Application.isPlaying ? Time.timeAsDouble : Time.realtimeSinceStartupAsDouble;

        // Once per frame (repeated calls of the frame keep its wind): this frame's wind, and the previous one.
        public void Update(int frame, double time)
        {
            if (frame == m_Frame)
            {
                return;
            }
            m_Frame = frame;
            m_Current = Build((float)(time % TimeWrap));
            m_Previous = m_HasCommitted ? m_Committed : m_Current;
        }

        public WindUniform ResolveUniform()
        {
            return new WindUniform
            {
                directional = m_Current.directional,
                parameters = m_Current.parameters,
                sphere0 = m_Current.sphere0,
                sphere1 = m_Current.sphere1,
                sphere2 = m_Current.sphere2,
                sphere3 = m_Current.sphere3,
                sphereParameters0 = m_Current.sphereParameters0,
                sphereParameters1 = m_Current.sphereParameters1,
                sphereParameters2 = m_Current.sphereParameters2,
                sphereParameters3 = m_Current.sphereParameters3,
                sphereWaveNumbers = m_Current.sphereWaveNumbers,
                previousDirectional = m_Previous.directional,
                previousParameters = m_Previous.parameters,
                previousSphere0 = m_Previous.sphere0,
                previousSphere1 = m_Previous.sphere1,
                previousSphere2 = m_Previous.sphere2,
                previousSphere3 = m_Previous.sphere3,
                previousSphereParameters0 = m_Previous.sphereParameters0,
                previousSphereParameters1 = m_Previous.sphereParameters1,
                previousSphereParameters2 = m_Previous.sphereParameters2,
                previousSphereParameters3 = m_Previous.sphereParameters3,
                previousSphereWaveNumbers = m_Previous.sphereWaveNumbers,
                counts = new Vector4(m_Current.sphereCount, m_Previous.sphereCount, 0.0f, 0.0f)
            };
        }

        private WindFrame Build(float time)
        {
            var frame = new WindFrame { parameters = new Vector4(0.0f, 0.0f, 0.0f, time) };
            InfinityAdditionalWindZoneData directional = null;
            float directionalStrength = 0.0f;
            ulong directionalId = ulong.MaxValue;
            m_Spheres.Clear();
            // The table holds the registered zones: enabled, each with its WindZone (InfinityAdditionalWindZoneData).
            foreach (InfinityAdditionalWindZoneData data in table.components)
            {
                WindZone zone = data.Zone;
                ulong entityId = UnityEntityId.ToUInt64(zone);
                float strength = zone.windMain;
                if (zone.mode == WindZoneMode.Directional)
                {
                    if (directional == null || strength > directionalStrength || (strength == directionalStrength && entityId < directionalId))
                    {
                        directional = data;
                        directionalStrength = strength;
                        directionalId = entityId;
                    }
                }
                else
                {
                    m_Spheres.Add(new SphereCandidate { data = data, strength = strength, entityId = entityId });
                }
            }

            if (directional != null)
            {
                WindZone zone = directional.Zone;
                Vector3 wind = zone.transform.forward * zone.windMain;
                frame.directional = new Vector4(wind.x, wind.y, wind.z, zone.windTurbulence);
                frame.parameters = new Vector4(zone.windPulseMagnitude, zone.windPulseFrequency, WaveNumber(directional), time);
            }

            if (m_Spheres.Count > 1)
            {
                m_Spheres.Sort(s_ByStrength);
            }
            frame.sphereCount = Mathf.Min(m_Spheres.Count, MaxSpheres);
            for (int i = 0; i < frame.sphereCount; ++i)
            {
                InfinityAdditionalWindZoneData data = m_Spheres[i].data;
                WindZone zone = data.Zone;
                Vector3 center = zone.transform.position;
                var sphere = new Vector4(center.x, center.y, center.z, zone.radius);
                var parameters = new Vector4(zone.windMain, zone.windTurbulence, zone.windPulseMagnitude, zone.windPulseFrequency);
                frame.sphereWaveNumbers[i] = WaveNumber(data);
                SetSphere(ref frame, i, sphere, parameters);
            }
            return frame;
        }

        // The record names its four spheres; the shader reads them as arrays.
        private static void SetSphere(ref WindFrame frame, int index, Vector4 sphere, Vector4 parameters)
        {
            switch (index)
            {
                case 0:
                    frame.sphere0 = sphere;
                    frame.sphereParameters0 = parameters;
                    break;
                case 1:
                    frame.sphere1 = sphere;
                    frame.sphereParameters1 = parameters;
                    break;
                case 2:
                    frame.sphere2 = sphere;
                    frame.sphereParameters2 = parameters;
                    break;
                default:
                    frame.sphere3 = sphere;
                    frame.sphereParameters3 = parameters;
                    break;
            }
        }

        private static float WaveNumber(InfinityAdditionalWindZoneData data) => 2.0f * Mathf.PI / Mathf.Max(data.gustWavelength, 0.5f);

        public void BeginFrame() { }

        public void CameraFailed(bool queueUncertain) { }

        // A submitted frame's wind becomes the previous wind of the next frame.
        public void CommitFrame()
        {
            if (m_Frame == int.MinValue)
            {
                return;
            }
            m_Committed = m_Current;
            m_HasCommitted = true;
        }

        public void RollbackPending() { }

        public void FlushRetired(ResourceReuseFence fence) { }
    }
}
