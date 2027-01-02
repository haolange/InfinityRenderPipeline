using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.MaterialPipeline
{
    public static class MaterialRouteUtility
    {
        private sealed class MeshRoute
        {
            internal int route, stage, queue, emissive;
            internal float displacement;
            internal Shader shader;
            // The shader's ShadowCaster and SurfelCapture pass indices, -1 when it has none (global illumination draws native
            // occluders with the first and captures surfel materials with the second).
            internal int shadowCasterPass, surfelCapturePass;
        }
        public const string EmissivePassName = "RasterEmissivePass";
        private static readonly string[] s_RoutedPasses = { "RasterGBufferPass", "RasterForwardPass", EmissivePassName, "RasterDepthPass", "RasterShadowPass", "ShadowCaster", "MotionVectors",
            "RasterTranslucentDepthPass", "RasterTranslucentT0Pass", "RasterTranslucentT1Pass", "RasterTranslucentT2Pass" };

        /// <summary>
        /// The one authority for which passes a surface route and translucent stage draw. Pass state on the material and
        /// mesh-pass membership both derive from it.
        /// </summary>
        public static bool RouteEnablesPass(int route, int stage, string lightMode, bool emissive = false)
        {
            bool opaque = stage == 0;
            switch (lightMode)
            {
                case "RasterGBufferPass":
                    return opaque;
                case "RasterForwardPass":
                    return opaque && route == 1;
                case EmissivePassName:
                    return opaque && route == 0 && emissive;
                case "RasterDepthPass":
                case "RasterShadowPass":
                case "ShadowCaster":
                case "MotionVectors":
                    return opaque;
                case "RasterTranslucentDepthPass":
                    return !opaque;
                case "RasterTranslucentT0Pass":
                    return stage == 1;
                case "RasterTranslucentT1Pass":
                    return stage == 2;
                case "RasterTranslucentT2Pass":
                    return stage == 3;
                default:
                    throw new ArgumentOutOfRangeException(nameof(lightMode), lightMode, "Not a routed pass.");
            }
        }
        private static readonly ConditionalWeakTable<Material, MeshRoute>.CreateValueCallback s_CreateMeshRoute = CaptureMeshRoute;
        private static readonly ConditionalWeakTable<Material, MeshRoute> s_MeshRoutes = new ConditionalWeakTable<Material, MeshRoute>();

        private static MeshRoute CaptureMeshRoute(Material material)
        {
            Read(material, out int route, out int stage);
            return new MeshRoute
            {
                route = route, stage = stage, queue = material.renderQueue, shader = material.shader, emissive = EmissionActive(material) ? 1 : 0,
                displacement = VertexDisplacement(material, ResolveRouting(material.shader)),
                shadowCasterPass = material.FindPass("ShadowCaster"),
                surfelCapturePass = material.FindPass("RasterSurfelCapturePass"),
            };
        }

        // The material's SurfelCapture pass index as of the last routing notification, -1 when its shader has none.
        internal static int ReadSurfelCapturePass(Material material) => s_MeshRoutes.GetValue(material, s_CreateMeshRoute).surfelCapturePass;

        // The material's ShadowCaster pass index as of the last routing notification, -1 when its shader has none.
        internal static int ReadShadowCasterPass(Material material) => s_MeshRoutes.GetValue(material, s_CreateMeshRoute).shadowCasterPass;
        internal static void ReadMeshRoute(Material material, out int route, out int stage, out int queue, out Shader shader)
        {
            var state = s_MeshRoutes.GetValue(material, s_CreateMeshRoute);
            route = state.route;
            stage = state.stage;
            queue = state.queue;
            shader = state.shader;
        }

        // The vertex displacement bound (meters) the material's enabled displacement features declare, as of the last
        // routing notification; 0 when no feature moves its vertices.
        internal static float ReadMeshDisplacement(Material material) => s_MeshRoutes.GetValue(material, s_CreateMeshRoute).displacement;

        private static readonly int ID_SurfaceRoute          = Shader.PropertyToID("_SurfaceRoute");
        private static readonly int ID_TranslucentStage      = Shader.PropertyToID("_TranslucentStage");
        private static readonly int ID_StencilRefGBuffer     = Shader.PropertyToID("_StencilRefGBuffer");
        private static readonly int ID_EmissionColor         = Shader.PropertyToID("_EmissionColor");

        // Stencil the GBuffer pass writes under WriteMask 6 (Shaders/Library/Stencil.hlsl): bit 1 admits a deferred pixel to
        // deferred shading, bit 2 a screen-space subsurface pixel to scattering. Forward clears both.
        private const float k_StencilRefDeferred   = StencilBits.Deferred;
        private const float k_StencilRefForward    = 0.0f;
        private const float k_StencilRefSubsurface = StencilBits.Subsurface;

        // The routing contract of a shader, from the subshader tags the composition compiler and the Shader Graph target
        // write: the routes it may take, the material keywords that require the forward route, and the keyword of
        // screen-space subsurface scattering. Resolved once per shader and dropped when shaders import.
        // Reserved only for explicitly authored T0/T2 passes. Native unlit and Canvas queues are unchanged.
        internal const int HalfResolutionQueue = 5000;

        private sealed class ShaderRouting
        {
#if UNITY_EDITOR
            internal LocalKeywordSpace keywordSpace;
#endif
            internal bool routesDeferred;
            internal bool routesForward;
            internal LocalKeyword[] forwardKeywords;
            internal LocalKeyword subsurfaceKeyword;
            internal bool hasSubsurfaceKeyword;
            // Features that move vertices (tag InfinityVertexDisplacement, "_KEYWORD:_BoundProperty" pairs): the keyword and
            // the float property that bounds its displacement in meters.
            internal LocalKeyword[] displacementKeywords;
            internal int[] displacementBounds;
        }

        private static readonly ShaderTagId s_RoutesTag = new ShaderTagId("InfinityRoutes");
        private static readonly ShaderTagId s_ForwardKeywordsTag = new ShaderTagId("InfinityForwardKeywords");
        private static readonly ShaderTagId s_SubsurfaceKeywordTag = new ShaderTagId("InfinitySubsurfaceKeyword");
        private static readonly ShaderTagId s_VertexDisplacementTag = new ShaderTagId("InfinityVertexDisplacement");
        // Unity renders motion vectors every frame for a renderer whose material carries this tag, as vertex animation needs.
        private static readonly ShaderTagId s_AlwaysRenderMotionVectorsTag = new ShaderTagId("AlwaysRenderMotionVectors");
        private static readonly Dictionary<Shader, ShaderRouting> s_ShaderRoutings = new Dictionary<Shader, ShaderRouting>();

        // A shader import can change a shader's routing tags; the next read resolves them again.
        public static void NotifyShadersChanged()
        {
            s_ShaderRoutings.Clear();
        }

        private static bool IsEnabled(Material material, in LocalKeyword keyword)
        {
#if UNITY_EDITOR
            // ValidateMaterial can run inside shader import before the keyword-space invalidation notification.
            return material.IsKeywordEnabled(keyword.name);
#else
            return material.IsKeywordEnabled(keyword);
#endif
        }

        private static ShaderRouting ResolveRouting(Shader shader)
        {
            if (s_ShaderRoutings.TryGetValue(shader, out ShaderRouting cached))
            {
#if UNITY_EDITOR
                if (cached.keywordSpace != shader.keywordSpace)
                    s_ShaderRoutings.Remove(shader);
                else
#endif
                    return cached;
            }
            string routes = shader.FindSubshaderTagValue(0, s_RoutesTag).name;
            if (string.IsNullOrEmpty(routes))
            {
                throw new InvalidOperationException($"Shader '{shader.name}' declares no InfinityRoutes tag, so it cannot take a surface route.");
            }
            var routing = new ShaderRouting();
#if UNITY_EDITOR
            routing.keywordSpace = shader.keywordSpace;
#endif
            foreach (string route in routes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                routing.routesDeferred |= route == "Deferred";
                routing.routesForward |= route == "Forward";
            }
            string[] forward = TagWords(shader, s_ForwardKeywordsTag);
            routing.forwardKeywords = new LocalKeyword[forward.Length];
            for (int index = 0; index < forward.Length; ++index)
            {
                routing.forwardKeywords[index] = new LocalKeyword(shader, forward[index]);
            }
            string subsurface = shader.FindSubshaderTagValue(0, s_SubsurfaceKeywordTag).name;
            routing.hasSubsurfaceKeyword = !string.IsNullOrEmpty(subsurface);
            if (routing.hasSubsurfaceKeyword)
            {
                routing.subsurfaceKeyword = new LocalKeyword(shader, subsurface);
            }
            string[] displacements = TagWords(shader, s_VertexDisplacementTag);
            routing.displacementKeywords = new LocalKeyword[displacements.Length];
            routing.displacementBounds = new int[displacements.Length];
            for (int index = 0; index < displacements.Length; ++index)
            {
                int separator = displacements[index].IndexOf(':');
                if (separator <= 0 || separator == displacements[index].Length - 1)
                {
                    throw new InvalidOperationException($"Shader '{shader.name}' has a malformed InfinityVertexDisplacement entry '{displacements[index]}'.");
                }
                routing.displacementKeywords[index] = new LocalKeyword(shader, displacements[index].Substring(0, separator));
                routing.displacementBounds[index] = Shader.PropertyToID(displacements[index].Substring(separator + 1));
            }
            s_ShaderRoutings.Add(shader, routing);
            return routing;
        }

        // Whether a material of any shader enables a feature that moves its vertices: false for a shader without surface
        // routing. Editor tools ask; the frame reads ReadMeshDisplacement.
        internal static bool DisplacesVertices(Material material)
        {
            return material != null && material.shader != null && !string.IsNullOrEmpty(material.shader.FindSubshaderTagValue(0, s_RoutesTag).name)
                && VertexDisplacement(material, ResolveRouting(material.shader)) > 0.0f;
        }

        // The largest bound among the enabled displacement features, 0 when none is enabled. A bound is meters: a negative or
        // non-finite one is raised here, where the frame first reads it.
        private static float VertexDisplacement(Material material, ShaderRouting routing)
        {
            float displacement = 0.0f;
            for (int index = 0; index < routing.displacementKeywords.Length; ++index)
            {
                if (IsEnabled(material, routing.displacementKeywords[index]))
                {
                    float bound = material.GetFloat(routing.displacementBounds[index]);
                    if (!(bound >= 0.0f) || float.IsInfinity(bound))
                    {
                        throw new InvalidOperationException($"Material '{material.name}' enables {routing.displacementKeywords[index].name}, whose displacement bound must be a finite number of meters >= 0 (is {bound}).");
                    }
                    displacement = Mathf.Max(displacement, bound);
                }
            }
            return displacement;
        }

        // The space-separated words of a subshader tag; an absent tag has none.
        internal static string[] TagWords(Shader shader, ShaderTagId tag)
        {
            string value = shader.FindSubshaderTagValue(0, tag).name;
            return string.IsNullOrEmpty(value) ? Array.Empty<string>() : value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        }

        // The first enabled keyword that requires the forward route, or null.
        private static string ForwardKeyword(Material material, ShaderRouting routing)
        {
            foreach (LocalKeyword keyword in routing.forwardKeywords)
            {
                if (IsEnabled(material, keyword))
                {
                    return keyword.name;
                }
            }
            return null;
        }

        private static bool SubsurfaceEnabled(Material material, ShaderRouting routing)
        {
            return routing.hasSubsurfaceKeyword && IsEnabled(material, routing.subsurfaceKeyword);
        }

        // Validation only: never writes. The route must be one the shader takes, and a keyword that requires the forward
        // route or screen-space scattering requires Forward (opaque, for scattering).
        public static void Read(Material material, out int surfaceRoute, out int translucentStage)
        {
            if (material == null)
                throw new ArgumentNullException(nameof(material));

            surfaceRoute = ReadIndex(material, ID_SurfaceRoute, "_SurfaceRoute", 1);
            translucentStage = ReadIndex(material, ID_TranslucentStage, "_TranslucentStage", 3);
            Validate(material, ResolveRouting(material.shader), surfaceRoute, translucentStage);
        }

        private static void Validate(Material material, ShaderRouting routing, int surfaceRoute, int translucentStage)
        {
            if (surfaceRoute == 0 && !routing.routesDeferred)
                throw new InvalidOperationException($"Material '{material.name}' takes the Deferred route, which shader '{material.shader.name}' does not offer.");
            if (surfaceRoute == 1 && !routing.routesForward)
                throw new InvalidOperationException($"Material '{material.name}' takes the Forward route, which shader '{material.shader.name}' does not offer.");
            string forward = ForwardKeyword(material, routing);
            if (forward != null && surfaceRoute != 1)
                throw new InvalidOperationException($"Material '{material.name}' enables {forward}, which requires the Forward route.");
            if (SubsurfaceEnabled(material, routing) && translucentStage != 0)
                throw new InvalidOperationException($"Material '{material.name}' enables screen-space subsurface scattering, which requires an opaque surface.");
        }

        private static int ReadIndex(Material material, int property, string name, int maximum)
        {
            if (!material.HasProperty(property))
                throw new InvalidOperationException($"Material '{material.name}' shader must declare {name} for Infinity surface routing.");

            float value = material.GetFloat(property);
            if (float.IsNaN(value) || float.IsInfinity(value) || value < 0 || value > maximum || value != Mathf.Floor(value))
                throw new InvalidOperationException($"Material '{material.name}' {name} must be an integer in [0, {maximum}].");
            return (int)value;
        }

        // Explicit material update only. Import and validation must not apply serialized state. A shader that offers one
        // route, or an enabled forward-only keyword, decides the route; the stencil follows the route and scattering.
        public static void ApplyPassState(Material material)
        {
            if (material == null)
                throw new ArgumentNullException(nameof(material));
            // Every value is validated, including the route a forward-only shader or keyword requires, before any write. A
            // material that fails also loses its cached mesh route.
            ShaderRouting routing;
            int route, stage, surfaceRoute;
            bool displaces;
            try
            {
                routing = ResolveRouting(material.shader);
                route = ReadIndex(material, ID_SurfaceRoute, "_SurfaceRoute", 1);
                stage = ReadIndex(material, ID_TranslucentStage, "_TranslucentStage", 3);
                surfaceRoute = !routing.routesDeferred || ForwardKeyword(material, routing) != null ? 1 : !routing.routesForward ? 0 : route;
                Validate(material, routing, surfaceRoute, stage);
                displaces = VertexDisplacement(material, routing) > 0.0f;
            }
            catch (InvalidOperationException)
            {
                ForgetMeshRoute(material);
                throw;
            }
            if (surfaceRoute != route)
                material.SetFloat(ID_SurfaceRoute, surfaceRoute);
            bool opaque = stage == 0;
            bool emissive = EmissionActive(material);
            // Both opaque routes write the GBuffer surface proxy for screen-space, ray-tracing and motion consumers.
            // Only a deferred pixel carries the stencil bit that admits it to deferred shading.
            foreach (string pass in s_RoutedPasses)
            {
                SetPass(material, pass, RouteEnablesPass(surfaceRoute, stage, pass, emissive));
            }
            if (material.HasProperty(ID_StencilRefGBuffer))
            {
                float stencilRef = surfaceRoute == 0 ? k_StencilRefDeferred : SubsurfaceEnabled(material, routing) ? k_StencilRefSubsurface : k_StencilRefForward;
                if (material.GetFloat(ID_StencilRefGBuffer) != stencilRef)
                    material.SetFloat(ID_StencilRefGBuffer, stencilRef);
            }

            string renderType = opaque ? "Opaque" : "Transparent";
            if (material.GetTag("RenderType", false) != renderType)
                material.SetOverrideTag("RenderType", renderType);
            // Vertices that move without a transform change need motion vectors every frame. The material override exists only
            // for that; without displacement the shader's own tag stands (an empty override value removes the override).
            string alwaysRenderMotion = displaces ? "true" : material.shader.FindSubshaderTagValue(0, s_AlwaysRenderMotionVectorsTag).name ?? string.Empty;
            if (material.GetTag(s_AlwaysRenderMotionVectorsTag.name, false) != alwaysRenderMotion)
                material.SetOverrideTag(s_AlwaysRenderMotionVectorsTag.name, displaces ? "true" : "");
            bool halfResolution = (stage == 1 || stage == 3) && material.renderQueue == HalfResolutionQueue;
            if (!opaque && !halfResolution && material.renderQueue != (int)RenderQueue.Transparent)
                material.renderQueue = (int)RenderQueue.Transparent;
            else if (opaque && material.renderQueue >= (int)RenderQueue.Transparent)
                material.renderQueue = (int)RenderQueue.Geometry;
            NotifyRoutingChanged(material);
        }

        // Raised once per effective route, stage, queue, displacement or shader change, when a material's route is first
        // read successfully (a failed read caches nothing, so a component that refused the material waits for it), and
        // when a cached material stops reading (its cache is dropped, so the components that drew it read it again and
        // refuse it). Mesh components invalidate their draw structure.
        internal static event Action<Material> routingChanged;

        // A material that no longer reads drops its cached mesh route instead of keeping the last valid one.
        private static void ForgetMeshRoute(Material material)
        {
            if (s_MeshRoutes.Remove(material))
            {
                routingChanged?.Invoke(material);
            }
        }

        public static void NotifyRoutingChanged(Material material)
        {
            if (material == null)
            {
                throw new ArgumentNullException(nameof(material));
            }
            // A material without a cached route was never read successfully (a failed capture caches nothing): its first
            // capture is itself the change, since a component that refused it waits for this notification to read again.
            if (!s_MeshRoutes.TryGetValue(material, out MeshRoute state))
            {
                s_MeshRoutes.GetValue(material, s_CreateMeshRoute);
                routingChanged?.Invoke(material);
                return;
            }
            int route, stage;
            float displacement;
            try
            {
                Read(material, out route, out stage);
                displacement = VertexDisplacement(material, ResolveRouting(material.shader));
            }
            catch (InvalidOperationException)
            {
                ForgetMeshRoute(material);
                throw;
            }
            int queue = material.renderQueue;
            int emissive = EmissionActive(material) ? 1 : 0;
            Shader shader = material.shader;
            if (state.route == route && state.stage == stage && state.queue == queue && state.emissive == emissive && state.shader == shader
                && state.displacement == displacement)
            {
                return;
            }
            state.route = route;
            state.stage = stage;
            state.queue = queue;
            state.emissive = emissive;
            state.displacement = displacement;
            state.shader = shader;
            routingChanged?.Invoke(material);
        }

        // Deferred opaque emission. A shader with _EmissionColor enables the pass when any rgb channel is above zero.
        // A shader that has the pass and no such property (Shader Graph Lit) stays enabled: a black graph output adds nothing.
        internal static bool EmissionEnables(Material material)
        {
            Read(material, out int route, out int stage);
            return RouteEnablesPass(route, stage, EmissivePassName, EmissionActive(material));
        }

        private static bool EmissionActive(Material material)
        {
            if (material.HasProperty(ID_EmissionColor))
            {
                Color emission = material.GetColor(ID_EmissionColor);
                return emission.r > 0.0f || emission.g > 0.0f || emission.b > 0.0f;
            }
            return material.FindPass(EmissivePassName) >= 0;
        }

        internal static void SetNamedPass(Material material, string name, bool enabled)
        {
            if (material.FindPass(name) >= 0 && material.GetShaderPassEnabled(name) != enabled)
                material.SetShaderPassEnabled(name, enabled);
        }

        private static void SetPass(Material material, string name, bool enabled)
        {
            SetNamedPass(material, name, enabled);
        }
    }
}
