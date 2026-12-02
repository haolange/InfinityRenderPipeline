using System;
using NUnit.Framework;
using Unity.Collections;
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

        internal static RenderTexture ConfidenceOcclusion(int width, int height, bool mips = false)
        {
            var descriptor = new RenderTextureDescriptor(width, height)
            {
                graphicsFormat = GraphicsFormat.R8G8_UNorm,
                depthBufferBits = 0,
                dimension = TextureDimension.Tex2D,
                enableRandomWrite = true,
                useMipMap = mips,
                autoGenerateMips = false
            };
            var texture = new RenderTexture(descriptor) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            Assert.IsTrue(texture.Create());
            Assert.AreEqual(GraphicsFormat.R8G8_UNorm, texture.graphicsFormat);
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

        internal static Texture2D ConfidenceOcclusionSource(int width, int height, bool mips = false)
        {
            return new Texture2D(width, height, GraphicsFormat.R8G8_UNorm, mips ? TextureCreationFlags.MipChain : TextureCreationFlags.None)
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

        internal static void WriteConfidenceOcclusion(Texture2D texture, Vector2[] values, int mip)
        {
            var encoded = new byte[values.Length * 2];
            for (int i = 0; i < values.Length; ++i)
            {
                encoded[i * 2] = (byte)Mathf.RoundToInt(Mathf.Clamp01(values[i].x) * 255f);
                encoded[i * 2 + 1] = (byte)Mathf.RoundToInt(Mathf.Clamp01(values[i].y) * 255f);
            }
            texture.SetPixelData(encoded, mip);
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
            if (confidence.graphicsFormat == GraphicsFormat.R8_UNorm)
            {
                NativeArray<byte> bytes = request.GetData<byte>();
                for (int i = 0; i < bytes.Length; ++i)
                    values[i * 4 + 3] = bytes[i] / 255f;
            }
            else if (confidence.graphicsFormat == GraphicsFormat.R8G8_UNorm)
            {
                NativeArray<byte> bytes = request.GetData<byte>();
                int count = bytes.Length / 2;
                for (int i = 0; i < count; ++i)
                    values[i * 4 + 3] = bytes[i * 2] / 255f;
            }
            else
            {
                var weights = request.GetData<float>();
                for (int i = 0; i < weights.Length; ++i)
                    values[i * 4 + 3] = weights[i];
            }
            return values;
        }

        internal static float[] ReadReflection(RenderTexture color, RenderTexture confOcc, out float[] occlusion, int mip = 0)
        {
            float[] values = Read(color, mip);
            var request = AsyncGPUReadback.Request(confOcc, mip);
            request.WaitForCompletion();
            Assert.IsFalse(request.hasError);
            Assert.AreEqual(GraphicsFormat.R8G8_UNorm, confOcc.graphicsFormat);
            NativeArray<byte> bytes = request.GetData<byte>();
            int count = bytes.Length / 2;
            occlusion = new float[count];
            for (int i = 0; i < count; ++i)
            {
                values[i * 4 + 3] = bytes[i * 2] / 255f;
                occlusion[i] = bytes[i * 2 + 1] / 255f;
            }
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
