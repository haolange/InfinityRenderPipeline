using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.VFX;
using UnityEngine;

namespace UnityEditor.Rendering.Infinity.ShaderGraph
{
    internal sealed class InfinityVFXBinder : VFXSRPBinder
    {
        public override string templatePath => InfinityTarget.kPackagePath + "/Editor/ShaderGraph/VFX";
        public override string runtimePath => InfinityTarget.kPackagePath + "/Shaders/VFX";
        public override string SRPAssetTypeStr => "InfinityRenderPipelineAsset";
        public override Type SRPOutputDataType => typeof(InfinityVFXSubOutput);

        public override bool AllowMaterialOverride(ShaderGraphVfxAsset shaderGraph) => false;

        public override VFXAbstractRenderedOutput.BlendMode GetBlendModeFromMaterial(ShaderGraphVfxAsset shaderGraph, VFXMaterialSerializedSettings settings)
        {
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(AssetDatabase.GetAssetPath(shaderGraph));
            return shader.FindSubshaderTagValue(0, new UnityEngine.Rendering.ShaderTagId("InfinityBlend")).name switch
            {
                "Alpha" => VFXAbstractRenderedOutput.BlendMode.Alpha,
                "Additive" => VFXAbstractRenderedOutput.BlendMode.Additive,
                "Premultiply" => VFXAbstractRenderedOutput.BlendMode.AlphaPremultiplied,
                _ => VFXAbstractRenderedOutput.BlendMode.Opaque
            };
        }

        public override List<PassCollection.Item> FilterOutPasses(PassCollection passes, VFXContext context)
        {
            var output = (VFXAbstractParticleOutput)context;
            return passes.Where(pass => pass.descriptor.lightMode switch
            {
                "MotionVectors" => output.hasMotionVector,
                "ShadowCaster" => output.hasShadowCasting,
                _ => true
            }).ToList();
        }

        public override ShaderGraphBinder GetShaderGraphDescriptor(VFXContext context, VFXTaskCompiledData data)
        {
            var attributes = Structs.Attributes;
            var fields = attributes.fields.Where(field => field.name != "vertexID" && field.name != "instanceID").ToList();
            fields.Add(new FieldDescriptor(attributes.name, "vertexID", "", ShaderValueType.Uint, "VERTEXID_SEMANTIC"));
            fields.Add(new FieldDescriptor(attributes.name, "instanceID", "", ShaderValueType.Uint, "INSTANCEID_SEMANTIC"));
            attributes.fields = fields.ToArray();

            var surface = Structs.SurfaceDescriptionInputs;
            var inputs = surface.fields.ToList();
            if (data.SGInputs != null)
            {
                foreach (var input in data.SGInputs.fragInputs)
                {
                    if (inputs.Any(field => field.name == input.Key))
                        continue;
                    var type = VFXExpression.TypeToType(input.Value.valueType);
                    inputs.Add(new FieldDescriptor(surface.name, input.Key, "", VFXSubTarget.kVFXShaderValueTypeMap[type]));
                }
            }
            surface.fields = inputs.ToArray();
            var dependencies = new DependencyCollection();
            FieldDescriptor worldToElement = StructFields.SurfaceDescriptionInputs.worldToElement;
            FieldDescriptor elementToWorld = StructFields.SurfaceDescriptionInputs.elementToWorld;
            var matrices = new[]
            {
                StructFields.Varyings.worldToElement0, StructFields.Varyings.worldToElement1, StructFields.Varyings.worldToElement2,
                StructFields.Varyings.elementToWorld0, StructFields.Varyings.elementToWorld1, StructFields.Varyings.elementToWorld2
            };
            for (int index = 0; index < matrices.Length; index++)
                dependencies.Add(new FieldDependency(index < 3 ? worldToElement : elementToWorld, matrices[index]));
            dependencies.Add(new FieldDependency(Fields.WorldToObject, worldToElement));
            dependencies.Add(new FieldDependency(Fields.ObjectToWorld, elementToWorld));
            dependencies.Add(new FieldDependency(StructFields.SurfaceDescriptionInputs.ObjectSpaceNormal, elementToWorld));
            dependencies.Add(new FieldDependency(StructFields.SurfaceDescriptionInputs.ObjectSpacePosition, worldToElement));
            dependencies.Add(new FieldDependency(StructFields.SurfaceDescriptionInputs.ObjectSpaceViewDirection, worldToElement));
            dependencies.Add(new FieldDependency(StructFields.SurfaceDescriptionInputs.ObjectSpaceTangent, worldToElement));
            dependencies.Add(new FieldDependency(StructFields.SurfaceDescriptionInputs.ObjectSpaceBiTangent, worldToElement));
            return new ShaderGraphBinder
            {
                baseStructs = new StructCollection { attributes, Structs.VertexDescriptionInputs, surface },
                varyingsAdditionalFields = matrices,
                fieldDependencies = dependencies,
                pragmasReplacement = new[] { (Pragma.Vertex("vert"), Pragma.Vertex("VertVFX")) }
            };
        }

        public override bool IsShaderVFXCompatible(Shader shader)
            => string.Equals(shader.FindSubshaderTagValue(0, new UnityEngine.Rendering.ShaderTagId("InfinityVFX")).name, "True", StringComparison.OrdinalIgnoreCase);
    }
}
