# Global Settings

`InfinityRenderPipelineGlobalSettings` is the project-wide owner for:

- Runtime compute shaders (`InfinityRenderPipelineRuntimeShaders`, one compute shader per feature)
- Runtime textures (blue-noise tiles for screen-space tracing)
- Runtime materials (blit, the default `InfinityPipeline/Surface` and `InfinityPipeline/Unlit` shaders)
- Default Volume profile

`[ResourcePath]` names the package path of each resource, and Unity fills the fields of a newly registered asset. The Global Settings fix of the Render Pipeline Wizard adds missing shader containers and reloads empty fields; it does not save the asset. A missing required resource throws at pipeline construction. The RP Asset never references runtime shaders; its only shader/material fields are optional overrides for the materials Unity assigns to objects created from the GameObject menu.

`InfinityRenderPipelineRayTracingShaders` holds the compute and ray tracing subassets of the RTAO shader, and `InfinityRayTracingEnvironment` uses the one its active Unified Ray Tracing backend needs. The Editor loads the shader by package path when that container is missing. A Player build keeps the container only when an active pipeline asset enables ray tracing; loading it in a Player is unverified.
