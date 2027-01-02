using System;
using UnityEditor.ShaderGraph;
using UnityEngine.Rendering;

namespace UnityEditor.Rendering.Infinity.ShaderGraph
{
    // Assets/Create/Shader Graph/Infinity: new graphs with the Infinity target and the sub-target's blocks.
    // Window/Infinity/Developer Tools/Shaders/Create Shader Graph Validation Graphs: the explicit validation command of the three sub-targets.
    internal static class InfinityShaderGraphMenus
    {
        private const int kPriority = CoreUtils.Sections.section1 + CoreUtils.Priorities.assetsCreateShaderMenuPriority;

        [MenuItem("Assets/Create/Shader Graph/Infinity/Lit Shader Graph", priority = kPriority)]
        private static void CreateLitGraph()
        {
            Create(typeof(InfinityLitSubTarget), new[]
            {
                BlockFields.VertexDescription.Position, BlockFields.VertexDescription.Normal, BlockFields.VertexDescription.Tangent,
                BlockFields.SurfaceDescription.BaseColor, BlockFields.SurfaceDescription.NormalTS, BlockFields.SurfaceDescription.Metallic,
                InfinityBlockFields.SurfaceDescription.Roughness, InfinityBlockFields.SurfaceDescription.SpecularLevel, BlockFields.SurfaceDescription.Emission,
            });
        }

        [MenuItem("Assets/Create/Shader Graph/Infinity/Unlit Shader Graph", priority = kPriority + 1)]
        private static void CreateUnlitGraph()
        {
            Create(typeof(InfinityUnlitSubTarget), new[]
            {
                BlockFields.VertexDescription.Position, BlockFields.VertexDescription.Normal, BlockFields.VertexDescription.Tangent,
                BlockFields.SurfaceDescription.BaseColor, BlockFields.SurfaceDescription.Emission, BlockFields.SurfaceDescription.Alpha,
            });
        }

        [MenuItem("Assets/Create/Shader Graph/Infinity/Decal Shader Graph", priority = kPriority + 2)]
        private static void CreateDecalGraph()
        {
            Create(typeof(InfinityDecalSubTarget), new[]
            {
                BlockFields.VertexDescription.Position, BlockFields.VertexDescription.Normal, BlockFields.VertexDescription.Tangent,
                BlockFields.SurfaceDescription.BaseColor, BlockFields.SurfaceDescription.NormalTS, BlockFields.SurfaceDescription.Metallic,
                InfinityBlockFields.SurfaceDescription.Roughness, BlockFields.SurfaceDescription.Occlusion, BlockFields.SurfaceDescription.Alpha,
            });
        }

        // One graph per sub-target with every block it offers, written into a new InfinityShaderGraphValidation folder under
        // the selected project folder (InfinityShaderGraphValidation.CreateGraphs never overwrites a graph), imported, and
        // reported with its shader compiler message count.
        [MenuItem("Window/Infinity/Developer Tools/Shaders/Create Shader Graph Validation Graphs")]
        private static void CreateValidationGraphs()
        {
            string selected = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (!AssetDatabase.IsValidFolder(selected) || !selected.StartsWith("Assets", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Select a folder under Assets to receive the validation graphs.");
            }
            string[] paths = InfinityShaderGraphValidation.CreateGraphs(selected + "/InfinityShaderGraphValidation");
            foreach (string path in paths)
            {
                var shader = AssetDatabase.LoadAssetAtPath<UnityEngine.Shader>(path);
                int messages = UnityEditor.ShaderUtil.GetShaderMessageCount(shader);
                if (messages > 0)
                {
                    UnityEngine.Debug.LogError(path + ": " + messages + " shader compiler message(s).", shader);
                }
                else
                {
                    UnityEngine.Debug.Log(path + ": imported without shader compiler messages.", shader);
                }
            }
        }

        private static void Create(Type subTarget, BlockFieldDescriptor[] blocks)
        {
            var target = (InfinityTarget)Activator.CreateInstance(typeof(InfinityTarget));
            target.TrySetActiveSubTarget(subTarget);
            GraphUtil.CreateNewGraphWithOutputs(new Target[] { target }, blocks);
        }
    }
}
