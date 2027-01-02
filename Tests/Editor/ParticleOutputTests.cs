using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class ParticleOutputTests
    {
        [TestCase("InfinityParticles", "RasterTranslucentT0Pass", 5000)]
        [TestCase("GraphParticles", "RasterTranslucentT2Pass", 3000)]
        public void ParticleGraphGeneratesOneRoutedOutput(string name, string lightMode, int queue)
        {
            var path = "Packages/com.infinity.render-pipeline/Tests/Editor/VFX/" + name + ".vfx";
            var assets = AssetDatabase.LoadAllAssetsAtPath(path);
            var shader = assets.OfType<Shader>().Single();
            var material = assets.OfType<Material>().First();
            var tag = new ShaderTagId("LightMode");
            var modes = Enumerable.Range(0, shader.passCount).Select(index => shader.FindPassTagValue(index, tag).name).ToArray();
            Assert.AreEqual(1, modes.Count(mode => mode == lightMode));
            Assert.IsTrue(modes.Any(mode => string.Equals(mode, "ShadowCaster", System.StringComparison.OrdinalIgnoreCase)));
            Assert.AreEqual(queue, material.renderQueue);
            for (int index = 0; index < material.passCount; index++)
                ShaderUtil.CompilePass(material, index, true);
            Assert.IsFalse(ShaderUtil.ShaderHasError(shader), string.Join("\n", ShaderUtil.GetShaderMessages(shader).Select(message => message.message)));
            foreach (var compute in assets.OfType<ComputeShader>())
                Assert.IsFalse(ShaderUtil.GetComputeShaderMessages(compute).Any(message => message.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error), compute.name);
        }
    }
}
