using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using InfinityTech.Rendering;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.MeshPipeline.Tests;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Rendering.Tests
{
    public class MeshDrawProfilingTests
    {
        [Test]
        public void PassDomain_SelectsDrawNames()
        {
            foreach (MeshPassDesc pass in InfinityMeshPasses.all)
            {
                string domain = pass.lightMode == "RasterShadowPass" ? "Shadows" : "RenderLoop";
                Assert.AreEqual(domain + ".DrawMeshDirect", MeshDrawProfiling.DrawSampler(pass, false).name, pass.lightMode);
                Assert.AreEqual(domain + ".DrawMeshIndirect", MeshDrawProfiling.DrawSampler(pass, true).name, pass.lightMode);
            }
        }

        [Test]
        public void Timings_RecordsEveryMeshPassAndResets()
        {
            var timings = new InfinityDebugDisplaySettingsTimings();
            try
            {
                CollectionAssert.AreEquivalent(new[] { "ComputeMeshView", "UploadMeshView", "ComputeMeshDrawList", "UploadMeshData", "UploadMeshTransformChanges", "ComputeMeshTransformVersion" }, MeshDrawProfiling.passes.Select(s => s.name));
                CollectionAssert.AreEquivalent(new[] { MeshDrawProfiling.viewProduction, MeshDrawProfiling.viewUpload, MeshDrawProfiling.production, MeshDrawProfiling.upload, MeshDrawProfiling.transformUpload, MeshDrawProfiling.transformBuild }, MeshDrawProfiling.passes);
                Assert.AreEqual(6, MeshDrawProfiling.passes.Distinct().Count());
                foreach (var pass in MeshDrawProfiling.passes)
                {
                    timings.Register(pass, pass);
                }
                var passes = timings.passes.ToArray();
                CollectionAssert.IsSubsetOf(MeshDrawProfiling.passes, passes);
                Assert.AreEqual(passes.Length, passes.Select(s => s.name).Distinct().Count());
                CollectionAssert.IsEmpty(passes.Select(s => s.name).Intersect(Enum.GetNames(typeof(EFeatureProfileId))));
                timings.recordPassTimings = true;
                Assert.IsTrue(timings.recordPassTimings);
                Assert.AreEqual("-", timings.Describe((CustomSamplerId)24));
                Assert.AreEqual("-", timings.Describe(CustomSamplerId.Max));
            }
            finally { timings.Reset(); }
            foreach (var sampler in MeshDrawProfiling.passes) Assert.AreEqual("-", timings.Describe(sampler));
        }

        [Test]
        public void Production_IsNotWrappedInTheConsumerSampler()
        {
            string source = File.ReadAllText("Packages/com.infinity.render-pipeline/Runtime/Mesh/Graph/MeshGraphExtension.cs");
            int start = source.IndexOf("internal RGMeshDrawListHandle CreateDrawList(", StringComparison.Ordinal);
            int end = source.IndexOf("internal void UseDrawList", StringComparison.Ordinal);
            Assert.GreaterOrEqual(start, 0);
            Assert.Greater(end, start);
            string method = source.Substring(start, end - start);
            Assert.IsFalse(method.Contains("BeginProfileRange"));
            Assert.IsFalse(method.Contains("EndProfileRange"));
        }

        [Test]
        public void ConsumerNames_FollowThePass()
        {
            Assert.AreEqual("Depth", MeshDrawProfiling.PassSampler(InfinityMeshPasses.all[InfinityMeshPasses.Depth.index]).name);
            Assert.AreEqual("GBuffer", MeshDrawProfiling.PassSampler(InfinityMeshPasses.all[InfinityMeshPasses.GBuffer.index]).name);
            Assert.AreEqual("Shadow", MeshDrawProfiling.PassSampler(InfinityMeshPasses.all[InfinityMeshPasses.Shadow.index]).name);
            Assert.AreEqual("TranslucentT1", MeshDrawProfiling.PassSampler(InfinityMeshPasses.all[InfinityMeshPasses.TranslucentT1.index]).name);
#if ENABLE_PROFILER
            var ids = Enum.GetValues(typeof(CustomSamplerId)).Cast<CustomSamplerId>().ToArray();
            Assert.AreEqual(ids.Length, ids.Distinct().Count(), "No two recorded passes may share a sampler slot.");
            Assert.AreEqual("RasterTranslucentResolveT2", PipelineProfiles.Get(CustomSamplerId.RasterTranslucentResolveT2).name);
            Assert.AreEqual("RasterLocalShadow", PipelineProfiles.Get(CustomSamplerId.RasterLocalShadow).name);
            Assert.AreEqual("RasterShadowDepthTileCopy", PipelineProfiles.Get(CustomSamplerId.RasterShadowDepthTileCopy).name);
#endif
            Assert.AreEqual("Cascade2", CascadeShadowPassUtilityData.CascadeMarkers[2].name);
            var markers = LocalShadowPass.CreateShadowMarkers(2);
            Assert.AreEqual("Spot0", markers[0].name);
            Assert.AreEqual("Point0.PositiveX", markers[1].name);
            Assert.AreEqual("Point1.NegativeZ", markers[13].name);
            Assert.AreEqual(markers.Length, markers.Select(marker => marker.name).Distinct().Count());
        }

        [Test]
        public void ProducerScopes_NameTheirKernels()
        {
            // The kernels come from the compute shader's own declarations and the backend's resolution, not from the samplers.
            string shader = File.ReadAllText("Packages/com.infinity.render-pipeline/Shaders/Mesh/Compute_MeshDrawPipeline.compute");
            string backend = File.ReadAllText("Packages/com.infinity.render-pipeline/Runtime/Mesh/Backend/MeshDrawGPUBackend.cs");
            string[] kernels = Regex.Matches(shader, @"^\s*#pragma\s+kernel\s+(\w+)", RegexOptions.Multiline).Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
            foreach (var scope in new[] { MeshDrawProfiling.writeDrawList })
            {
                CollectionAssert.Contains(kernels, scope.name, "A list producer's in-pass scope names the kernel it dispatches.");
                StringAssert.Contains($"ComputeKernel.Resolve(shader, field, \"{scope.name}\")", backend);
            }
            // The build scope names the family of list kernels: the list kernel and the remainder list kernel.
            string[] writeKernels = kernels.Where(kernel => kernel.StartsWith(MeshDrawProfiling.writeDrawList.name, StringComparison.Ordinal)).ToArray();
            string[] resolvedWriteKernels = Regex.Matches(backend, @"m_WriteDrawList\w*Kernel = ComputeKernel\.Resolve\(shader, field, ""(\w+)""\)")
                .Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
            CollectionAssert.AreEquivalent(writeKernels, resolvedWriteKernels, "The backend resolves exactly the list kernels of the write scope's family.");
            // ComputeMeshView / Occlusion identifies the MeshViewOcclusion kernel family.
            string viewFamily = MeshDrawProfiling.viewProduction.name.Substring("Compute".Length) + MeshDrawProfiling.viewOcclusion.name;
            string[] viewKernels = kernels.Where(kernel => kernel.StartsWith(viewFamily, StringComparison.Ordinal)).ToArray();
            CollectionAssert.Contains(viewKernels, viewFamily);
            string[] resolvedViewKernels = Regex.Matches(backend, @"m_ViewOcclusion\w*Kernel = ComputeKernel\.Resolve\(shader, field, ""(\w+)""\)")
                .Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
            CollectionAssert.AreEquivalent(viewKernels, resolvedViewKernels, "The backend resolves exactly the occlusion kernels of the view scope's family.");
        }

        [Test]
        public void RendererListSubmission_DoesNotAddAWrapperScope()
        {
            string source = File.ReadAllText("Packages/com.infinity.render-pipeline/Runtime/RenderGraph/RGEncoder.cs");
            Assert.IsFalse(source.Contains("RasterRendererList"));
            Assert.IsTrue(source.Contains("m_Core.commands.DrawRendererList(rendererList);"));
            Assert.IsTrue(source.Contains(".Submit(m_Core.commands, rendererListHandle);"));
        }
    }
}
