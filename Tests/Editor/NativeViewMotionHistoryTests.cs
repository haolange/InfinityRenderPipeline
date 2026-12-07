using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace InfinityTech.Rendering.Tests
{
    public class NativeViewMotionHistoryTests
    {
        [Test]
        public void NativeViewMotionHistory_IsRetired()
        {
            string path = Path.GetFullPath("Packages/com.infinity.render-pipeline/Runtime/Pipeline/Context/NativeViewMotionHistory.cs");
            Assert.IsFalse(File.Exists(path), path);
        }

        // The mesh geometry stage takes the previous object position from Unity's previous matrix and its deformed
        // previous position stream, never from a per-renderer property block.
        [Test]
        public void MeshMotion_UsesUnityPreviousMatrix_WithoutInstancedMpb()
        {
            string path = Path.GetFullPath("Packages/com.infinity.render-pipeline/Shaders/Library/Geometry/MeshGeometry.hlsl");
            Assert.IsTrue(File.Exists(path), path);
            string source = File.ReadAllText(path);
            Assert.IsTrue(source.Contains("mul(unity_MatrixPreviousM, float4(previousPositionOS, 1.0))"));
            Assert.IsTrue(source.Contains("unity_MotionVectorsParams.x > 0 ? input.previousPositionOS"));
            Assert.IsFalse(source.Contains("InfinityPreviousObjectToWorld"));
            Assert.IsFalse(source.Contains("InfinityPreviousVertexOffset"));
            Assert.IsFalse(source.Contains("UNITY_INSTANCING_BUFFER_START"));
            Assert.IsFalse(source.Contains("SRV_NativePreviousVertices"));
        }

        [Test]
        public void MotionAndTranslucent_RequestUnityMotionVectors_WithoutNativeVertexUpload()
        {
            string motion = File.ReadAllText(Path.GetFullPath(
                "Packages/com.infinity.render-pipeline/Runtime/Pipeline/Pass/Geometry/MotionPass.cs"));
            Assert.IsTrue(motion.Contains("PerObjectData.MotionVectors"));
            Assert.IsFalse(motion.Contains("preferNativeMotionVectors"));
            Assert.IsFalse(motion.Contains("NativePreviousVertices"));
            Assert.IsFalse(motion.Contains("UploadNativeMotionVertices"));

            string translucent = File.ReadAllText(Path.GetFullPath(
                "Packages/com.infinity.render-pipeline/Runtime/Pipeline/Pass/Translucent/TranslucentPass.cs"));
            Assert.IsTrue(translucent.Contains("PerObjectData.MotionVectors"));
            Assert.IsFalse(translucent.Contains("NativePreviousVertices"));

            string pipeline = File.ReadAllText(Path.GetFullPath(
                "Packages/com.infinity.render-pipeline/Runtime/Pipeline/InfinityRenderPipeline.cs")) + File.ReadAllText(Path.GetFullPath(
                "Packages/com.infinity.render-pipeline/Runtime/Pipeline/InfinityRenderPipelineBase.cs"));
            Assert.IsFalse(pipeline.Contains("SetPropertyBlock"));
            Assert.IsFalse(pipeline.Contains("nativeMotionHistory"));

            // Every pass of the composed surface declares the same UnityPerMaterial buffer (the SRP Batcher contract), so
            // per-renderer data never needs a property block.
            string surface = File.ReadAllText(Path.GetFullPath(
                "Packages/com.infinity.render-pipeline/Tests/Editor/ShaderComposition/Snapshots~/Surface.shader"));
            string[] blocks = surface.Split(new[] { "CBUFFER_START(UnityPerMaterial)" }, System.StringSplitOptions.None);
            Assert.Greater(blocks.Length, 2);
            string first = blocks[1].Substring(0, blocks[1].IndexOf("CBUFFER_END", System.StringComparison.Ordinal));
            for (int index = 2; index < blocks.Length; ++index)
            {
                Assert.AreEqual(first, blocks[index].Substring(0, blocks[index].IndexOf("CBUFFER_END", System.StringComparison.Ordinal)));
            }
        }
    }
}
