using Unity.Jobs;
using UnityEngine;
using Unity.Mathematics;
using Unity.Collections;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.Pipeline;
using UnityEngine.Experimental.Rendering;
using InfinityTech.Rendering.MeshPipeline;

namespace InfinityTech.Rendering.TerrainPipeline
{
    public class TerrainPassProcessor
    {
        internal Mesh[] meshes;
        internal Material material;
        internal NativeList<int2> countOffsets;
        private static readonly ProfilingSampler s_DrawProfiler = new ProfilingSampler("DrawTerrainBatch");
        internal NativeList<TerrainDrawCommand> terrainDrawCommands;

        internal void DispatchSetup()
        {

        }

        internal void WaitSetupFinish()
        {

        }

        internal void DispatchDraw(CommandBuffer cmdBuffer, in int passIndex)
        {
            using (new ProfilingScope(cmdBuffer, s_DrawProfiler))
            {
                for (int i = 0; i < terrainDrawCommands.Length; ++i)
                {
                    int2 countOffset = countOffsets[i];
                    TerrainDrawCommand terrainDrawCommand = terrainDrawCommands[i];

                    // TODO: This loop issues the countOffset.x-instance batch countOffset.x times; draw it once per command when terrain drawing is wired into a pass.
                    for (int j = 0; j < countOffset.x; ++j)
                    {
                        cmdBuffer.DrawMeshInstancedProcedural(meshes[terrainDrawCommand.lod], 0, material, passIndex, countOffset.x);
                    }
                }
            }

            countOffsets.Dispose();
            terrainDrawCommands.Dispose();
        }
    }
}
