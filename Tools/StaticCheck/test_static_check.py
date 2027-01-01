#!/usr/bin/env python3
"""Offline gate regression checks. Set TMPDIR to the owned task directory."""
import hashlib
import json
import os
import pathlib
import tempfile
import unittest

import static_check


class StaticCheckTests(unittest.TestCase):
    def setUp(self):
        root = os.environ.get('TMPDIR')
        if not root:
            raise RuntimeError('Set TMPDIR to the task-owned intermediate directory before running these tests.')
        self.directory = tempfile.TemporaryDirectory(dir=root)
        self.addCleanup(self.directory.cleanup)
        self.repo = pathlib.Path(self.directory.name)

    def write(self, path, text):
        target = self.repo / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, encoding='utf-8')

    def test_profiling_cpu_marker_identity_and_recording(self):
        self.write('Runtime/InfinityRenderPipeline.cs', '''
ProfilerMarker state = Define("Camera.BeginState");
ProfilerMarker duplicate = Define("Camera.BeginState");
ProfilerMarker output = Define("Record.RecordCameraOutput");
ProfilerMarker grid = Define("Scene.ScheduleGridBuild");
using (PipelineCpuMarkers.s_RecordRasterDBuffer.Auto()) { pass.UploadDecalData(data); }
using (PipelineCpuMarkers.s_RecordRasterDBuffer.Auto()) { pass.RasterDBuffer(context); }
''')
        out = []
        static_check.check_profiling(str(self.repo), out)
        self.assertEqual(3, len(out), out)

    def test_profiling_checks_forwarded_ids_conditional_branches_and_declarations(self):
        self.write('Runtime/Pass.cs', '''
enum CustomSamplerId { ComputeFog, RasterDepth, CopyDepth, UploadMesh, Max }
enum EFeatureProfileId { Atmosphere }
void Record(CustomSamplerId id) {
    graph.AddComputePass<Data>(PipelineProfiles.Get(id));
}
Record(CustomSamplerId.ComputeFog);
graph.DeclareTransferPass<Data>(PipelineProfiles.Get(copy ? CustomSamplerId.CopyDepth : CustomSamplerId.UploadMesh));
graph.AddRasterPass<Data>(PipelineProfiles.Get(CustomSamplerId.RasterDepth));
graph.Profile(ProfilingSampler.Get(EFeatureProfileId.Atmosphere));
encoder.Profile(new ProfilingSampler("TraceFog"));
// graph.AddRasterPass<Data>(unknown);
''')
        out = []
        static_check.check_profiling(str(self.repo), out)
        self.assertEqual([], out)

    def test_profiling_rejects_wrong_pass_kind_and_unresolved_names(self):
        self.write('Runtime/Pass.cs', '''
enum CustomSamplerId { RasterDepth, CopyDepth, TraceFog, ComputeFog_Trace }
void Record(CustomSamplerId id) {
    graph.AddComputePass<Data>(PipelineProfiles.Get(id));
}
Record(CustomSamplerId.RasterDepth);
Record(CustomSamplerId.TraceFog);
Record(CustomSamplerId.ComputeFog_Trace);
graph.DeclareTransferPass<Data>(PipelineProfiles.Get(copy ? CustomSamplerId.CopyDepth : CustomSamplerId.RasterDepth));
graph.AddRasterPass<Data>(unknown);
''')
        out = []
        static_check.check_profiling(str(self.repo), out)
        self.assertEqual(5, len(out), out)
        self.assertTrue(all(row[1] == 'profiling' for row in out))

    def test_profiling_validates_local_names_and_allows_scoped_reuse(self):
        self.write('Runtime/PipelineProfiles.cs',
                   'enum CustomSamplerId { ComputeLightingTrace, RasterLightingDepth, ComputeShading } '
                   'enum EFeatureProfileId { Lighting } '
                   'CustomSamplerId.ComputeLightingTrace => "ComputeTrace", '
                   'CustomSamplerId.RasterLightingDepth => "ComputeDepth", ')
        self.write('Runtime/Lighting.cs',
                   'graph.Profile(ProfilingSampler.Get(EFeatureProfileId.Lighting)); '
                   'graph.AddComputePass<Data>(PipelineProfiles.Get(CustomSamplerId.ComputeLightingTrace)); '
                   'graph.AddRasterPass<Data>(PipelineProfiles.Get(CustomSamplerId.RasterLightingDepth)); '
                   'new ProfilingSampler("Resolve");')
        self.write('Runtime/Shading.cs',
                   'graph.AddComputePass<Data>(PipelineProfiles.Get(CustomSamplerId.ComputeShading)); '
                   'new ProfilingSampler("Resolve"); new ProfilingSampler("ShadingFilter");')
        out = []
        static_check.check_profiling(str(self.repo), out)
        self.assertEqual(2, len(out), out)
        self.assertIn('ComputeDepth', str(out))
        self.assertIn('ShadingFilter', str(out))

    def test_profiling_rejects_redundant_parent_and_sampler_bypass(self):
        self.write('Runtime/Lighting.cs',
                   'enum EFeatureProfileId { GlobalIllumination } '
                   'enum CustomSamplerId { ComputeGlobalIlluminationScatter } '
                   'graph.Profile(ProfilingSampler.Get(EFeatureProfileId.GlobalIllumination)); '
                   'graph.AddComputePass<Data>(PipelineProfiles.Get(CustomSamplerId.ComputeGlobalIlluminationScatter)); '
                   'graph.AddComputePass<Data>(ProfilingSampler.Get(CustomSamplerId.ComputeGlobalIlluminationScatter));')
        out = []
        static_check.check_profiling(str(self.repo), out)
        self.assertEqual(2, len(out), out)
        self.assertIn('repeats its feature', str(out))
        self.assertIn('registered pass', str(out))

    def test_profiling_separates_features_stages_and_command_scopes(self):
        self.write('Runtime/Scope.cs', '''
enum EFeatureProfileId { ComputeFog, FrameScope }
graph.Profile(ProfilingSampler.Get(EFeatureProfileId.ComputeFog));
graph.Profile(ProfilingSampler.Get(EFeatureProfileId.FrameScope));
graph.Profile(ProfilingSampler.Get(CustomSamplerId.ComputeBloom));
encoder.Profile(ProfilingSampler.Get(EFeatureProfileId.ComputeFog));
encoder.Profile(new ProfilingSampler("AO_Trace"));
cmd.BeginSample("FrameScope");
new ProfilingScope(cmd, ProfilingSampler.Get(EPipelineProfileId.RecordRG));
new ProfilingScope(cmd, ProfilingSampler.Get(EPipelineProfileId.UploadFrameUniforms));
new ProfilingScope(ProfilingSampler.Get(EPipelineProfileId.RecordRG));
''')
        out = []
        static_check.check_profiling(str(self.repo), out)
        self.assertEqual(7, len(out), out)

    def test_custom_mesh_native_ownership_is_rejected(self):
        self.write('Runtime/Mesh/MeshComponent.cs', 'var source = GetComponent<Renderer>();')
        out = []
        static_check.check_unity_boundary(str(self.repo), out)
        self.assertEqual(1, len(out))
        self.assertEqual('unityboundary', out[0][1])

    def test_frame_rate_allocation_fails_and_change_rate_idioms_pass(self):
        self.write('Runtime/Pipeline/Pass/Observer.cs', 'internal sealed class Observer { }\n')
        self.write('Runtime/Pipeline/Pass/Clean.cs',
                   'class Clean {\n'
                   '    static readonly int[] s_Table = BuildTable();\n'
                   '    static int[] BuildTable() { return new int[4]; }\n'
                   '    Observer m_Observer;\n'
                   '    int[] m_Upload = new int[0];\n'
                   '    void RecordShadow(int count) {\n'
                   '        if (m_Upload.Length < count)\n'
                   '        {\n'
                   '            m_Upload = new int[count];\n'
                   '        }\n'
                   '        m_Observer ??= new Observer();\n'
                   '        Observer pooled = m_Free.Count > 0 ? m_Free.Pop() : new Observer();\n'
                   '        if (count < 0)\n'
                   '            throw new System.ArgumentException(\n'
                   '                $"count {count} is negative");\n'
                   '#if UNITY_EDITOR || UNITY_ENABLE_CHECKS\n'
                   '        UnityEngine.Debug.Log($"record {count}");\n'
                   '#endif\n'
                   '    }\n'
                   '    void EnsureCapacity(int count) { m_Upload = new int[count]; }\n'
                   '    Clean() { m_Observer = new Observer(); }\n'
                   '}\n')
        self.write('Runtime/Pipeline/Settings/Asset.cs', 'class Asset { void RecordName() { var n = "a" + name; } }\n')
        out = []
        static_check.check_frame_allocations(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/Lighting/Leaky.cs',
                   'class Leaky {\n'
                   '    void ResolveSampling(int count) {\n'
                   '        var result = new int[count];\n'
                   '        var names = new System.Collections.Generic.List<int>();\n'
                   '        string label = name + "BlurTemp";\n'
                   '        string reason = $"Depends on {count}";\n'
                   '        var observer = new Observer();\n'
                   '    }\n'
                   '}\n')
        static_check.check_frame_allocations(str(self.repo), out)
        self.assertEqual(['framealloc'] * 5, [o[1] for o in out])
        self.assertEqual(['Runtime/Lighting/Leaky.cs:3', 'Runtime/Lighting/Leaky.cs:4', 'Runtime/Lighting/Leaky.cs:5',
                          'Runtime/Lighting/Leaky.cs:6', 'Runtime/Lighting/Leaky.cs:7'], [o[2].split(': ')[0] for o in out])

    def test_global_illumination_sits_below_the_pipeline(self):
        self.write('Runtime/GlobalIllumination/GlobalIlluminationModule.cs', 'using InfinityTech.Rendering.Pipeline;\nclass GlobalIlluminationModule { }\n')
        self.write('Runtime/GlobalIllumination/Core/PageAddress.cs', 'namespace InfinityTech.Rendering.GlobalIllumination { class PageAddress { } }\n')
        out = []
        static_check.check_layering(str(self.repo), out)
        self.assertEqual(['Runtime/GlobalIllumination/GlobalIlluminationModule.cs:1'], [o[2].split(': ')[0] for o in out])
        self.write('Runtime/GlobalIllumination/Residency.cs', 'class Residency { void UpdateResidency(int count) { var pages = new int[count]; } }\n')
        out = []
        static_check.check_frame_allocations(str(self.repo), out)
        self.assertEqual(['framealloc'], [o[1] for o in out])
        self.write('Runtime/GlobalIllumination/Kernels.cs', 'class Kernels { void Record(ComputeShader s) { s.FindKernel("Gather"); } }\n')
        out = []
        static_check.check_hot_path_lookups(str(self.repo), out)
        self.assertEqual(['hotpathlookup'], [o[1] for o in out])

    def test_mesh_graph_names_no_pipeline(self):
        self.write('Runtime/Mesh/Graph/MeshGraphExtension.cs', 'using InfinityTech.Rendering.RenderGraph;\nclass MeshGraphExtension { }\n')
        out = []
        static_check.check_layering(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/Mesh/Graph/Leak.cs', 'using InfinityTech.Rendering.Pipeline;\nclass Leak { }\n')
        static_check.check_layering(str(self.repo), out)
        self.assertEqual(['layering'], [o[1] for o in out])

    def test_pass_uploading_parameters_one_by_one_fails(self):
        eight = ''.join(f'        cmd.SetComputeIntParam(shader, ID{i}, mip);\n' for i in range(static_check.SCALAR_UPLOAD_LIMIT))
        five = ''.join(f'        cmd.SetComputeIntParam(shader, ID{i}, mip);\n' for i in range(5))
        self.write('Runtime/Pipeline/Pass/A.cs',
                   'class A {\n'
                   '    void Produce() {\n' + eight + '        cmd.SetComputeConstantBufferParam(shader, CBV, parameters);\n'
                   '        void Nested() {\n' + five + '        }\n'
                   '    }\n'
                   '}\n')
        self.write('Runtime/Pipeline/Pass/TwoPasses.cs',
                   'class TwoPasses {\n'
                   '    void First() {\n' + five + '    }\n'
                   '    void Second() {\n' + five + '    }\n'
                   '}\n')
        self.write('Runtime/RenderGraph/RGEncoder.cs', 'class RGEncoder {\n    void Bind() {\n' + eight * 2 + '    }\n}\n')
        out = []
        static_check.check_scalar_uploads(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/Pipeline/Pass/B.cs',
                   'class B {\n'
                   '    void ComputePass() {\n' + eight + '        cmd.SetComputeFloatParams(shader, ID_Weights, weights);\n'
                   '    }\n'
                   '}\n')
        static_check.check_scalar_uploads(str(self.repo), out)
        self.assertEqual(['scalarupload'], [o[1] for o in out])
        self.assertIn('ComputePass makes 9 scalar SetCompute*Param calls', out[0][2])

    def test_resource_path_names_an_existing_file(self):
        self.write('Runtime/Textures/Noise.png', '')
        self.write('Runtime/Resources.cs', '[ResourcePath("Runtime/Textures/Noise.png")] Texture2D noise;')
        out = []
        static_check.check_respath(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/Resources.cs', '[ResourcePath("Runtime/Textures/Missing.png")] Texture2D noise;')
        static_check.check_respath(str(self.repo), out)
        self.assertEqual(['respath'], [o[1] for o in out])

    def test_shader_graph_strings_resolve(self):
        self.write('Runtime/Pipeline/PipelineIDs.cs', 'static readonly ShaderTagId g = new ShaderTagId("RasterGBufferPass");')
        self.write('Editor/ShaderGraph/InfinityPasses.cs', 'const string kGBuffer = "RasterGBufferPass";')
        self.write('Editor/ShaderGraph/Includes/Lit.hlsl', '')
        self.write('Editor/ShaderGraph/Target.cs', 'const string kIncludePath = "x"; var a = kIncludePath + "Lit.hlsl";')
        out = []
        static_check.check_sgstrings(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Editor/ShaderGraph/Target.cs', 'var b = "Packages/com.infinity.render-pipeline/Editor/ShaderGraph/Includes/Gone.hlsl";')
        static_check.check_sgstrings(str(self.repo), out)
        self.assertEqual(['sgstrings'], [o[1] for o in out])

    def test_compatibility_residue_fails_and_unity_concept_names_pass(self):
        self.write('Runtime/A.cs', 'enum ELightProbeSystem { LegacyLightProbes }\n// legacy comment\nvar s = "Legacy Shaders/Diffuse";')
        out = []
        static_check.check_legacy_residue(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Editor/B.cs', '[System.Obsolete] class LegacyConverter { void MigrateOld() {} }')
        static_check.check_legacy_residue(str(self.repo), out)
        self.assertEqual({'legacyresidue'}, {o[1] for o in out})
        self.assertEqual(3, len(out))

    def test_unreferenced_runtime_type_fails(self):
        self.write('Runtime/A.cs', 'struct Used { } struct Orphan { public Orphan(int x) { } } class Host { Used used; }')
        self.write('Runtime/Terrain/T.cs', 'struct TerrainDraft { }')
        self.write('Runtime/C.cs', 'class Marker : MonoBehaviour { } static class Ext { public static void Go(this Used u) { } }')
        out = []
        static_check.check_unused_types(str(self.repo), out)
        self.assertEqual(['Runtime/A.cs: type Host has no reference outside its declaration',
                          'Runtime/A.cs: type Orphan has no reference outside its declaration'], sorted(o[2] for o in out))

    def test_assembly_consumer_needs_internals_and_validation_stays_diagnostic(self):
        self.write('Runtime/R.asmdef', '{"name": "Unity.RenderPipelines.Infinity.Runtime", "references": []}')
        self.write('Runtime/AssemblyInfo.cs', '[assembly: InternalsVisibleTo("Unity.RenderPipelines.Infinity.Validation")]')
        self.write('Runtime/Validation/V.asmdef', '{"name": "Unity.RenderPipelines.Infinity.Validation", "references": ["Unity.RenderPipelines.Infinity.Runtime"], "defineConstraints": ["UNITY_EDITOR || UNITY_ENABLE_CHECKS"]}')
        out = []
        static_check.check_assemblies(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Editor/E.asmdef', '{"name": "Unity.RenderPipelines.Infinity.Editor", "references": ["Unity.RenderPipelines.Infinity.Runtime"]}')
        self.write('Runtime/Validation/V.asmdef', '{"name": "Unity.RenderPipelines.Infinity.Validation", "references": ["Unity.RenderPipelines.Infinity.Runtime"]}')
        static_check.check_assemblies(str(self.repo), out)
        self.assertEqual(2, len(out))
        self.assertEqual({'assemblies'}, {o[1] for o in out})

    def test_diagnostics_outside_their_build_guard_fail(self):
        self.write('Runtime/Pass.cs', '#if UNITY_EDITOR || UNITY_ENABLE_CHECKS\nRenderCaptureService.Tick();\n#else\nint x;\n#endif\n')
        self.write('Runtime/Validation/V.cs', 'RenderCaptureService.Tick();')
        out = []
        static_check.check_diagnostics(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/Pass.cs', '#if UNITY_EDITOR || UNITY_ENABLE_CHECKS\nint x;\n#else\nRenderCaptureService.Tick();\n#endif\nPipelineDiagnostics.EndFrame(r);\n')
        static_check.check_diagnostics(str(self.repo), out)
        self.assertEqual(['Runtime/Pass.cs:4: diagnostics outside #if UNITY_EDITOR || UNITY_ENABLE_CHECKS',
                          'Runtime/Pass.cs:6: diagnostics outside #if UNITY_EDITOR || UNITY_ENABLE_CHECKS'], [o[2] for o in out])

    def test_render_graph_binding_check_stays_diagnostic(self):
        self.write('Runtime/RenderGraph/Core.cs', '#if UNITY_EDITOR || UNITY_ENABLE_CHECKS\nresources.RequireDeclaredBinding(handle);\n#endif\n'
                   'commands.SetGlobalBuffer(id, buffer);\n')
        out = []
        static_check.check_diagnostics(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/RenderGraph/Core.cs', 'resources.RequireDeclaredBinding(handle);\nm_Resources.executingPass = pass;\n')
        static_check.check_diagnostics(str(self.repo), out)
        self.assertEqual(['Runtime/RenderGraph/Core.cs:1: diagnostics outside #if UNITY_EDITOR || UNITY_ENABLE_CHECKS',
                          'Runtime/RenderGraph/Core.cs:2: diagnostics outside #if UNITY_EDITOR || UNITY_ENABLE_CHECKS'], [o[2] for o in out])

    def test_debug_views_and_debugger_state_stay_diagnostic(self):
        self.write('Runtime/Pass.cs', 'int shaderField = shaders.debugViewShader;\n#if UNITY_EDITOR || UNITY_ENABLE_CHECKS\n'
                   'bool run = context.debugView != EDebugView.None;\nInfinityDebugDisplaySettings.current.mesh.entityCount = 1;\n#endif\n')
        out = []
        static_check.check_diagnostics(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/Pass.cs', 'bool run = context.debugView != EDebugView.None;\nk = kernels.ssrDebug;\n'
                   'InfinityDebugDisplaySettings.current.lighting.lastLocalCount = n;\nreadonly DebugViewPass m_DebugViewPass;\n'
                   'struct DebugViewPassData { }\n')
        static_check.check_diagnostics(str(self.repo), out)
        self.assertEqual(4, len(out))

    def test_table_kernel_must_exist_in_its_own_shader(self):
        self.write('Runtime/Pipeline/Settings/InfinityRenderPipelineRuntimeShaders.cs',
                   '[ResourcePath("Shaders/A.compute")]\n        public ComputeShader aShader;\n'
                   '[ResourcePath("Shaders/B.compute")]\n        public ComputeShader bShader;')
        self.write('Shaders/A.compute', '#pragma kernel KernelA\n')
        self.write('Shaders/B.compute', '#pragma kernel KernelB\n')
        self.write('Runtime/T.cs', 'a = ComputeKernel.Resolve(shaders.aShader, Source + nameof(X.aShader), "KernelA");\n'
                                   'm = ComputeKernel.Resolve(shader, field, "KernelB");')
        out = []
        static_check.check_kernels(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/U.cs', 'b = ComputeKernel.Resolve(shaders.aShader, Source + nameof(X.aShader), "KernelB");')
        static_check.check_kernels(str(self.repo), out)
        self.assertEqual(['Runtime/U.cs: kernel "KernelB" is not declared by shaders.aShader'], [o[2] for o in out])

    def test_mutable_static_id_fails_and_readonly_passes(self):
        self.write('Runtime/A.cs', 'static readonly int ID_A = Shader.PropertyToID("A");\n'
                                   'internal static readonly ShaderTagId Tag = new ShaderTagId("T");\nconst string Name = "N";')
        out = []
        static_check.check_static_ids(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/B.cs', 'internal static int SRV_DepthID = Shader.PropertyToID("SRV_Depth");\n'
                                   'static ProfilingSampler s_Sampler = new ProfilingSampler("S");')
        static_check.check_static_ids(str(self.repo), out)
        self.assertEqual(['SRV_DepthID', 's_Sampler'], sorted(o[2].split(': ')[1].split(' ')[0] for o in out))

    def test_hot_path_lookup_fails_and_table_initializers_pass(self):
        self.write('Runtime/Pipeline/Pass/A.cs', 'static class AData {\n    static readonly int ID_A = Shader.PropertyToID("A");\n'
                                                 '    static readonly int[] s_B = { Shader.PropertyToID("B0"), Shader.PropertyToID("B1") };\n}\n'
                                                 'void Record() { Bind(AData.ID_A); } // FindKernel("x") in a comment')
        self.write('Runtime/Pipeline/Pass/D.cs', '#if UNITY_EDITOR || UNITY_ENABLE_CHECKS\nvoid Capture(string n) { int id = Shader.PropertyToID("Capture_" + n); }\n#endif')
        out = []
        static_check.check_hot_path_lookups(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/Mesh/M.cs', 'void Execute() {\n    int k = shader.FindKernel("Cull");\n    int id = Shader.PropertyToID("X");\n'
                                        '    var w = new LocalKeyword(shader, "W");\n}')
        static_check.check_hot_path_lookups(str(self.repo), out)
        self.assertEqual(['Runtime/Mesh/M.cs:2', 'Runtime/Mesh/M.cs:3', 'Runtime/Mesh/M.cs:4'], sorted(o[2].split(': ')[0] for o in out))

    def test_physical_allocation_only_in_resource_pool(self):
        self.write('Runtime/GPUResource/ResourcePool.cs', 'var t = RTHandles.Alloc(w, h, 1); var b = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, 4);')
        self.write('Runtime/RenderGraph/R.cs', 'm_Backbuffer = RTHandles.Alloc(backBuffer, "Backbuffer");')
        out = []
        static_check.check_physical_alloc(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/GPUResource/HistoryCache.cs', 'slot.committed = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, 4);\nvar t = RTHandles.Alloc(w, h, 1, depth);')
        static_check.check_physical_alloc(str(self.repo), out)
        self.assertEqual(['Runtime/GPUResource/HistoryCache.cs:1', 'Runtime/GPUResource/HistoryCache.cs:2'], sorted(o[2].split(': ')[0] for o in out))

    def test_rg_api_rejects_string_and_params_overloads(self):
        self.write('Runtime/RenderGraph/RGEncoder.cs', 'public void SetComputeIntParam(ComputeShader shader, int nameID, int value) { }\n'
                                                    'public void DispatchRays(RayTracingShader shader, string rayGenName, uint w) { }')
        out = []
        static_check.check_rg_api(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/RenderGraph/RGCommands.cs', 'void SetGlobalFloat(string name, float value);\nvoid SetGlobalVectors(params Vector4[] values);')
        static_check.check_rg_api(str(self.repo), out)
        self.assertEqual(['Runtime/RenderGraph/RGCommands.cs:1', 'Runtime/RenderGraph/RGCommands.cs:2'], sorted(o[2].split(': ')[0] for o in out))

    def test_gpu_record_matches_a_cbuffer_and_rejects_a_reordered_one(self):
        self.write('Shaders/V.hlsl', 'cbuffer View\n{\n    float4x4 A;\n    float4 B;\n};\n')
        self.write('Runtime/V.cs', '// GPU-RECORD: View Shaders/V.hlsl\ninternal struct View\n{\n    public Matrix4x4 a;\n    public Vector4 b;\n}\n')
        out = []
        static_check.check_records(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Shaders/V.hlsl', 'cbuffer View\n{\n    float4 B;\n    float4x4 A;\n};\n')
        static_check.check_records(str(self.repo), out)
        self.assertEqual(['records'], [o[1] for o in out])

    def test_cbuffer_record_requires_matching_offsets_and_whole_registers(self):
        self.write('Shaders/P.hlsl', 'cbuffer Pass\n{\n    float4 A;\n    float2 B;\n    float2 C;\n    uint D;\n    float E, F, G;\n};\n')
        self.write('Runtime/P.cs', '// GPU-RECORD: Pass Shaders/P.hlsl\ninternal struct Pass\n{\n    public Vector4 a;\n    public Vector2 b;\n'
                   '    public Vector2 c;\n    public uint d;\n    public float e, f, g;\n}\n')
        out = []
        static_check.check_records(str(self.repo), out)
        self.assertEqual([], out)
        # A float3 after a float2 starts the next register in HLSL but not in C#.
        self.write('Shaders/P.hlsl', 'cbuffer Pass\n{\n    float2 A;\n    float3 B;\n    float C;\n};\n')
        self.write('Runtime/P.cs', '// GPU-RECORD: Pass Shaders/P.hlsl\ninternal struct Pass\n{\n    public Vector2 a;\n    public Vector3 b;\n    public float c;\n}\n')
        static_check.check_records(str(self.repo), out)
        self.assertEqual(['records'], [o[1] for o in out])
        # A float4x4 or float4 array is its elements in order; a scalar array pads every element to a register.
        out = []
        self.write('Shaders/P.hlsl', 'cbuffer Pass\n{\n    float4x4 M[2];\n    float4 S[2];\n    float4 D;\n};\n')
        self.write('Runtime/P.cs', '// GPU-RECORD: Pass Shaders/P.hlsl\ninternal struct Pass\n{\n    public Matrix4x4 m0, m1;\n'
                   '    public Vector4 s0, s1;\n    public Vector4 d;\n}\n')
        static_check.check_records(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Shaders/P.hlsl', 'cbuffer Pass\n{\n    float W[4];\n};\n')
        self.write('Runtime/P.cs', '// GPU-RECORD: Pass Shaders/P.hlsl\ninternal struct Pass\n{\n    public float w0, w1, w2, w3;\n}\n')
        static_check.check_records(str(self.repo), out)
        self.assertEqual(['records'], [o[1] for o in out])
        # A record that does not fill its last register uploads fewer bytes than the cbuffer reads.
        out = []
        self.write('Shaders/P.hlsl', 'cbuffer Pass\n{\n    float4 A;\n    float B;\n};\n')
        self.write('Runtime/P.cs', '// GPU-RECORD: Pass Shaders/P.hlsl\ninternal struct Pass\n{\n    public Vector4 a;\n    public float b;\n}\n')
        static_check.check_records(str(self.repo), out)
        self.assertEqual(['records'], [o[1] for o in out])

    def test_handle_name_fails_and_a_handle_suffix_passes(self):
        self.write('Runtime/A.cs', 'struct A { public RGTextureHandle color; void Read(in RGBufferHandle buffer) { } }\n')
        out = []
        static_check.check_handle_names(str(self.repo), out)
        self.assertEqual(['Runtime/A.cs:1', 'Runtime/A.cs:1'], [o[2].split(': ')[0] for o in out])
        self.write('Runtime/A.cs', 'struct A { public RGTextureHandle colorHandle; RGComputePassHandle<T> AddComputePass<T>(); '
                    'void Read(in RGBufferHandle bufferHandle, Vector4[] tileRects) { RGTextureHandle localHandle = colorHandle; } }\n')
        out = []
        static_check.check_handle_names(str(self.repo), out)
        self.assertEqual([], out)

    def test_iterator_ref_local_fails_and_a_ref_local_in_a_helper_passes(self):
        self.write('Tests/Editor/T.cs', 'class T\n{\n    static void Record(RGBuilder graph)\n    {\n        ref var data = ref pass.GetPassData();\n    }\n'
                   '    public IEnumerator Run()\n    {\n        Record(graph);\n        yield return null;\n    }\n}\n')
        out = []
        static_check.check_iterator_ref_locals(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Tests/Editor/T.cs', 'class T\n{\n    public IEnumerator Run()\n    {\n        ref var data = ref pass.GetPassData();\n'
                   '        yield return null;\n    }\n}\n')
        static_check.check_iterator_ref_locals(str(self.repo), out)
        self.assertEqual(['Tests/Editor/T.cs:5'], [o[2].split(': ')[0] for o in out])

    def test_cbuffer_member_id_fails_and_a_loose_global_of_the_same_name_passes(self):
        self.write('Shaders/P.compute', 'cbuffer CBV_PassParameters\n{\n    float4 Resolution;\n    float Intensity;\n};\n')
        self.write('Shaders/R.hlsl', 'float Intensity;\n')
        self.write('Runtime/P.cs', 'static readonly int IntensityID = Shader.PropertyToID("Intensity");\n')
        out = []
        static_check.check_cbuffer_member_ids(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/P.cs', 'static readonly int IntensityID = Shader.PropertyToID("Intensity");\n'
                   'static readonly int ResolutionID = Shader.PropertyToID("Resolution");\n')
        static_check.check_cbuffer_member_ids(str(self.repo), out)
        self.assertEqual(['Runtime/P.cs:2'], [o[2].split(': ')[0] for o in out])

    def test_silent_fallback_rejects_a_builtin_stand_in_and_allows_the_listed_debug_draw(self):
        self.write('Runtime/Pipeline/Integration/ProbeVolumeIntegration.cs', 'volume.RenderDebug(camera, options, Texture2D.whiteTexture);\n')
        out = []
        static_check.check_silent_fallback(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/Pipeline/Pass/A.cs', '// Texture2D.blackTexture in a comment is fine\n'
                   'commands.SetComputeTextureParam(shader, kernel, id, Texture2D.blackTexture);\n')
        static_check.check_silent_fallback(str(self.repo), out)
        self.assertEqual(['Runtime/Pipeline/Pass/A.cs:2'], [o[2].split(': ')[0] for o in out])

    def test_pass_root_rejects_the_root_and_the_pipeline_and_allows_the_scriptable_context(self):
        self.write('Runtime/Pipeline/Pass/A.cs', '// renderContext and InfinityRenderPipeline in a comment are fine\n'
                   'RendererList list = context.scriptableRenderContext.CreateUIOverlayRendererList(context.camera);\n'
                   'internal DepthPass(RGBuilder graph, in InfinityRenderPipelineAsset.Settings settings) { }\n')
        out = []
        static_check.check_pass_root(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/Pipeline/Pass/B.cs', 'var lights = renderContext.sceneWorld.lights.context;\n')
        self.write('Runtime/Pipeline/Pass/C.cs', 'public partial class InfinityRenderPipeline\n{\n}\n')
        self.write('Runtime/Pipeline/Pass/D.cs', 'internal DepthPass(InfinityRenderPipelineBase pipeline) { }\n')
        static_check.check_pass_root(str(self.repo), out)
        self.assertEqual(['Runtime/Pipeline/Pass/B.cs:1', 'Runtime/Pipeline/Pass/C.cs:1', 'Runtime/Pipeline/Pass/D.cs:1'],
                         sorted(o[2].split(': ')[0] for o in out))

    def test_pipeline_base_rejects_the_desktop_pipeline_and_its_passes_and_allows_listed_types(self):
        self.write('Runtime/Pipeline/Pass/Geometry/DepthPass.cs', 'internal sealed class DepthPass { }\ninternal static class CameraCulling { }\n')
        self.write('Runtime/Pipeline/InfinityRenderPipelineBase.cs',
                   '// InfinityRenderPipeline and DepthPass in a comment are fine\n'
                   'public abstract partial class InfinityRenderPipelineBase : RenderPipeline\n'
                   '{\n'
                   '    InfinityRenderPipelineResources resources; InfinityRenderPipelineAsset.Settings m_Settings;\n'
                   '    void Cull() { CameraCulling.Context(camera, ref parameters); Shader.globalRenderPipeline = "InfinityRenderPipeline"; }\n'
                   '}\n')
        self.write('Runtime/Pipeline/Context/ViewContext.cs', 'internal readonly struct ViewContext { }\n')
        self.write('Runtime/Pipeline/InfinityRenderPipeline.cs', 'public class InfinityRenderPipeline : InfinityRenderPipelineBase { readonly DepthPass m_DepthPass; }\n')
        out = []
        static_check.check_pipeline_base(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/Pipeline/HDROutputState.cs',
                   'public abstract partial class InfinityRenderPipelineBase\n{\n    void Inherit(InfinityRenderPipeline previous) { }\n}\n')
        self.write('Runtime/Pipeline/Context/RenderContext.cs', 'internal sealed class RenderContext\n{\n    DepthPass m_DepthPass;\n}\n')
        self.write('Runtime/Pipeline/Context/PipelineCapabilities.cs', 'internal readonly struct PipelineCapabilities\n{\n    MeshPassId shadow = InfinityMeshPasses.Shadow;\n}\n')
        static_check.check_pipeline_base(str(self.repo), out)
        self.assertEqual(['Runtime/Pipeline/Context/PipelineCapabilities.cs:3', 'Runtime/Pipeline/Context/RenderContext.cs:3',
                          'Runtime/Pipeline/HDROutputState.cs:3'],
                         sorted(o[2].split(': ')[0] for o in out))

    def test_document_over_its_size_limit_fails_and_at_limit_passes(self):
        for name, limit in static_check.DOC_SIZE_LIMITS.items():
            with self.subTest(name):
                self.write(name, 'a' * limit)
                out = []
                static_check.check_doc_size(str(self.repo), out)
                self.assertEqual([], out)
                self.write(name, 'a' * (limit + 1))
                static_check.check_doc_size(str(self.repo), out)
                self.assertEqual([f'{name} is {limit + 1} bytes; the limit is {limit}'], [o[2] for o in out])
                self.write(name, '')

    def test_sentence_in_both_documents_fails(self):
        shared = 'History lives only in the history cache, and every reader imports the accepted version of it.'
        self.write('AGENTS.md', 'Principles. ' + shared + ' More text.')
        self.write('ARCHITECTURE.md', 'Implementation. Short one. ' + shared)
        out = []
        static_check.check_doc_facts(str(self.repo), out)
        self.assertEqual(['docfacts'], [o[1] for o in out])
        self.write('ARCHITECTURE.md', 'Implementation only, with a different sentence that is long enough to count here.')
        out = []
        static_check.check_doc_facts(str(self.repo), out)
        self.assertEqual([], out)

    def missing_access(self, text):
        return [text[offset:].splitlines()[0].strip() for offset in static_check.csharp_missing_access(text)]

    def test_access_modifier_is_required_on_types_and_members(self):
        self.assertEqual(['class Outer', 'static readonly int[] s_Table = { 1, 2 };', 'int m_Count;', 'T Own<T>(T value) where T : System.Object',
                          '(int, int) Pair() => (1, 2);', 'float Weight { get; set; } = 1f;', 'Outer()', 'enum Mode { A, B }', 'struct Inner',
                          'int m_Value;', 'delegate void Callback(int value);', 'event System.Action Changed;', 'int this[int index] => index;'],
                         self.missing_access("""using System;
namespace A.B
{
    [Serializable, Tag(new[] { 1 }, Name = "x")]
    class Outer
    {
        static readonly int[] s_Table = { 1, 2 };
        [SerializeField] int m_Count;
        T Own<T>(T value) where T : System.Object
        {
            return value;
        }
        (int, int) Pair() => (1, 2);
        float Weight { get; set; } = 1f;
        Outer()
        {
        }
        enum Mode { A, B }
        struct Inner
        {
            int m_Value;
        }
        delegate void Callback(int value);
        event System.Action Changed;
        int this[int index] => index;
    }
}
"""))

    def test_access_modifier_is_not_required_where_csharp_forbids_or_scopes_it(self):
        self.assertEqual([], self.missing_access("""namespace A;
internal interface IShape { float Area { get; } void Draw(); }
internal enum Kind { Point = 1, Spot }
internal partial class Shape : IShape, IEquatable<Shape>
{
    static Shape() { s_All = null; }
    ~Shape() { }
    partial void OnReset();
    float IShape.Area => 1f;
    void IShape.Draw() { }
    bool System.IEquatable<Shape>.Equals(Shape other) { return true; }
    public static bool operator ==(Shape a, Shape b) => true;
    private static readonly System.Func<int, int> s_Map = x => { int y = x; return y; };
    private readonly Dictionary<string, int> m_Names = new Dictionary<string, int> { { "a;{", 1 }, { $"b{1}}}", 2 } };
    private int m_A = 1, m_B;
    public int Run(int count = 2)
    {
        int local = count;
        int Twice(int value) { return value * 2; }
        for (int i = 0; i < count; ++i) { local += Twice(i); }
        return local;
    }
    // int m_Comment;
    private const string Text = @"class Quoted { int m_X; ""}"" }";
}
"""))

    def test_access_modifier_covers_both_preprocessor_branches(self):
        self.assertEqual(['int m_Editor;', 'int m_Player;'], self.missing_access(
            'internal class A\n{\n#if UNITY_EDITOR\n    int m_Editor;\n#else\n    int m_Player;\n#endif\n    private int m_Both;\n}\n'))

    def test_access_modifier_check_reports_package_sources_only(self):
        self.write('Runtime/A.cs', 'namespace N\n{\n    internal class A\n    {\n        int m_X;\n    }\n}\n')
        self.write('Docs~/Record/Evidence/B.cs', 'class B { int m_X; }')
        self.write('Tools/Harness~/obj/C.cs', 'class C { int m_X; }')
        out = []
        static_check.check_access_modifiers(str(self.repo), out)
        self.assertEqual([('ERROR', 'accessmodifier', 'Runtime/A.cs:5: no access modifier: int m_X;')], out)

    def doc_symbols(self, line, external=None):
        self.write('Runtime/Lighting/LightRecord.cs', '// StaleName\nclass LightRecord { int SRV_Depth, HistorySSRColor; }')
        self.write('ARCHITECTURE.md', line)
        out = []
        static_check.check_doc_symbols(str(self.repo), out, external or {})
        return [message for _, _, message in out]

    def test_doc_symbols_accept_code_names_prefixes_globs_and_paths(self):
        self.assertEqual([], self.doc_symbols('`LightRecord` `SRV_` `HistorySSR*` `*Record` `Lighting/LightRecord.cs` `LightRecord<T>` '
                                              '`<root cause>`'))

    def test_doc_symbols_reject_missing_names_globs_and_paths(self):
        self.assertEqual(['ARCHITECTURE.md:2: no file Mesh/LightRecord.cs', 'ARCHITECTURE.md:2: LightRow is not in the package',
                          'ARCHITECTURE.md:2: CopyHistory* is not in the package', 'ARCHITECTURE.md:2: UAV_ is not in the package'],
                         self.doc_symbols('title\n`Mesh/LightRecord.cs` `LightRow` `CopyHistory*` `UAV_`'))

    def test_doc_symbols_ignore_code_comments_as_evidence(self):
        self.assertEqual(['ARCHITECTURE.md:1: StaleName is not in the package'], self.doc_symbols('`StaleName`'))

    def test_doc_symbols_ignore_fences_prose_and_records(self):
        self.write('Docs~/Record/History/Plan.md', '`Removed`')
        self.write('Docs~/Project/Status/FeatureStatus.md', '`Removed`')
        self.assertEqual([], self.doc_symbols('Prose about Removed.\n```csharp\nRemoved `Removed`\n```\n'))

    def test_doc_symbols_cover_manual_and_style(self):
        self.write('Docs~/Manual/lights.md', '`Removed`')
        self.write('Docs~/Project/Style/Type.md', '`Removed`')
        self.assertEqual(['Docs~/Manual/lights.md:1: Removed is not in the package', 'Docs~/Project/Style/Type.md:1: Removed is not in the package'],
                         self.doc_symbols(''))

    def test_doc_symbol_external_names_are_quoted_and_absent_from_the_package(self):
        self.assertEqual([], self.doc_symbols('`GetTemporaryRT` `DESIGN.md`', {'platform': 'GetTemporaryRT', 'notation': 'DESIGN'}))
        self.assertEqual(['DOC_EXTERNAL_SYMBOLS platform: GetTemporaryRT is quoted by no living document',
                          'DOC_EXTERNAL_SYMBOLS platform: LightRecord exists in the package'],
                         self.doc_symbols('`LightRecord`', {'platform': 'GetTemporaryRT LightRecord'}))

    def test_lower_layer_naming_an_upper_layer_fails(self):
        self.write('Runtime/RenderGraph/RGBuilder.cs', 'using InfinityTech.Rendering.MeshPipeline;\nclass RGBuilder {}')
        self.write('Runtime/RenderGraph/RGPass.cs', '// InfinityTech.Rendering.MeshPipeline extends this graph.\nusing InfinityTech.Rendering.GPUResource;\nclass RGPass {}')
        self.write('Runtime/RenderGraph/RGCompile.cs', 'namespace InfinityTech.Rendering.RenderGraph { class C { MeshPipeline.MeshView view; } }')
        self.write('Runtime/Core/A.cs', 'namespace InfinityTech.Rendering.Pipeline { class A {} }')
        self.write('Runtime/Pipeline/P.cs', 'using InfinityTech.Rendering.RenderGraph;')
        out = []
        static_check.check_layering(str(self.repo), out)
        self.assertEqual(['A.cs', 'RGBuilder.cs', 'RGCompile.cs'], sorted(os.path.basename(o[2].split(':')[0]) for o in out))
        self.assertTrue(all(o[1] == 'layering' for o in out))

    def test_mesh_bindings_are_a_closed_set(self):
        self.write('Shaders/Library/GPUScene.hlsl', 'uint InstanceOffset;\nStructuredBuffer<uint> InstanceToEntity;\n')
        self.write('Shaders/Mesh/Compute_MeshDrawPipeline.compute', 'uint _EntityCount, _Unbound;\n')
        self.write('Runtime/Mesh/Backend/Gpu.cs',
                   'static int a = Shader.PropertyToID("_EntityCount"); static int b = Shader.PropertyToID("_Renamed");')
        self.write('Runtime/Pipeline/PipelineIDs.cs',
                   '// Mesh entity interface (GPUScene.hlsl).\nint x = Shader.PropertyToID("InstanceOffset"); int y = Shader.PropertyToID("InstanceToEntity");\n\nint z = 0;')
        out = []
        static_check.check_mesh_bindings(str(self.repo), out)
        messages = sorted(o[2] for o in out)
        self.assertEqual(2, len(messages))
        self.assertIn('_Renamed', messages[0])
        self.assertIn('_Unbound', messages[1])

    def test_mesh_mechanism_names_no_pipeline_concept(self):
        self.write('Runtime/Mesh/World/MeshWorld.cs', 'class MeshWorld { void BeginCamera(Camera camera) { } }')
        self.write('Runtime/Mesh/View/MeshCullingContext.cs', '// A camera adapts into this context.\nstruct MeshCullingContext { }')
        self.write('Runtime/Mesh/DrawList/MeshDrawListBuild.cs', 'struct MeshDrawListBuild { MeshViewDesc desc; RGMeshViewHandle viewHandle; }')
        out = []
        static_check.check_mesh_mechanism(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/Mesh/Pass/MeshPassCache.cs', 'class MeshPassCache { Camera camera; }')
        self.write('Runtime/Mesh/Backend/Gpu.cs', 'class Gpu { int id = InfinityShaderIDs.DepthBuffer; }')
        self.write('Runtime/Mesh/View/MeshViews.cs', 'struct MeshViews { ECaptureBuffer buffer; }')
        self.write('Runtime/Mesh/World/MeshWorld.cs', 'class MeshWorld { MeshPassId id = InfinityMeshPasses.Depth; }')
        static_check.check_mesh_mechanism(str(self.repo), out)
        self.assertEqual(['Runtime/Mesh/Backend/Gpu.cs names InfinityShaderIDs', 'Runtime/Mesh/Pass/MeshPassCache.cs names Camera',
                          'Runtime/Mesh/View/MeshViews.cs names ECaptureBuffer', 'Runtime/Mesh/World/MeshWorld.cs names InfinityMeshPasses'],
                         sorted(o[2] for o in out))

    def test_mesh_lists_filter_their_views_visibility(self):
        self.write('Runtime/Mesh/DrawList/MeshDrawListBuild.cs',
                   '// MeshCulling evaluated this once per view.\n'
                   'struct Gather { void Execute() { MeshDrawLod.Range(visibility[e], lod, dither, out float f); uint s = MeshLODSelection.StableFade; } }')
        self.write('Runtime/Mesh/Graph/MeshViewRegistry.cs', 'class R { void S() { MeshCellCullingJob.Schedule(world, contexts, 0, 1, lod, 1, 1, 1, false, mask, lods, null); } }')
        out = []
        static_check.check_mesh_visibility(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Runtime/Mesh/DrawList/MeshDrawListBuild.cs',
                   'struct Gather {\n void Execute() { if (!MeshCulling.Eligible(desc, context)) return;\n'
                   ' MeshLODSelection.Select(chain, bound, lod, out byte level, out float fade); } }')
        self.write('Runtime/Mesh/Backend/MeshDrawCPUBackend.cs', 'class B { void U() { MeshCellCullingJob.Schedule(world, contexts, 0, 1, lod, 1, 1, 1, false, mask, lods, null); } }')
        static_check.check_mesh_visibility(str(self.repo), out)
        self.assertEqual(['Runtime/Mesh/Backend/MeshDrawCPUBackend.cs:1: only MeshViewRegistry schedules a view\'s CPU culling',
                          'Runtime/Mesh/DrawList/MeshDrawListBuild.cs:2: a draw list filters its view\'s visibility; it names MeshCulling',
                          'Runtime/Mesh/DrawList/MeshDrawListBuild.cs:3: a draw list filters its view\'s visibility; it names MeshLODSelection.Select'],
                         sorted(o[2] for o in out))
        self.assertTrue(all(o[:2] == ('ERROR', 'meshvisibility') for o in out))

    def test_mesh_submit_only_draws(self):
        root = 'Runtime/Mesh/'
        self.write(root + 'Backend/MeshDrawCPUBackend.cs',
                   'class A { internal void SubmitMeshDrawList(CommandBuffer c) { var marker = MeshDrawProfiling.DrawSampler(viewKind, false); c.SetBufferData(b, d); } }')
        self.write(root + 'Backend/MeshDrawGPUBackend.cs',
                   'class B { internal void SubmitMeshDrawList(CommandBuffer c) { var marker = MeshDrawProfiling.DrawSampler(viewKind, true); c.DrawMeshInstancedIndirect(); } }')
        self.write(root + 'Graph/MeshGraphExtension.cs', 'RecordProducer MeshDrawProfiling.upload MeshDrawProfiling.production')
        out = []
        static_check.check_mesh_submit(str(self.repo), out)
        self.assertEqual(['Graph/MeshGraphExtension.cs: missing MeshDrawProfiling.viewProduction',
                          'Graph/MeshGraphExtension.cs: missing MeshDrawProfiling.viewUpload',
                          'Graph/MeshGraphExtension.cs: missing RecordViewOcclusion'],
                         sorted(o[2] for o in out if 'MeshGraphExtension' in o[2]))
        self.write(root + 'Graph/MeshGraphExtension.cs',
                   'RecordViewOcclusion RecordProducer MeshDrawProfiling.viewUpload MeshDrawProfiling.viewProduction MeshDrawProfiling.upload MeshDrawProfiling.production')
        out = []
        static_check.check_mesh_submit(str(self.repo), out)
        self.assertEqual(1, len(out))
        self.assertIn('MeshDrawCPUBackend.cs: SubmitMeshDrawList calls SetBufferData', out[0][2])

    def test_find_property_names_a_serialized_field(self):
        self.write('Runtime/Component/Render/Thing.cs', 'public class Thing : Base { [SerializeField] private int mobility; [SerializeField, Range(0, 1)]\n float m_Scale; }')
        self.write('Runtime/Component/Render/Base.cs', 'public class Base { public bool visible; }')
        self.write('Editor/ThingEditor.cs', '[CustomEditor(typeof(Thing))] class E { void F() { serializedObject.FindProperty("mobility"); '
                   'serializedObject.FindProperty("m_Scale"); serializedObject.FindProperty("visible"); serializedObject.FindProperty("movebility"); } }')
        out = []
        static_check.check_find_property(str(self.repo), out)
        self.assertEqual(1, len(out))
        self.assertIn('"movebility"', out[0][2])

    def test_mesh_pass_files_leave_backend_choice_to_the_world(self):
        self.write('Runtime/Pipeline/Pass/Geometry/DepthPass.cs', 'if (policy == EMeshDrawBackendPolicy.GPUIndirect) {}')
        self.write('Runtime/Pipeline/Pass/Geometry/GBufferPass.cs', 'var draws = m_RGBuilder.CreateMeshDrawList(viewHandle, m_GBufferMeshPass);')
        out = []
        static_check.check_mesh_passes(str(self.repo), out)
        self.assertEqual([('ERROR', 'meshpasses', 'Geometry/DepthPass.cs references EMeshDrawBackendPolicy')], out)

    def test_light_views_are_culled_without_an_occluder(self):
        cascade = 'Runtime/Pipeline/Pass/Shadow/CascadeShadowPass.cs'
        local = 'Runtime/Pipeline/Pass/Shadow/LocalShadowPass.cs'
        self.write(cascade, '// CullMeshView(new MeshViewDesc(c, default, occluder)) in a comment is ignored.\n'
                            'm_RGBuilder.CullMeshViews(m_Descs, m_Handles);')
        self.write(local, 'm_RGBuilder.CullMeshViews(m_Descs, m_Handles);')
        out = []
        static_check.check_mesh_passes(str(self.repo), out)
        self.assertEqual([], out)
        self.write(cascade, 'var a = m_RGBuilder.CullMeshView(new MeshViewDesc(Context(x, y), motion));\n'
                            'var b = m_RGBuilder.CullMeshViewOccluded(a, earlyOccluder);\n'
                            'var c = m_RGBuilder.CullMeshViewRemainder(a, b);')
        self.write(local, 'var occluder = new MeshOccluder(furthestHandle, matrix, size, mips, false);\n'
                          'm_RGBuilder.CullMeshViews(m_Descs, m_Handles);')
        out = []
        static_check.check_mesh_passes(str(self.repo), out)
        self.assertEqual(['Shadow/CascadeShadowPass.cs:1: a light view is culled with CullMeshViews, not CullMeshView',
                          'Shadow/CascadeShadowPass.cs:2: a light view is culled with CullMeshViews, not CullMeshViewOccluded',
                          'Shadow/CascadeShadowPass.cs:3: a light view is culled with CullMeshViews, not CullMeshViewRemainder',
                          'Shadow/LocalShadowPass.cs:1: a shadow pass constructs a MeshOccluder'],
                         sorted(o[2] for o in out))
        self.assertTrue(all(o[1] == 'meshpasses' for o in out))

    def test_stencil_mask_rejects_omitted_and_user_bits(self):
        self.write('Shaders/Ok.shader', 'Stencil { Ref [_StencilRefGBuffer] ReadMask 6 WriteMask 6 Comp Always Pass Replace }')
        self.write('Shaders/Open.shader', 'Stencil { Ref 1 ReadMask 1 Comp Equal Pass Keep }')
        self.write('Shaders/User.shader', 'Stencil { Ref 16 ReadMask 0xF8 WriteMask 6 }')
        out = []
        static_check.check_stencil_mask(str(self.repo), out)
        messages = [item[2] for item in out]
        self.assertTrue(all(item[1] == 'stencilmask' for item in out))
        self.assertFalse(any('Ok.shader' in message for message in messages))
        self.assertTrue(any('Open.shader' in message and 'WriteMask is omitted' in message for message in messages))
        self.assertTrue(any('User.shader' in message and 'ReadMask 0xf8' in message for message in messages))
        self.assertTrue(any('User.shader' in message and 'Ref 0x10' in message for message in messages))

    def test_emissive_admission_matches_the_pipeline_deferred_bit(self):
        self.write('Runtime/Core/StencilBits.cs', 'public const int Deferred = 2;')
        self.write('Tests/Editor/ShaderComposition/Snapshots~/Surface.shader',
                   'Name "RasterEmissivePass" Tags { "LightMode" = "RasterEmissivePass" } ZTest Equal '
                   'Stencil { Ref 2 ReadMask 2 WriteMask 0 Comp Equal Pass Keep }')
        graph = ('const int k_DeferredStencilBit = 2; EmissiveStates(InfinityTarget target) { '
                 'string deferredStencilBit = k_DeferredStencilBit.ToString(CultureInfo.InvariantCulture); '
                 'new StencilDescriptor { Ref = deferredStencilBit, ReadMask = deferredStencilBit, '
                 'WriteMask = "0", Comp = "Equal", Pass = "Keep" } }')
        self.write('Editor/ShaderGraph/InfinityPasses.cs', graph)
        out = []
        static_check.check_stencil_mask(str(self.repo), out)
        self.assertEqual([], out)

        self.write('Editor/ShaderGraph/InfinityPasses.cs', graph.replace('Bit = 2', 'Bit = 4'))
        static_check.check_stencil_mask(str(self.repo), out)
        self.assertEqual([('ERROR', 'stencilmask', 'Editor/ShaderGraph/InfinityPasses.cs: EmissiveStates must test StencilBits.Deferred with no stencil writes.')], out)

        # A composed emissive pass that writes stencil fails like a hand-written one.
        self.write('Editor/ShaderGraph/InfinityPasses.cs', graph)
        self.write('Tests/Editor/ShaderComposition/Snapshots~/Surface.shader',
                   'Name "RasterEmissivePass" Tags { "LightMode" = "RasterEmissivePass" } '
                   'Stencil { Ref 2 ReadMask 2 WriteMask 2 Comp Equal Pass Keep }')
        out = []
        static_check.check_stencil_mask(str(self.repo), out)
        self.assertEqual([('ERROR', 'stencilmask', 'Tests/Editor/ShaderComposition/Snapshots~/Surface.shader: RasterEmissivePass must test StencilBits.Deferred with no stencil writes.')], out)

    def test_opaque_mesh_passes_dither_lod_transitions(self):
        dithered = 'Pass { Tags { "LightMode" = "RasterDepthPass" } HLSLPROGRAM\n#pragma multi_compile _ INFINITY_LOD_DITHER\nLODDitheringTransition(p, f);\nENDHLSL }'
        motion_plain = 'Pass { Name "MotionVectors" Tags { "LightMode" = "MotionVectors" } HLSLPROGRAM\nENDHLSL }'
        plain = 'Pass { Tags { "LightMode" = "RasterGBufferPass" } HLSLPROGRAM\nENDHLSL }'
        self.write('Shaders/Surface/Mesh.shader', 'Tags{"InfinityMeshInstancing" = "True"}\n' + dithered + plain + motion_plain)
        self.write('Shaders/Surface/Native.shader', plain)
        out = []
        static_check.check_lod_dither(str(self.repo), out)
        self.assertEqual(2, len(out))
        self.assertIn('Mesh.shader: RasterGBufferPass', out[0][2])
        self.assertIn('Mesh.shader: MotionVectors', out[1][2])

    def test_composed_passes_dither_through_their_pass_entry(self):
        self.write('Shaders/Library/Pass/DepthPass.hlsl', 'void Entry() { ApplyLODDither(p); }')
        self.write('Shaders/Library/Pass/GBufferPass.hlsl', 'void Entry() { }')
        composed = ('Tags { "InfinityMeshInstancing" = "True" }\n'
                    'Pass { Tags { "LightMode" = "RasterDepthPass" } HLSLPROGRAM\n#pragma multi_compile _ INFINITY_LOD_DITHER\n'
                    '#include "Packages/com.infinity.render-pipeline/Shaders/Library/Pass/DepthPass.hlsl"\nENDHLSL }\n'
                    'Pass { Tags { "LightMode" = "RasterGBufferPass" } HLSLPROGRAM\n#pragma multi_compile _ INFINITY_LOD_DITHER\n'
                    '#include "Packages/com.infinity.render-pipeline/Shaders/Library/Pass/GBufferPass.hlsl"\nENDHLSL }\n')
        self.write('Tests/Editor/ShaderComposition/Snapshots~/Surface.shader', composed)
        out = []
        static_check.check_lod_dither(str(self.repo), out)
        self.assertEqual(1, len(out))
        self.assertIn('Surface.shader: RasterGBufferPass', out[0][2])

    def write_composition(self, version=1, compiler='internal const int Version = 1; class A {}'):
        self.write('Editor/ShaderComposition/Core/ShaderCompositionCompiler.cs', compiler.replace('Version = 1', 'Version = %d' % version))
        self.write('Shaders/Surface/Surface.infinityshader', 'shader "InfinityPipeline/Surface" { }\n')
        self.write('Shaders/Composition/Surface.infinityshaderlib', 'surface Standard { }\n')

    def snapshot(self, inputs, compiler_hash=None, version=1):
        compiler_hash = compiler_hash or static_check.composition_compiler_hash(str(self.repo))
        header = ['// Infinity Shader composition snapshot.', '// compiler ' + compiler_hash, '// version %d' % version]
        for path in inputs:
            text = (self.repo / path).read_text(encoding='utf-8')
            header.append('// input Packages/com.infinity.render-pipeline/%s %s' % (path, hashlib.sha256(text.encode()).hexdigest()))
        self.write('Tests/Editor/ShaderComposition/Snapshots~/Surface.shader', '\n'.join(header) + '\n\nShader "InfinityPipeline/Surface" { }\n')

    def test_composition_snapshot_tracks_compiler_version_and_inputs(self):
        inputs = ['Shaders/Surface/Surface.infinityshader', 'Shaders/Composition/Surface.infinityshaderlib']
        self.write_composition()
        self.snapshot(inputs)
        out = []
        static_check.check_composition_snapshots(str(self.repo), out)
        self.assertEqual([], out)

        # An input edited after the snapshot.
        self.write('Shaders/Composition/Surface.infinityshaderlib', 'surface Standard { hlsl "x"; }\n')
        static_check.check_composition_snapshots(str(self.repo), out)
        self.assertEqual(['Tests/Editor/ShaderComposition/Snapshots~/Surface.shader: input Packages/com.infinity.render-pipeline/'
                          'Shaders/Composition/Surface.infinityshaderlib changed; regenerate the snapshots'], [o[2] for o in out])

        # A compiler edit without regenerated snapshots, then a shader without a snapshot and an orphan snapshot.
        self.snapshot(inputs)
        self.write('Editor/ShaderComposition/Core/Parser.cs', 'class Parser {}')
        out = []
        static_check.check_composition_snapshots(str(self.repo), out)
        self.assertEqual(['Tests/Editor/ShaderComposition/Snapshots~/Surface.shader: written by another compiler revision; regenerate the snapshots'],
                         [o[2] for o in out])
        self.snapshot(inputs)
        self.write('Shaders/Surface/Hair.infinityshader', 'shader "InfinityPipeline/Hair" { }\n')
        self.write('Tests/Editor/ShaderComposition/Snapshots~/Old.shader', '// compiler x\n')
        out = []
        static_check.check_composition_snapshots(str(self.repo), out)
        self.assertEqual(['missing snapshot Tests/Editor/ShaderComposition/Snapshots~/Hair.shader',
                          'orphan snapshot Tests/Editor/ShaderComposition/Snapshots~/Old.shader'], [o[2] for o in out])

    def test_composition_compiler_change_since_commit_needs_a_version_bump(self):
        import subprocess
        inputs = ['Shaders/Surface/Surface.infinityshader', 'Shaders/Composition/Surface.infinityshaderlib']
        self.write_composition()
        self.snapshot(inputs)
        git = ['git', '-C', str(self.repo), '-c', 'user.name=check', '-c', 'user.email=check@localhost']
        subprocess.run(git[:3] + ['init', '-q'], check=True)
        subprocess.run(git + ['add', '-A'], check=True)
        subprocess.run(git + ['commit', '-q', '-m', 'snapshots'], check=True)

        self.write('Editor/ShaderComposition/Core/Parser.cs', 'class Parser {}')
        self.snapshot(inputs)
        out = []
        static_check.check_composition_snapshots(str(self.repo), out)
        self.assertEqual(['compiler sources changed since the committed snapshots without a ShaderCompositionCompiler.Version bump (still 1)'],
                         [o[2] for o in out])

        self.write_composition(version=2)
        self.snapshot(inputs, version=2)
        out = []
        static_check.check_composition_snapshots(str(self.repo), out)
        self.assertEqual([], out)

    def test_shader_graph_and_surface_share_pass_keywords(self):
        self.write('Editor/ShaderGraph/InfinityPasses.cs', '''
        public const string kRasterDepthPass = "RasterDepthPass";
        public const string kRasterForwardPass = "RasterForwardPass";
        static readonly PragmaCollection InstancedDithered = new PragmaCollection
        {
            { new PragmaDescriptor { value = "multi_compile _ INFINITY_LOD_DITHER" } },
        };
        static readonly string[] ScreenSpaceKeywords =
        {
            "multi_compile _ INFINITY_AO", "multi_compile _ INFINITY_SSR",
        };
        public static PassDescriptor RasterDepthPass(InfinityTarget target) =>
            Pass(kRasterDepthPass, "SHADERPASS_DEPTH", AlphaBlocks, PositionFields, DepthOnlyStates(target), InstancedDithered, Defines(target), Includes(null, kDepthOnly), true);
        public static PassDescriptor RasterForwardPass(InfinityTarget target) =>
            Pass(kRasterForwardPass, "SHADERPASS_FORWARD", LitBlocks, SurfaceFields, ForwardStates(target),
                With(InstancedDithered, Concat(new[] { "multi_compile _ INFINITY_SIDEBAND" }, ScreenSpaceKeywords)), Defines(target), Includes(kShading, kForward), true);
        ''')
        self.write('Editor/ShaderGraph/InfinityLitSubTarget.cs', 'InfinityPasses.RasterDepthPass(target), InfinityPasses.RasterForwardPass(target),')
        surface = ('Pass { Tags { "LightMode" = "RasterDepthPass" } HLSLPROGRAM\n#pragma multi_compile _ INFINITY_LOD_DITHER\nENDHLSL }\n'
                   'Pass { Tags { "LightMode" = "RasterForwardPass" } HLSLPROGRAM\n#pragma multi_compile_instancing\n'
                   '#pragma shader_feature_local _ _COATING\n#pragma multi_compile _ INFINITY_LOD_DITHER\n#pragma multi_compile _ INFINITY_SIDEBAND\n'
                   '#pragma multi_compile _ INFINITY_AO\n#pragma multi_compile _ INFINITY_SSR\nENDHLSL }\n')
        self.write('Tests/Editor/ShaderComposition/Snapshots~/Surface.shader', surface)
        out = []
        static_check.check_sg_parity(str(self.repo), out)
        self.assertEqual([], out)

        self.write('Tests/Editor/ShaderComposition/Snapshots~/Surface.shader',
                   surface.replace('#pragma multi_compile _ INFINITY_SSR\n', '#pragma multi_compile _ INFINITY_SSGI\n')
                   + 'Pass { Tags { "LightMode" = "Meta" } HLSLPROGRAM\nENDHLSL }\n')
        static_check.check_sg_parity(str(self.repo), out)
        self.assertEqual(['Meta exists only in InfinityPipeline/Surface',
                          'RasterForwardPass: pipeline keywords differ (graph only: INFINITY_SSR; surface only: INFINITY_SSGI)'], [o[2] for o in out])

    def test_include_guard_named_like_a_keyword_fails(self):
        self.write('Shaders/Library/AnalyticShadow.hlsl', '#ifndef INFINITY_ANALYTIC_SHADOW\n#define INFINITY_ANALYTIC_SHADOW\n#endif\n')
        self.write('Shaders/Library/Lighting.hlsl', '#ifndef INFINITY_LIGHTING_INCLUDED\n#define INFINITY_LIGHTING_INCLUDED\n#endif\n')
        self.write('Shaders/Pass/Lighting/DeferredShading.shader', '#pragma multi_compile _ INFINITY_ANALYTIC_SHADOW\n')
        self.write('Runtime/Lighting/Keywords.cs', 'static readonly GlobalKeyword Lighting = GlobalKeyword.Create("INFINITY_LIGHTING");')
        out = []
        static_check.check_keyword_guards(str(self.repo), out)
        self.assertEqual([('ERROR', 'keywordguard', 'Shaders/Library/AnalyticShadow.hlsl: include guard INFINITY_ANALYTIC_SHADOW is also a shader keyword')], out)

    def test_hidden_sidecar_meta_is_not_an_asset(self):
        self.write('._Deleted.cs.meta', 'AppleDouble metadata')
        out = []
        static_check.check_meta(str(self.repo), out)
        self.assertEqual([], out)

    def test_real_orphan_and_duplicate_guid_still_fail(self):
        guid = 'abcdef0123456789abcdef0123456789'
        self.write('Lost.cs.meta', f'guid: {guid}\n')
        self.write('Other.cs', '')
        self.write('Other.cs.meta', f'guid: {guid}\n')
        out = []
        static_check.check_meta(str(self.repo), out)
        self.assertTrue(any('orphan meta: ./Lost.cs.meta' in item[2] for item in out))
        self.assertTrue(any('duplicate guid abcdef' in item[2] for item in out))

    def test_missing_meta_still_fails(self):
        self.write('Live.cs', '')
        out = []
        static_check.check_meta(str(self.repo), out)
        self.assertEqual([('ERROR', 'meta', 'missing meta: ./Live.cs')], out)

    def test_commented_tags_are_ignored_but_live_unknown_tag_fails(self):
        self.write('Runtime/Pipeline/PipelineIDs.cs',
                   'new ShaderTagId("RasterGBufferPass"); // new ShaderTagId("UnknownPass");')
        self.write('Surface.shader', '''/* Tags { "LightMode" = "OldPass" } */
// Tags { "LightMode" = "AnotherOldPass" }
Tags { "LightMode" = "RasterGBufferPass" }
Tags { "LightMode" = "UnknownPass" }
''')
        out = []
        static_check.check_lightmode(str(self.repo), out)
        self.assertEqual([('ERROR', 'lightmode',
                          'Surface.shader: LightMode "UnknownPass" not in InfinityPassIDs')], out)

    def test_legacy_declared_lightmode_is_rejected(self):
        self.write('Runtime/Pipeline/PipelineIDs.cs', 'new ShaderTagId("DepthPass");')
        out = []
        static_check.check_lightmode(str(self.repo), out)
        self.assertTrue(any('RasterXXXPass' in item[2] for item in out))

    def test_motion_vectors_pass_name_and_lightmode_are_accepted(self):
        self.write('Runtime/Pipeline/PipelineIDs.cs', 'new ShaderTagId("RasterGBufferPass");')
        self.write('Surface.shader', 'Pass { Name "MotionVectors" Tags { "LightMode" = "MotionVectors" } }\n')
        out = []
        static_check.check_lightmode(str(self.repo), out)
        self.assertEqual([], out)

    def test_comment_delimiters_in_strings_and_newlines_are_preserved(self):
        text = '"http://host/*literal*/" /* comment\nsecond line */ "escaped\\\"//literal"\n'
        stripped = static_check.without_comments(text)
        self.assertIn('"http://host/*literal*/"', stripped)
        self.assertIn('"escaped\\\"//literal"', stripped)
        self.assertNotIn('second line', stripped)
        self.assertEqual(text.count('\n'), stripped.count('\n'))

    def test_live_broken_document_link_still_fails(self):
        self.write('README.md', '[missing](missing.md)')
        out = []
        static_check.check_links(str(self.repo), out)
        self.assertEqual([('ERROR', 'links', 'README.md: broken link missing.md')], out)

    def test_texture_view_registry_rejects_missing_or_stale_bindings(self):
        generator = pathlib.Path(__file__).resolve().parent.parent / 'TextureViews.py'
        self.write('Tools/TextureViews.py', generator.read_text(encoding='utf-8'))
        self.write('Shaders/Test.hlsl', 'Texture2D SRV_Test;')
        out = []
        static_check.check_texture_views(str(self.repo), out)
        self.assertEqual(2, len(out))
        registry = static_check.runpy.run_path(str(self.repo / 'Tools/TextureViews.py'), run_name='registry_test')
        for path, text in registry['outputs']().items():
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(text, encoding='utf-8')
        out = []
        static_check.check_texture_views(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Shaders/Test.hlsl', 'Texture2D SRV_Test;\nTexture2D SRV_New;')
        static_check.check_texture_views(str(self.repo), out)
        self.assertEqual(2, len(out))

    def test_gpu_record_layout_rejects_a_stale_generated_file(self):
        self.write('Runtime/A.cs', 'namespace N {\n// GPU-RECORD: Rec Shaders/Rec.hlsl\nstruct Rec { public float value; }\n}\n')
        self.write('Shaders/Rec.hlsl', 'struct Rec { float value; };\n')
        out = []
        static_check.check_gpu_record_layout(str(self.repo), out)
        self.assertEqual(1, len(out))
        self.assertEqual('gpurecordlayout', out[0][1])
        generated = self.repo / 'Tests/Editor/GpuRecordLayout.generated.cs'
        generated.parent.mkdir(parents=True, exist_ok=True)
        generated.write_text(static_check.gpu_record_layout_text(str(self.repo)), encoding='utf-8')
        out = []
        static_check.check_gpu_record_layout(str(self.repo), out)
        self.assertEqual([], out)
        self.write('Shaders/Rec.hlsl', 'struct Rec {\n    float value;\n    float extra;\n};\n')
        static_check.check_gpu_record_layout(str(self.repo), out)
        self.assertEqual(1, len(out))

    def historical_receipt(self):
        self.write('old.md', '[missing](missing.md)\n[another](another.md)')
        receipt = self.repo / '.receipt.json'
        receipt.write_text(json.dumps([{'path': 'old.md',
            'sha256': hashlib.sha256((self.repo / 'old.md').read_bytes()).hexdigest(),
            'links': ['missing.md'], 'reason': 'Immutable historical evidence; not current acceptance.'}]), encoding='utf-8')
        return receipt

    def test_historical_receipt_warns_only_for_exact_link(self):
        receipt = self.historical_receipt()
        out = []
        accepted = static_check.load_historical_links(str(self.repo), receipt, out)
        static_check.check_links(str(self.repo), out, accepted)
        self.assertEqual(['WARN', 'ERROR'], [item[0] for item in out])
        self.assertIn('another.md', out[1][2])

    def test_changed_historical_source_invalidates_receipt(self):
        receipt = self.historical_receipt()
        self.write('old.md', '[missing](missing.md)\nchanged')
        out = []
        accepted = static_check.load_historical_links(str(self.repo), receipt, out)
        static_check.check_links(str(self.repo), out, accepted)
        self.assertEqual({}, accepted)
        self.assertEqual(['ERROR', 'ERROR'], [item[0] for item in out])

    def test_symlinked_repository_root_preserves_exact_link_matching(self):
        receipt = self.historical_receipt()
        alias = self.repo / '.alias'
        try:
            alias.symlink_to(self.repo, target_is_directory=True)
        except (OSError, NotImplementedError) as error:
            if isinstance(error, NotImplementedError) or getattr(error, 'winerror', None) == 1314:
                self.skipTest('Windows symlink privilege unavailable (enable Developer Mode or run elevated).')
            raise
        out = []
        accepted = static_check.load_historical_links(str(alias), receipt, out)
        static_check.check_links(str(alias), out, accepted)
        self.assertEqual(['WARN', 'ERROR'], [item[0] for item in out])

    def test_fprefix_rejects_an_engine_style_type_name(self):
        self.write('Runtime/Geom.cs', 'public struct FBound { public float x; }\n')
        out = []
        static_check.check_fprefix(str(self.repo), out)
        self.assertEqual(1, len(out))
        self.assertIn('FBound', out[0][2])

    def test_fprefix_allows_a_descriptive_name(self):
        self.write('Runtime/Geom.cs', 'public struct BoundingBox { public float x; }\nfloat v0 = 0;\n')
        out = []
        static_check.check_fprefix(str(self.repo), out)
        self.assertEqual([], out)

    def test_generationname_rejects_a_versioned_type_file_and_heading(self):
        self.write('Runtime/ListV2.cs', 'public struct RecordV2 { }\n')
        self.write('Docs/Feature.md', '# Clustered light list v2\n| Light record v2 | yes |\n')
        out = []
        static_check.check_generationname(str(self.repo), out)
        messages = [item[2] for item in out]
        self.assertTrue(any('RecordV2' in message for message in messages))
        self.assertTrue(any('ListV2.cs' in message for message in messages))
        self.assertTrue(any('light list v2' in message for message in messages))

    def test_generationname_keeps_data_locals_history_and_semver(self):
        self.write('Shaders/ACES.hlsl', 'struct LegacyV2 { }\n')
        self.write('Docs~/Record/History/Old.md', '# Pipeline v2\n')
        self.write('Runtime/Math.cs', 'float v0 = 1; float4 color; float uv0;\n')
        self.write('CHANGELOG.md', '## [0.5.0] - Unreleased\n## [0.4.0]\n# Kept v2 in a released section\n')
        self.write('Docs/Note.md', 'committed v1 then queued v2 is a data snapshot.\n')
        out = []
        static_check.check_generationname(str(self.repo), out)
        self.assertEqual([], out)

    def test_historical_receipt_rejects_source_outside_repository(self):
        self.write('.receipt.json', json.dumps([{'path': '../outside.md', 'sha256': '', 'links': [], 'reason': 'no'}]))
        out = []
        self.assertEqual({}, static_check.load_historical_links(str(self.repo), self.repo / '.receipt.json', out))
        self.assertEqual('ERROR', out[0][0])


if __name__ == '__main__':
    unittest.main()
