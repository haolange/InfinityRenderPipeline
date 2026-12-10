using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine.Jobs;

namespace InfinityTech.Rendering.LightPipeline
{
    // Reads the world matrix of every light in the world light set once per frame (R5).
    [BurstCompile]
    internal struct LightPoseJob : IJobParallelForTransform
    {
        [WriteOnly] public NativeArray<float4x4> poses;

        public void Execute(int index, TransformAccess transform)
        {
            poses[index] = transform.localToWorldMatrix;
        }
    }
}
