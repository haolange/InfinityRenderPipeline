using System;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class TemporalColorSourceGpuTests
    {
        [TestCase(false,true,true,false,false)]
        [TestCase(true,true,true,false,false)]
        [TestCase(true,false,true,false,false)]
        [TestCase(true,true,false,false,false)]
        [TestCase(true,true,true,true,false)]
        [TestCase(true,true,true,false,true)]
        public void PreviousColor_UsesMotionJitterAgeCoverageAndVirtualMips(bool padded,bool valid,bool accepted,bool offscreen,bool behind)
        {
            if(!SystemInfo.supportsComputeShaders)Assert.Ignore("Compute required.");
            var shader=Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Tests/Editor/Fixtures/TemporalColorSourceContract.compute"));
            int full=padded?16:8, half=padded?8:4;
            var color=new Texture2D(full,full,TextureFormat.RGBAFloat,false,true) {filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
            var mips = ScreenSpaceRadianceTestUtility.Source(half, half, mips: true);
            var mipConfidence = ScreenSpaceRadianceTestUtility.ConfidenceSource(half, half, mips: true);
            var levels=new[] {new Color(10,20,30,.75f),new Color(40,50,60,.5f),new Color(70,80,90,.25f)};
            float[] lods={0,.5f,1,1.5f,2,3};
            using var inputs=new GraphicsBuffer(GraphicsBuffer.Target.Structured, lods.Length,16);
            using var outputs=new GraphicsBuffer(GraphicsBuffer.Target.Structured, lods.Length,16);
            int parameterSize = Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<TemporalColorParameters>();
            using var parameters = new GraphicsBuffer(GraphicsBuffer.Target.Constant, 1, parameterSize);
            var historyDepth = new Texture2D(1, 1, TextureFormat.RFloat, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            try
            {
                historyDepth.SetPixels(new[] { new Color(0.5f, 0, 0, 0) });
                historyDepth.Apply(false, false);
                var pixels=new Color[full*full];
                for(int y=0;y<full;++y)for(int x=0;x<full;++x)
                {
                    pixels[y*full+x]=x<8&&y<8?new Color(1+x*.1f,2+y*.2f,.5f,accepted?8:0):new Color(999,999,999,999);
                    if(!valid)pixels[y*full+x]=new Color(float.NaN,float.NaN,float.NaN,0);
                }
                color.SetPixels(pixels);color.Apply();
                for(int mip=0;mip<mips.mipmapCount;++mip)
                {
                    int physical=Math.Max(1,half>>mip),logical=Math.Max(1,4>>mip);
                    var values=new Color[physical*physical];var level=levels[Math.Min(mip,2)];
                    var confidences = new float[physical * physical];
                    for(int y=0;y<physical;++y)for(int x=0;x<physical;++x)
                    {
                        bool inside = x<logical&&y<logical;
                        values[y*physical+x]=inside
                            ? (accepted ? new Color(level.r*level.a,level.g*level.a,level.b*level.a,level.a) : Color.clear)
                            : new Color(999,999,999,999);
                        confidences[y*physical+x] = inside ? (accepted ? level.a : 0f) : 999f;
                    }
                    ScreenSpaceRadianceTestUtility.Write(mips, values, mip);
                    ScreenSpaceRadianceTestUtility.WriteConfidence(mipConfidence, confidences, mip);
                }
                mips.Apply(false,false);
                mipConfidence.Apply(false,false);
                var records=new Vector4[lods.Length];for(int i=0;i<lods.Length;++i)records[i]=new Vector4(.5f,.5f,.4f,lods[i]);inputs.SetData(records);
                int kernel=shader.FindKernel("SampleSource");
                shader.SetBuffer(kernel,"ContractInputs",inputs);shader.SetBuffer(kernel,"ContractResults",outputs);
                shader.SetTexture(kernel,"SRV_TemporalColor",color);shader.SetTexture(kernel,"SRV_TemporalColorMips",mips);
                shader.SetTexture(kernel,"SRV_TemporalColorMipConfidence",mipConfidence);
                shader.SetTexture(kernel,"SRV_HistoryDepthTexture",historyDepth);
                shader.SetVector("SRV_TemporalColor_InfinityView",new Vector4(8,8,full,full));
                shader.SetVector("SRV_TemporalColorMips_InfinityView",new Vector4(4,4,half,half));
                shader.SetVector("SRV_TemporalColorMipConfidence_InfinityView",new Vector4(4,4,half,half));
                shader.SetVector("SRV_HistoryDepthTexture_InfinityView",new Vector4(1,1,1,1));
                parameters.SetData(new[] { new TemporalColorParameters { resolution = new Vector4(8, 8, 1f / 8, 1f / 8), valid = valid ? 1 : 0, mipCount = 4 } });
                shader.SetConstantBuffer("CBV_TemporalColorParameters", parameters, 0, parameterSize);
                // The source was rendered at the previous jitter, (1/32, -1/16) UV from this frame's.
                using var view=new UniformBinding<ViewUniform>(new ViewUniform{view_DepthParameters=new Vector4(.1f,100,1,0),view_JitterUV=new Vector4(0,0,1f/32,-1f/16)});
                shader.SetVector("ContractMotion",new Vector4(offscreen ? 0.75f : 0.125f,0,0,0));
                var previous=Matrix4x4.identity;if(behind)previous.m33=-1;
                shader.SetMatrix("ContractInverseVP",Matrix4x4.identity);
                shader.SetMatrix("ContractPreviousVP",previous);
                shader.SetMatrix("ContractCurrentMotionVP",Matrix4x4.identity);
                shader.SetMatrix("ContractPreviousMotionVP",Matrix4x4.identity);
                shader.Dispatch(kernel,lods.Length,1,1);
                var actual=new Vector4[lods.Length];outputs.GetData(actual);
                for(int i=0;i<actual.Length;++i)
                {
                    Vector4 reference=Vector4.zero;
                    if(valid&&accepted&&!offscreen&&!behind)
                    {
                        // uv=(.5,.5)-motion-(previousJitter-currentJitter), converted to texel centers.
                        var baseValue=new Color(1+(.34375f*8-.5f)*.1f,2+(.5625f*8-.5f)*.2f,.5f,1);
                        Color Sample(int level)
                        {
                            Color value=level==0?baseValue:levels[level-1];
                            return new Color(value.r*value.a,value.g*value.a,value.b*value.a,value.a);
                        }
                        Color value=Color.LerpUnclamped(Sample((int)Math.Floor(lods[i])),Sample((int)Math.Ceiling(lods[i])),lods[i]%1);
                        reference=new Vector4(value.r/value.a,value.g/value.a,value.b/value.a,value.a);
                    }
                    for(int c=0;c<4;++c)Assert.That(actual[i][c],Is.EqualTo(reference[c]).Within(2e-4),$"LOD{lods[i]} component{c}");
                }
            }
            finally
            {
                Object.DestroyImmediate(historyDepth);Object.DestroyImmediate(color);Object.DestroyImmediate(mips);Object.DestroyImmediate(mipConfidence);Object.DestroyImmediate(shader);
            }
        }

        [TestCase(0.0625f, -0.03125f, -0.03125f, 0.0625f, 0f, 0f)]
        [TestCase(-0.03125f, 0.0625f, 0.0625f, -0.03125f, 0.125f, -0.0625f)]
        public void PreviousColor_SamplesUnjitteredHistoryWithRealProjectionOffsets(
            float currentX, float currentY, float previousX, float previousY, float motionX, float motionY)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("Compute required.");
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Tests/Editor/Fixtures/TemporalColorSourceContract.compute"));
            var color = new Texture2D(8, 8, TextureFormat.RGBAFloat, false, true)
                { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            using var inputs = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
            var mips = ScreenSpaceRadianceTestUtility.Source(1, 1, (_, _) => Color.clear);
            var mipConfidence = ScreenSpaceRadianceTestUtility.ConfidenceSource(1, 1);
            using var outputs = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
            int parameterSize = Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<TemporalColorParameters>();
            using var parameters = new GraphicsBuffer(GraphicsBuffer.Target.Constant, 1, parameterSize);
            var historyDepth = new Texture2D(1, 1, TextureFormat.RFloat, false, true)
                { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            try
            {
                ScreenSpaceRadianceTestUtility.WriteConfidence(mipConfidence, new[] { 0f }, 0);
                mipConfidence.Apply(false, false);
                historyDepth.SetPixels(new[] { new Color(0.5f, 0, 0, 0) });
                historyDepth.Apply(false, false);
                var pixels = new Color[64];
                for (int y = 0; y < 8; ++y)
                    for (int x = 0; x < 8; ++x)
                        pixels[y * 8 + x] = new Color(x * 0.1f, y * 0.2f, 0.5f, 1);
                color.SetPixels(pixels);
                color.Apply();

                Matrix4x4 projection = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(58, 1, 0.1f, 100), false);
                Matrix4x4 current = Matrix4x4.Translate(new Vector3(2 * currentX, 2 * currentY, 0)) * projection;
                Matrix4x4 previous = Matrix4x4.Translate(new Vector3(2 * previousX, 2 * previousY, 0)) * projection;
                // Use exact binary texel phases so hardware bilinear weight quantization does not
                // mask the much larger jitter and motion offsets this projection test measures.
                Vector4 point = projection.inverse * new Vector4(0.25f, -0.25f, 0.5f, 1);
                point /= point.w;
                Vector4 unjitteredClip = projection * point;
                Vector4 currentClip = current * point;
                float coordinateX = 0.5f * (unjitteredClip.x / unjitteredClip.w + 1);
                float coordinateY = 0.5f * (unjitteredClip.y / unjitteredClip.w + 1);
                inputs.SetData(new[] { new Vector4(coordinateX + currentX, coordinateY + currentY, currentClip.z / currentClip.w, 0) });
                parameters.SetData(new[] { new TemporalColorParameters { resolution = new Vector4(8, 8, 0.125f, 0.125f), valid = 1, mipCount = 1 } });
                using var view = new UniformBinding<ViewUniform>(new ViewUniform
                    { view_JitterUV = new Vector4(currentX, currentY, previousX, previousY) });
                int kernel = shader.FindKernel("SampleSource");
                shader.SetBuffer(kernel, "ContractInputs", inputs);
                shader.SetBuffer(kernel, "ContractResults", outputs);
                shader.SetTexture(kernel, "SRV_TemporalColor", color);
                shader.SetTexture(kernel, "SRV_TemporalColorMips", mips);
                shader.SetTexture(kernel, "SRV_TemporalColorMipConfidence", mipConfidence);
                shader.SetTexture(kernel, "SRV_HistoryDepthTexture", historyDepth);
                shader.SetVector("SRV_TemporalColor_InfinityView", new Vector4(8, 8, 8, 8));
                shader.SetVector("SRV_TemporalColorMips_InfinityView", new Vector4(1, 1, 1, 1));
                shader.SetVector("SRV_TemporalColorMipConfidence_InfinityView", new Vector4(1, 1, 1, 1));
                shader.SetVector("SRV_HistoryDepthTexture_InfinityView", new Vector4(1, 1, 1, 1));
                shader.SetConstantBuffer("CBV_TemporalColorParameters", parameters, 0, parameterSize);
                shader.SetVector("ContractMotion", new Vector4(motionX, motionY, 0, 0));
                shader.SetMatrix("ContractInverseVP", current.inverse);
                shader.SetMatrix("ContractPreviousVP", previous);
                shader.SetMatrix("ContractCurrentMotionVP", projection);
                shader.SetMatrix("ContractPreviousMotionVP", projection);
                shader.Dispatch(kernel, 1, 1, 1);

                var actual = new Vector4[1];
                outputs.GetData(actual);
                Assert.That(actual[0].x, Is.EqualTo(((coordinateX - motionX) * 8 - 0.5f) * 0.1f).Within(2e-4f));
                Assert.That(actual[0].y, Is.EqualTo(((coordinateY - motionY) * 8 - 0.5f) * 0.2f).Within(2e-4f));
                Assert.That(actual[0].z, Is.EqualTo(0.5f).Within(2e-4f));
                Assert.That(actual[0].w, Is.EqualTo(1).Within(2e-4f));
            }
            finally
            {
                Object.DestroyImmediate(historyDepth);
                Object.DestroyImmediate(color);
                Object.DestroyImmediate(mips);
                Object.DestroyImmediate(mipConfidence);
                Object.DestroyImmediate(shader);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PreviousColor_RejectsDisoccludedHitWithHistoryDepth(bool matchingDepth)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("Compute required.");
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Tests/Editor/Fixtures/TemporalColorSourceContract.compute"));
            var color = new Texture2D(8, 8, TextureFormat.RGBAFloat, false, true)
                { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var historyDepth = new Texture2D(8, 8, TextureFormat.RFloat, false, true)
                { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var mips = ScreenSpaceRadianceTestUtility.Source(1, 1, (_, _) => Color.clear);
            var mipConfidence = ScreenSpaceRadianceTestUtility.ConfidenceSource(1, 1);
            using var inputs = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
            using var outputs = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
            int parameterSize = Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<TemporalColorParameters>();
            using var parameters = new GraphicsBuffer(GraphicsBuffer.Target.Constant, 1, parameterSize);
            try
            {
                ScreenSpaceRadianceTestUtility.WriteConfidence(mipConfidence, new[] { 0f }, 0);
                mipConfidence.Apply(false, false);
                var pixels = new Color[64];
                for (int i = 0; i < 64; ++i) pixels[i] = new Color(0.75f, 0.5f, 0.25f, 1);
                color.SetPixels(pixels);
                color.Apply(false, false);

                Matrix4x4 projection = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60, 1, 0.1f, 100), false);
                Vector4 expectedClip = projection * new Vector4(0, 0, -5, 1);
                Vector4 occludedClip = projection * new Vector4(0, 0, -2, 1);
                float expectedRawDepth = expectedClip.z / expectedClip.w;
                float historyRawDepth = matchingDepth ? expectedRawDepth : occludedClip.z / occludedClip.w;

                var depthPixels = new Color[64];
                for (int i = 0; i < 64; ++i) depthPixels[i] = new Color(historyRawDepth, 0, 0, 0);
                historyDepth.SetPixels(depthPixels);
                historyDepth.Apply(false, false);

                inputs.SetData(new[] { new Vector4(0.5f, 0.5f, expectedRawDepth, 0) });
                parameters.SetData(new[] { new TemporalColorParameters { resolution = new Vector4(8, 8, 0.125f, 0.125f), valid = 1, mipCount = 1, historyDepthValid = 1 } });
                using var view = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    view_DepthParameters = new Vector4(0.1f, 100f, 0f, SystemInfo.usesReversedZBuffer ? 1f : 0f)
                });
                int kernel = shader.FindKernel("SampleSource");
                shader.SetBuffer(kernel, "ContractInputs", inputs);
                shader.SetBuffer(kernel, "ContractResults", outputs);
                shader.SetTexture(kernel, "SRV_TemporalColor", color);
                shader.SetTexture(kernel, "SRV_TemporalColorMips", mips);
                shader.SetTexture(kernel, "SRV_TemporalColorMipConfidence", mipConfidence);
                shader.SetTexture(kernel, "SRV_HistoryDepthTexture", historyDepth);
                shader.SetVector("SRV_TemporalColor_InfinityView", new Vector4(8, 8, 8, 8));
                shader.SetVector("SRV_TemporalColorMips_InfinityView", new Vector4(1, 1, 1, 1));
                shader.SetVector("SRV_TemporalColorMipConfidence_InfinityView", new Vector4(1, 1, 1, 1));
                shader.SetVector("SRV_HistoryDepthTexture_InfinityView", new Vector4(8, 8, 8, 8));
                shader.SetConstantBuffer("CBV_TemporalColorParameters", parameters, 0, parameterSize);
                shader.SetVector("ContractMotion", Vector4.zero);
                shader.SetMatrix("ContractInverseVP", projection.inverse);
                shader.SetMatrix("ContractPreviousVP", projection);
                shader.SetMatrix("ContractCurrentMotionVP", projection);
                shader.SetMatrix("ContractPreviousMotionVP", projection);
                shader.Dispatch(kernel, 1, 1, 1);

                var actual = new Vector4[1];
                outputs.GetData(actual);
                if (matchingDepth)
                {
                    Assert.That(actual[0].x, Is.EqualTo(0.75f).Within(1e-4f));
                    Assert.That(actual[0].w, Is.EqualTo(1f).Within(1e-4f));
                }
                else
                {
                    Assert.That(actual[0], Is.EqualTo(Vector4.zero));
                }
            }
            finally
            {
                Object.DestroyImmediate(historyDepth);
                Object.DestroyImmediate(color);
                Object.DestroyImmediate(mips);
                Object.DestroyImmediate(mipConfidence);
                Object.DestroyImmediate(shader);
            }
        }
    }
}
