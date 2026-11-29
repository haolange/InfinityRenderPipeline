using System;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    internal static class ScreenSpaceRadianceTestUtility
    {
        internal static RenderTexture Target(int width, int height, bool mips = false, bool halfPrecision = false)
        {
            var descriptor = new RenderTextureDescriptor(width, height)
            {
                graphicsFormat = halfPrecision ? GraphicsFormat.R16G16B16A16_SFloat : GraphicsFormat.R32G32B32A32_SFloat,
                depthBufferBits = 0,
                dimension = TextureDimension.Tex2D,
                enableRandomWrite = true,
                useMipMap = mips,
                autoGenerateMips = false
            };
            var texture = new RenderTexture(descriptor) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            Assert.IsTrue(texture.Create());
            Assert.AreEqual(descriptor.graphicsFormat, texture.graphicsFormat);
            return texture;
        }

        internal static RenderTexture Confidence(int width, int height, bool mips = false)
        {
            var descriptor = new RenderTextureDescriptor(width, height)
            {
                graphicsFormat = GraphicsFormat.R32_SFloat,
                depthBufferBits = 0,
                dimension = TextureDimension.Tex2D,
                enableRandomWrite = true,
                useMipMap = mips,
                autoGenerateMips = false
            };
            var texture = new RenderTexture(descriptor) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            Assert.IsTrue(texture.Create());
            return texture;
        }

        internal static Texture2D Source(int width, int height, bool mips = false, bool halfPrecision = false)
        {
            return new Texture2D(width, height, halfPrecision ? TextureFormat.RGBAHalf : TextureFormat.RGBAFloat, mips, true)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
        }

        internal static Texture2D ConfidenceSource(int width, int height, bool mips = false)
        {
            return new Texture2D(width, height, TextureFormat.RFloat, mips, true)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
        }

        internal static Texture2D Source(int width, int height, Func<int, int, Color> color)
        {
            Texture2D texture = Source(width, height);
            var values = new Color[width * height];
            for (int y = 0; y < height; ++y)
            for (int x = 0; x < width; ++x)
                values[y * width + x] = color(x, y);
            Write(texture, values, 0);
            texture.Apply(false, false);
            return texture;
        }

        internal static void Write(Texture2D texture, Color[] values, int mip)
        {
            if (texture.graphicsFormat == GraphicsFormat.R16G16B16A16_SFloat)
                texture.SetPixelData(Array.ConvertAll(values, c => new half4((half)c.r, (half)c.g, (half)c.b, (half)c.a)), mip);
            else
                texture.SetPixelData(values, mip);
        }

        internal static void WriteConfidence(Texture2D texture, float[] values, int mip)
        {
            texture.SetPixelData(values, mip);
        }

        internal static float[] Read(RenderTexture texture, int mip = 0)
        {
            var request = AsyncGPUReadback.Request(texture, mip);
            request.WaitForCompletion();
            Assert.IsFalse(request.hasError);
            return Unpack(request, texture.graphicsFormat == GraphicsFormat.R16G16B16A16_SFloat);
        }

        internal static float[] Read(RenderTexture color, RenderTexture confidence, int mip = 0)
        {
            float[] values = Read(color, mip);
            var request = AsyncGPUReadback.Request(confidence, mip);
            request.WaitForCompletion();
            Assert.IsFalse(request.hasError);
            var weights = request.GetData<float>();
            for (int i = 0; i < weights.Length; ++i)
                values[i * 4 + 3] = weights[i];
            return values;
        }

        internal static float[] Unpack(AsyncGPUReadbackRequest request, bool halfPrecision = false)
        {
            var values = new float[request.width * request.height * 4];
            if (halfPrecision)
            {
                var plane = request.GetData<half4>();
                for (int i = 0; i < plane.Length; ++i)
                {
                    values[i * 4] = (float)plane[i].x;
                    values[i * 4 + 1] = (float)plane[i].y;
                    values[i * 4 + 2] = (float)plane[i].z;
                    values[i * 4 + 3] = (float)plane[i].w;
                }
            }
            else
            {
                var plane = request.GetData<Color>();
                for (int i = 0; i < plane.Length; ++i)
                {
                    values[i * 4] = plane[i].r;
                    values[i * 4 + 1] = plane[i].g;
                    values[i * 4 + 2] = plane[i].b;
                    values[i * 4 + 3] = plane[i].a;
                }
            }
            return values;
        }
    }
}
