using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine.Jobs;

namespace InfinityTech.Rendering.LightPipeline
{
    // Reads the world pose of every light in the world light set once per frame (R5): position and rotation without the
    // hierarchy's scale, like VisibleLight.localToWorldMatrix; a scaled or mirrored parent does not skew the light's axes.
    [BurstCompile]
    internal struct LightPoseJob : IJobParallelForTransform
    {
        [WriteOnly] public NativeArray<float4x4> poses;

        public void Execute(int index, TransformAccess transform)
        {
            poses[index] = float4x4.TRS(transform.position, transform.rotation, 1.0f);
        }
    }
}
