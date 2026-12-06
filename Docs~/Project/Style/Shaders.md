# Shaders

Shader files use the same sections as Page. Leave one blank line before a section. The first line is a short label comment. Write one statement on a line. The branch of an `if`, an `else`, and a `switch` each occupies its own line.

Do not use a C# `#region` in a shader. The shader compiler does not remove it before compilation.

`Shader "InfinityPipeline/..."` is the shader name. A file move does not change that name. An `#include` uses the file path after the move. A `GPU-RECORD` comment uses that same file path.

A multi-line macro invocation or a signature that cannot fit one line without breaking the language stays broken after a parameter. That break is still one statement. Do not reorder declarations or change a kernel's thread count for layout.

```hlsl
// Reconstruct

float2 uv = (id.xy + 0.5) * texelSize;
float depth = DepthTexture.Load(int3(id.xy, 0)).r;

if (depth == 0.0)
{
    return;
}
```

## Composition files

`.infinityshader` and `.infinityshaderlib` files follow the same layout: a first-line comment that says what the file
holds, `import` statements next, then one declaration per block with a blank line between blocks. Write one statement on
a line; a list that cannot fit one line breaks after a comma and indents four spaces. Comments are `//`.

A shader block lists, in this order: `category`, `geometry`, `surface`, `shading`, `feature`, `passes`, `meshinstancing`,
`instancing`, `tag`, `dependency`, `inspector`, `parameters`, `preset`. A pass block lists `name`, `lightmode`, `kind`,
`state`, `stencil`, `pragmas`, `define`, `stages`, `requires`, `tag`, `vertex`, `fragment`, then its `include` lines in
the order the program needs them.

Declaration names are PascalCase (`Standard`, `GBuffer`, `NormalMap`). Material properties are `_PascalCase`; a feature
keyword is `_UPPER_SNAKE` and a material local keyword. Group and display names are title case. A component HLSL file
declares no material property; the compiler declares them.
