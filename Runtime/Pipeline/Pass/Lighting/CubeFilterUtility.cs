using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Core;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.Reflection;

namespace InfinityTech.Rendering.Pipeline
{
    // Dispatch helpers of Shaders/Pass/Lighting/Compute_CubeFilter.compute (GGX prefiltering into cube
    // arrays). One mip per call: roughness = mip / (mipCount - 1).
    internal static class CubeFilterUtilityData
    {
        internal static readonly Vector4 LinearHDRDecode = new Vector4(1.0f, 1.0f, 0.0f, 0.0f);

        private static readonly int s_Params = Shader.PropertyToID("CubeFilter_Params");
        private static readonly int s_Source = Shader.PropertyToID("CubeFilter_Source");
        private static readonly int s_HDRDecode = Shader.PropertyToID("CubeFilter_HDRDecode");
        private static readonly int s_CubeSource = Shader.PropertyToID("SRV_CubeSource");
        private static readonly int s_ArraySource = Shader.PropertyToID("SRV_CubeArraySource");
        private static readonly int s_Target = Shader.PropertyToID("UAV_CubeArray");

        internal static void ProjectProbe<TCommands>(in TCommands commands, in ComputeKernel kernel, in ProbeCubeUpload upload,
            RGBufferHandle momentsHandle) where TCommands : struct, IComputeCommands
        {
            ComputeShader shader = kernel.shader;
            commands.SetComputeVectorParam(shader, s_Params, new Vector4(upload.source.width, 0, 0, upload.slot));
            if (upload.arrayHandle != null)
            {
                commands.SetComputeTextureParam(shader, kernel.index, s_ArraySource, upload.source, TextureView.Whole(upload.source));
            }
            else
            {
                commands.SetComputeTextureParam(shader, kernel.index, s_CubeSource, upload.source);
                commands.SetComputeVectorParam(shader, s_HDRDecode, LinearHDRDecode);
            }
            commands.SetComputeBufferParam(shader, kernel.index, ReflectionShaderIDs.ProbeMomentsOutput, momentsHandle);
            commands.DispatchCompute(shader, kernel.index, 1, 1, 1);
        }

        internal static float MipRoughness(int mip, int mipCount) => mipCount > 1 ? mip / (float)(mipCount - 1) : 0.0f;

        // The sky: a cube array without mips (pipeline face layout, the target's size) into the target's slices
        // [baseSlice, baseSlice + 6).
        internal static void FilterArrayToArray<TCommands>(in TCommands commands, in ComputeKernel kernel, RGTextureHandle sourceHandle,
            RGTextureHandle targetHandle, int size, int mip, float roughness, int baseSlice, int samples) where TCommands : struct, IComputeCommands
        {
            commands.SetComputeTextureParam(kernel.shader, kernel.index, s_ArraySource, sourceHandle);
            FilterArray(commands, kernel, size, targetHandle, size, mip, roughness, baseSlice, samples);
        }

        // A cube array another module produced (ReflectionCubeSource: pipeline face layout, no mips, its own size), read
        // outside the graph, into the target's slices [baseSlice, baseSlice + 6).
        internal static void FilterArrayToArray<TCommands>(in TCommands commands, in ComputeKernel kernel, Texture source,
            RGTextureHandle targetHandle, int size, int mip, float roughness, int baseSlice, int samples) where TCommands : struct, IComputeCommands
        {
            commands.SetComputeTextureParam(kernel.shader, kernel.index, s_ArraySource, source, TextureView.Whole(source));
            FilterArray(commands, kernel, source.width, targetHandle, size, mip, roughness, baseSlice, samples);
        }

        private static void FilterArray<TCommands>(in TCommands commands, in ComputeKernel kernel, int sourceSize, RGTextureHandle targetHandle, int size, int mip,
            float roughness, int baseSlice, int samples) where TCommands : struct, IComputeCommands
        {
            ComputeShader shader = kernel.shader;
            commands.SetComputeVectorParam(shader, s_Params, new Vector4(size, mip, roughness, baseSlice));
            commands.SetComputeVectorParam(shader, s_Source, new Vector4(sourceSize, 1, 1, samples));
            commands.SetComputeVectorParam(shader, s_HDRDecode, LinearHDRDecode);
            commands.SetComputeTextureParam(shader, kernel.index, s_Target, targetHandle, mip);
            Dispatch(commands, kernel, size, mip);
        }

        // A TextureCube (with its own mips) into the target's slices [baseSlice, baseSlice + 6), scaled by intensity and HDR decode.
        internal static void FilterCubeToArray<TCommands>(in TCommands commands, in ComputeKernel kernel, Texture source, float intensity,
            in Vector4 hdrDecodeValues, RGTextureHandle targetHandle, int size, int mip, float roughness, int baseSlice, int samples) where TCommands : struct, IComputeCommands
        {
            ComputeShader shader = kernel.shader;
            commands.SetComputeVectorParam(shader, s_Params, new Vector4(size, mip, roughness, baseSlice));
            commands.SetComputeVectorParam(shader, s_Source, new Vector4(source.width, Mathf.Max(1, source.mipmapCount), intensity, samples));
            commands.SetComputeVectorParam(shader, s_HDRDecode, hdrDecodeValues);
            commands.SetComputeTextureParam(shader, kernel.index, s_CubeSource, source);
            commands.SetComputeTextureParam(shader, kernel.index, s_Target, targetHandle, mip);
            Dispatch(commands, kernel, size, mip);
        }

        private static void Dispatch<TCommands>(in TCommands commands, in ComputeKernel kernel, int size, int mip) where TCommands : struct, IComputeCommands
        {
            int mipSize = Mathf.Max(1, size >> mip);
            commands.DispatchCompute(kernel.shader, kernel.index, kernel.GroupsX(mipSize), kernel.GroupsY(mipSize), 6);
        }
    }
}
