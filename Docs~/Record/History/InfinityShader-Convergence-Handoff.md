# Infinity Shader 收敛与升级：需求、Plan、交付、验证与本地收敛交接

日期：2026-12-06　分支：`claude/zealous-einstein-381d52`（基线 `5d156aa`，交付头 `f33c2e2`）
环境：云端容器，**没有 Unity Editor，也没有可运行的 shader 编译器**。下文凡是“运行时 / 画面 / 编译”结论，均为 `TODO(UNVERIFIED)`，以本地 Unity 6000.6 结果为准。

本文是本次工作的不可变记录（AGENTS.md：History 是证据，不授权新工作）。当前事实以 `AGENTS.md`、`ARCHITECTURE.md`、`Docs~/Manual`、`Docs~/Project/Status/FeatureStatus.md` 为准；本文与它们冲突时，以它们为准。

---

## 0. 一句话结论

材质体系从“手写 Lit/Skin 两个 shader”升级为 **Infinity Shader**：一份声明式的组合文件（`.infinityshader`），由离线可测的编译器在导入时生成全部 Pass 的 ShaderLab；着色库按层重写；在此之上交付 Surface（9 个 Preset）、LayeredSurface、Hair、Unlit、Terrain×4，并完成 Raster Reflection Volume 收敛、Clustered Decal 贴图化、Wind + Foliage。容器内静态门禁全部通过；**Unity 内编译、测试、画面均未验证**，需要本地按第 7 节走一遍，有问题按第 8 节“最小范围收敛”。

---

## 1. 需求（为什么做）

### 1.1 起点问题（在 `5d156aa` 上实测）
1. **公共层被具体材质污染**：公共 `MicrofaceContext` 混入 Skin 字段；共享 Light Loop 通过 `INFINITY_SKIN_SPECULAR` 感知具体材质；Lambert·NoL 写死，wrap / 透射等背光无法表达。
2. **同一件事维护多份**：Lit（1125 行、12 Pass）、Skin、Shader Graph 三处重复写 Surface / Indirect / Varyings / Pass Entry；材质参数在 Properties、CBUFFER、GUI、SG 四处各一份。
3. **高级材质数学无人调用**：Clear Coat、Cloth、Silk、Hair 代码是孤儿，且带 `saturate`，破坏 HDR 能量。
4. **两个既有需求未完成**：Raster Reflection 没有 Parallax 与按 roughness 预滤波；Clustered Decal 只有常量参数，没有贴图。

### 1.2 用户的明确约束
- 按 Plan 建 Task 并逐项追踪验证。
- 改动涉及 `AGENTS.md` / `ARCHITECTURE.md` / docs 时同步更新，并遵守它们的规则。
- 遵循本库架构理念与代码习惯；**不留 legacy / deprecated / 兼容层**，发现历史残留一并清洗。
- 产品级标准，不分期。
- 回复用中文，专业名词用英文（已记入 memory）。

### 1.3 锁定的决定（用户确认过，不要回退）
| 项 | 决定 |
|---|---|
| Surface 形态 | Lit + Skin 合并为 `InfinityPipeline/Surface`（沿用 Lit GUID），路由由 Feature 推导；另有 `LayeredSurface`、`Hair`、`Unlit`、`InfinityPipeline/Decal`、`InfinityPipeline/RasterReflection` |
| 交付方式 | ScriptedImporter 内存生成（`ShaderUtil.CreateShaderAsset`）；Lit、Unlit、Terrain 改为 `.infinityshader` 并**保留 GUID** |
| 材质属性 | 规范化改名（`_BaseMap`、`_NormalMap`、`_MaskMap`、`_OcclusionMap`、`_EmissionMap`、`_Metallic`、`_AlphaCutoff`），**不留别名** |
| Wind | Unity WindZone + `InfinityAdditionalWindZoneData` |
| Terrain | 迁到编译器，并补 Depth Prepass |
| 已批准的 Schema 变更 | Raster Volume 新增 Source/Influence/Projection 字段、`blendDistance` 改米制、Atlas 统一 GGX 预滤波；Decal 删除 `clustered*` 字段、外观改由 Decal 材质提供；Pipeline 设置新增 `decalTextureResolution`、`decalTextureSlots` |
| 受光半透明 | 与 Forward 共用 Shading Model，预乘输出，Coverage 与 Transmission 分开 |
| 迁移 | 只能用 `Tools/AssetUpgrade~/` 两阶段脚本；Editor 加载与脚本重载**永不**自动迁移或保存用户资产（AGENTS §5） |

---

## 2. 目标架构（依赖只向下，P5）

```
Authoring    .infinityshader / .infinityshaderlib · Shader Graph 适配器 · Schema 驱动 Inspector
Composition  Editor C#（engine-free）：Parse → Resolve → Validate → Specialize(per pass) → Generate → ShaderUtil
Pass         Shaders/Library/Pass/*：GBuffer/Forward/Translucent/Depth/Shadow/Motion/Emissive/Meta 共享入口
Integration  Lighting/LightIntegration（光源循环 + 可见性）· EnvironmentQuery / ScreenSpaceLighting
Shading      Shading Model（Surface / Fiber）：每个 program 只 include 一个模型，固定函数名编译期绑定
Material     SurfaceData + SurfaceBlend（Decal / Layer / Terrain 共用）
Geometry     MeshGeometry（MDP 程序化实例、蒙皮上一帧位置、precise）/ TerrainGeometry / WindDeformation
Foundation   BSDF/*（无 saturate）· Emitter 原语 · DFG / Pre-integrated Skin LUT（ShadingLookup）
```

关键契约（详细见 ARCHITECTURE §8、§9、§11、§12）：
- **Feature 状态唯一权威 = 材质 local keyword**；Preset 不存储，Inspector 从 keyword 推导。贴图 keyword 由 `MaterialKeywordUtility.ApplyTextureKeywords` 按 shader 标签 `InfinityTextureKeywords` 设置。
- **路由**：编译器 / SG Target 生成 subshader 标签 `InfinityRoutes`、`InfinityForwardKeywords`、`InfinitySubsurfaceKeyword`、`InfinityTextureKeywords`、`InfinityVertexDisplacement`；`MaterialRouteUtility.Read` 只校验不写，`ApplyPassState` 是唯一写入者（route、pass enable、`_StencilRefGBuffer`、`AlwaysRenderMotionVectors` 覆盖标签、queue）。
- **环境 BRDF 单一权威**：运行时 DFG LUT（`R16G16B16A16_UNorm`），`EnvBRDFApprox` 已删除。
- **组件 HLSL 不声明材质参数**；唯一例外是引擎提供的绑定（Terrain 的 `_Terrain` cbuffer 等）。

---

## 3. Plan 与批次（W0–W14 → 提交批次 A–F）

| 批次 | 工作流 | 内容 | 主要 commit |
|---|---|---|---|
| A | W0、W4 | 容器工具链（dotnet 8）；engine-free 组合编译器核心 + NUnit harness + 快照 | `0243e42` |
| B | W1–W3、W5、W6、W10、W11、W12(B)、W13(B)、W14 | BSDF 拆分与 DFG LUT；LightIntegration/Environment；SurfaceData/SurfaceBlend；导入器 / Schema / Inspector / 通知器；材质库（Surface 9 Preset、Layered、Hair、Unlit、Terrain×4）；管线路由集成；Shader Graph 收敛到共享 Pass；遗留清理；升级脚本 B 部分；静态检查新规则 | `d3de617`、`4e400a3`（评审修复）、`b92f6ba` |
| C | W8、W12(C) | Raster Reflection Volume 与 Reflection Probe 收敛 | `e36f6a2`、`d4ef239` |
| D | W9、W12(D) | Decal 统一外观 + Clustered Decal 贴图数组 | `4cc4b18`、`b019e29`、`f311311` |
| E | W7 | WindZone 风场 + Surface `_WIND` Feature + Foliage Preset | `70c3eac`、`21aa901`、`31bd082` |
| F | 收尾 | 全仓闭合复核、测试编译修复、test-only API 清理 | `a4e4fc0`、`f33c2e2` |

每个批次完成后都派了**独立 reviewer**（只给代码不给结论），发现的问题在下一个 commit 修复，并对修复再复核一次（第 6 节）。

---

## 4. 交付内容（按领域，说明“是什么、在哪、怎么工作”）

### 4.1 组合编译器与导入（Infinity Shader 核心）
- **编译器核心**：`Editor/ShaderComposition/Core/*`（程序集 `Unity.RenderPipelines.Infinity.ShaderComposition`，`noEngineReferences`）。Lexer → Parser → Resolver → `MaterialLayout`（`UnityPerMaterial` 按 16 B 打包，所有 Pass 字节一致）→ `PassSpecializer` → `ShaderLabWriter`。`Version` 常量随生成结果变化而升级（当前 3）。
- **语言**：`.infinityshaderlib` 声明 `geometry / surface / shading / feature / passset / pass`；`.infinityshader` 组合它们并声明 Preset、tag、`dependency`。`requires X when K` 逐项绑定；Feature 可声明 `displacement _Bound`（生成 `InfinityVertexDisplacement` 标签）。规范见 `Docs~/Manual/shader-authoring.md`。
- **导入**：`Editor/ShaderComposition/InfinityShaderImporter.cs`（`ShaderUtil.CreateShaderAsset`，主对象 `MainAsset`，预测 local ID `-6465566751694194690`，出错时报文件:行并生成显式报错的占位 shader）、`InfinityShaderLibraryImporter.cs`、`InfinityMaterialSchemaAsset.cs`、`ShaderCompositionMenus.cs`（View Generated Shader、写快照）。
- **离线 harness**：`Tools/ShaderComposition~/`。`dotnet run --project Tools/ShaderComposition~/Harness -- test|snapshot|check`。快照在 `Tests/Editor/ShaderComposition/Snapshots~/`，头部记录输入文件与编译器源码 sha256。

### 4.2 材质库（`Shaders/Surface/`、`Shaders/Composition/`）
- `Surface.infinityshader`（Lit GUID）：Base / Coverage / 贴图 keyword（`_NORMALMAP` `_MASKMAP` `_OCCLUSIONMAP` `_EMISSIONMAP`）；Feature：`_ANISOTROPY` `_COATING` `_SHEEN` `_SUBSURFACE_SCREENSPACE|_SUBSURFACE_PREINTEGRATED` `_TRANSMISSION` `_MULTILOBE` `_IRIDESCENCE` `_WIND`；Preset：Standard、Skin、Skin Pre-integrated、Cloth、Silk、Brushed Metal、Coated、Foliage、Glass。
- `LayeredSurface`（2–4 层，顶点色或 Mask 混合，可选 Height Blend、Coating）、`Hair`（Fiber 模型，只走 Forward）、`Unlit`（Unlit GUID）、`TerrainLit / Add / Base / BasemapGen`（Terrain GUID；新增 RasterDepthPass，GBuffer `ZTest Equal`）。
- Inspector：`InfinityMaterialGUI`（Schema 驱动）取代 `InfinityLitGUI` / `InfinitySkinGUI`；`InfinityTerrainLitGUI`。

### 4.3 着色库（`Shaders/Library/`）
`BSDF/*`、`Shading/*`（`SurfaceShading`、`FiberShading`、`ShadingLookup`、`DiffusionProfile`）、`Lighting/*`（`LightIntegration`、`LightLoop`、`BakedLighting`、`EnvironmentQuery`、`ScreenSpaceLighting`、`ReflectionProjection`）、`Material/*`、`Geometry/*`、`Pass/*`。运行时 LUT 拥有者：`Runtime/Pipeline/Context/ShadingLookupTables.cs` + `Compute_ShadingLookup.compute`。

### 4.4 管线集成
- `Runtime/Material/MaterialRouteUtility.cs`：路由解析与缓存、`ApplyPassState`、`NotifyRoutingChanged` / `routingChanged`（规则见第 4.7 节最后一条）。
- `SurfaceLightingInputs`（`Runtime/Pipeline/Pass/Lighting/`）按消费者（Deferred / Forward / Translucent）设置 `INFINITY_AO/SSGI/SSR/CONTACT_SUN/CONTACT_MASK/RASTER_REFLECTION/ANALYTIC_SHADOW`。
- 受光半透明 T0–T2：预乘 `Blend One OneMinusSrcAlpha`，请求 Lightmap / Probe / ShadowMask 等每物体数据。
- Shader Graph：SG include 改为适配器，调用共享 Pass 与 Surface 模型；Lit graph 带 `InfinityMeshInstancing`。

### 4.5 Raster Reflection Volume（批次 C）
`InfinityRasterReflectionVolume` 新字段：`cubemap`、`intensity`、`shape`（Box / 内切 Sphere）、米制 `blendDistance`、`projectionProxy` 与尺寸、自定义捕获原点。立方体经 GGX 预滤波进 Probe Atlas 的**固定槽位**（启用期间 pin，不被 LRU 淘汰）；`InfinityPipeline/RasterReflection` 按表面 roughness 采样，投影与 Probe 共用 `ReflectionProjection.hlsl`。`ProbeModule` 是 renderer MPB 的唯一写者；槽位每台相机都 Acquire（失败相机不影响下一台）。

### 4.6 Decal 与 Clustered Decal 贴图（批次 D）
- `InfinityPipeline/Decal`（原 InfinityDecal，同 GUID）：Base Map + Color、投影坐标系下的 Normal Map、Mask Map（R 金属、G AO、B 材质不透明度、A 粗糙度）、Affect Base Color / Normal / Material；三条路径（DBuffer、GBuffer、Clustered）外观由 `DecalLook.hlsl` 统一。GBuffer 目标的 Replace Normal 只 clip-replace 被 Affect 选中的通道（`_DecalReplaceMaskA/B` → `ColorMask`，由 `DecalTargetUtility.ApplyPassState` 写入）。
- Clustered：`DecalComponent` 删除 `clustered*` 字段，读取 renderer 的 Decal 材质（非 Decal 材质直接报错）。贴图进 `DecalTextureArray` 三个持久 `Texture2DArray`（BaseColor `R8G8B8A8_SRGB`、Normal `R8G8_UNorm`、Mask `R8G8B8A8_UNorm`），尺寸由资产 `decalTextureResolution` / `decalTextureSlots` 决定；用 raster pass 逐 mip / slice 拷贝（sRGB 不能 compute 写）；以纹理身份 + `updateCount` + `TextureSourceState`（重导入）为版本；某通道有贴图才分配完整数组。`DecalRecord` 144 B。
- 共享 Atlas 核心（`Runtime/GPUResource/`）：`AtlasContent`（区域内容事务）、`AtlasContentTable`、`TextureSourceState`、`AtlasUploadQueue<TKey,TUpload>`（`MarkRecordedProduced`、`CameraFailed`）。Probe Atlas、Cookie Atlas、Decal 数组三者共用；源纹理在拷贝前被销毁则不算生产。
- RenderGraph：颜色附件可绑定单个 mip / slice，此类 pass 不进 native render pass group，viewport 跟随所绑 mip。

### 4.7 Wind + Foliage（批次 E）
- `InfinityAdditionalWindZoneData`（挂在 WindZone 上，Editor 自动添加）+ `WindModule`（场景级，每帧一次：最强 Directional + 最多 4 个 Spherical，确定性排序，与相机无关；保留上一帧风给 motion vector）。`WindUniform`（368 B）每个 render call 在相机之前上传一次。
- `Geometry/WindDeformation.hlsl`：主干绕 pivot 保长弯曲，顶点色 R/G/B 控制分支 / 相位 / 叶片，`precise`，clamp 到 `_WindMaxDisplacement`；上一帧位置用上一帧风与变换，并保持齐次坐标（无上一帧变换时输出 reject marker）。
- 包围盒：`MeshEntityBounds`（局部包围盒 + **世界空间 margin**），创建、静态姿态、动态姿态 Job 一律“变换后外扩”，任意缩放成立；位移上限变化**原地更新**实体。
- 校验：负数或非有限位移上限在 `MaterialRouteUtility` 抛出；缓存的路由被丢弃并通知组件，组件拒绝绘制，修正后自动恢复。Render Pipeline Wizard 列出无效风材质、注册缺失的风区、清除 wind 物体的 Batching Static。
- `package.json` 声明内置 Wind、Terrain、Physics 模块。

### 4.8 迁移工具 `Tools/AssetUpgrade~/`
两阶段一次性脚本（复制到工程 `Assets/Editor/` 使用，用完删除），详见其 `README.md`：
- **Phase 1 Capture（旧包）**：只读，记录材质 shader / 属性 / keyword、已打开场景与 Prefab 中 Volume 与 Clustered Decal 的旧值、默认资源引用 → `intermediate/infinity-asset-upgrade/<run>/manifest.json`。有未打开的相关场景（含相关 Prefab 实例）时拒绝执行。
- **Phase 2 Apply（新包）**：改写 shader 引用与属性名、Skin → Surface Skin Preset、`blendDistance` 换算为米、Clustered 外观生成材质到 `Assets/InfinityAssetUpgrade/`、调用 `ApplyTextureKeywords` / `ApplyPassState`；第二次 Apply 必须 `changedAssets == 0`。

### 4.9 静态检查与测试
- `Tools/StaticCheck/static_check.py` 新增 / 调整：`compositionsnapshot`（快照新鲜度与编译器 Version）、`sgparity`、`keywordguard`，`stencilmask` / `lightmode` / `lodither` 覆盖快照与库文件；GPU record 布局表 `Tests/Editor/GpuRecordLayout.generated.cs` 随记录更新。
- 新增 / 更新 EditMode 测试：编译器核心（容器内 NUnit 可跑）、`InfinityShaderImportTests`、`MaterialRouteTests`、`ShadingLookupGpuTests`、`SurfaceEnergyGpuTests`、`RasterReflectionVolumeTests`、`ReflectionProbeTransactionTests`、`DecalTextureArrayTests`、`DecalTextureCopyGpuTests`、`ReflectionAndDecalTests`、`WindTests`、`MeshWorldTests`（margin）、`MeshComponentRegistrationTests`（位移原地更新）等。

### 4.10 清理（R15 分类后删除）
`InfinityLit/Skin/Unlit.shader`、`TerrainLit*.shader`、旧 BSDF / ShadingModel / SurfaceLighting、离线 LUT 烘焙器及产物、`InfinityLitGUI` / `InfinitySkinGUI` / `MaterialRouteStateCommand`、无人维护的 `BCCompress` / `ETCCompress`、Atlas 上只被测试调用的接口等。

### 4.11 文档
`AGENTS.md`（约定，保持在大小上限内）、`ARCHITECTURE.md`（§2、§8 重写、§9、§11、§12、§15、§16 限制）、Manual（新增 `shader-authoring.md`、`wind.md`，重写 `materials.md`，更新 `decals.md`、`reflection-probes.md`、`shader-graph.md`、`editor.md` 等）、`FeatureStatus.md`、`CHANGELOG.md`、`README.md`。

---

## 5. 主要设计取舍（本地 agent 不要推翻）

1. **生成而不是手写 ShaderLab**：参数、CBUFFER、GUI 只有一个来源（组合文件），R13 / P1。
2. **快照入库**：容器没有 Unity 也能审生成结果；改 `.infinityshaderlib` / 编译器后必须重写快照，否则 `compositionsnapshot` 失败。
3. **材质 keyword 是 Feature 唯一权威**，`ValidateMaterial` 不写任何状态。
4. **路由失败即拒绝**：缺标签、非法路由、非法位移上限都抛异常，不做默认值回退（R8）。
5. **Atlas 内容事务**：pass 进队列才算 produced，帧提交才 valid；失败相机归还预约。
6. **风是场景状态**：与相机无关，保证共享阴影一致；包围盒 margin 在世界空间。
7. **迁移只走 `Tools/AssetUpgrade~`**，不在 Editor 加载时自动改资产。

---

## 6. 评审与修复历程（摘要）

| 批次 | 评审发现（代表性） | 修复 commit |
|---|---|---|
| B | 着色库、SG Target、路由、升级工具的若干问题 | `4e400a3`、`b92f6ba` |
| C | 每相机 Acquire、Auto 形状、Cube 校验、升级加固 | `d4ef239` |
| D | mip 拷贝 viewport 错、Replace Normal 覆盖未选通道、normal scale、重导入不重拷、数组未懒分配、三份重复的事务代码、升级未拒绝 Prefab 实例 | `b019e29`、`f311311` |
| E | 运动矢量 reject marker 丢失（影响所有 Mesh）、`TWO_PI` 未声明、包围盒随创建缩放失效、改位移重建实体、位移上限未校验、风记录按相机重复上传 | `21aa901`、`31bd082` |
| F | 两处测试编译错误、Wizard 检查对象错误、无效材质拒绝依赖历史、test-only API | `a4e4fc0`、`f33c2e2` |

最后一次编译级复核（针对 `a4e4fc0`）：未发现编译错误与失败断言；唯一 R9 残留已在 `f33c2e2` 删除。

---

## 7. 验证

### 7.1 已在容器内完成（静态门禁，P8：不能证明运行时）
| 检查 | 结果 |
|---|---|
| `TMPDIR=<scratch> python3 -B Tools/StaticCheck/static_check.py` | 0 error、0 warning |
| `python3 -B Tools/StaticCheck/test_static_check.py` | 60/60 |
| `dotnet run --project Tools/ShaderComposition~/Harness -- test` | 21/21 |
| `dotnet run --project Tools/ShaderComposition~/Harness -- check` | 所有快照与源码一致 |
| 缺失 `using` 的启发式扫描 | 无真实问题 |
| 独立 reviewer 人工编译级审阅 | 无编译错误（但这不等于编译通过） |

### 7.2 本地必须完成（`TODO(UNVERIFIED)`，按顺序；对应 FeatureStatus 第 1–9 条）
1. **刷新与编译**：确认 Editor 归属与项目路径（AGENTS §5），用 Unity CLI 或 `Tools/RefreshUnityEditor.sh/.ps1` 刷新，等待编译与 domain reload；只读新窗口的 `Application.consoleLogPath`。期望：0 C# 错误，每个 `.infinityshader` 的 `ShaderUtil` 消息为 0，主对象 local ID 为 `-6465566751694194690`，`InfinityShaderImportTests` 通过。
2. **冷导入**：删除 `Library` 后重开，组合文件、库文件、Terrain 依赖首次导入无错误。
3. **资产升级**：`python3 Tools/AssetBaseline.py capture ...` 备份 → 旧包 Phase 1 Capture → 新包 Phase 2 Apply → 再 Apply 一次（`changedAssets` 0）→ baseline compare（delta 只含报告中的资产；主对象 local ID 变化是已批准 delta）。
4. **EditMode**：先跑第 4.9 节列出的测试类，再跑完整 Infinity 套件。
5. **画面**（用 `Tools/CaptureUnityWindow.sh/.ps1` 与 graph transfer capture，指定 Game 相机）：Surface 全部 Preset、LayeredSurface、Hair、Terrain（prepass + DBuffer decal）、受光半透明 T0/T1/T2、SG Lit 经 MeshComponent、Skin / Hair 经 MeshComponent；确认引擎是否自行设置 Terrain `_NORMALMAP` / `_MASKMAP`。
6. **DXC**：`shader_check.py`、`shadergraph_check.py` 对快照、全部 Pass 与 compute（D3D12 / Vulkan / Metal 各自未验证）。
7. **Raster Reflection Volume**：Box / Sphere、米制 blend、Box 投影代理；Probe 增减时槽位不丢；禁用后反射消失；升级换算正确。
8. **Decal**：同一材质在 DBuffer、GBuffer + Replace Normal、Clustered 三路外观一致；逐个关闭 Affect；运行时换图重拷；超出 Map Slots 警告一次并跳过；Frame Debugger 中拷贝 pass 绑定单 mip / slice；拷贝图像方向（各 API 未验证）。
9. **Wind**：`WindTests`；Foliage 在 MeshComponent 与 MeshRenderer 上、Directional + Spherical 风区下：保长弯曲、顶点色摇摆、prepass 与 GBuffer 无 `ZTest Equal` 空洞、阴影与 TAA 无拖影、屏幕与阴影边缘不被错误剔除（缩小后也是）、拖动 Max Displacement 无闪烁、新生成物体首帧无拖影、无顶点色网格的表现、MeshRenderer 是否按 `AlwaysRenderMotionVectors` 覆盖标签每帧画 motion vector、Wizard 风相关检查。

验证结果写回 `Docs~/Project/Status/FeatureStatus.md` 对应条目（运行过的写证据路径，没运行的保持 `TODO(UNVERIFIED)`）。

---

## 8. 本地 agent 的收敛规则（出问题时怎么改）

### 8.1 原则
- **最小范围**：只修第一个真实缺陷的拥有者（owner），一次一个；不做无关重构，不推翻第 1.3 / 5 节的决定。
- **按 AGENTS.md 顺序判断**：P1–P4（权威、版本、原子发布、生命周期）→ P5–P6 → P7；修复必须满足 R8（拥有者抛错，下游不回退）、R9（不留新旧并存）、R15、R16、R17。
- **先定位再改**：AGENTS §5 的刷新 → 读新日志 → 修第一个 owner / 顺序 / 生命周期 / shader 契约缺陷 → 截图 → 重复，直到日志无 InfinityRP 洪水且画面正确。
- 同步更新 `ARCHITECTURE.md` / Manual / FeatureStatus / CHANGELOG（事实入、过时出、单一来源）。
- 改了 `.infinityshaderlib`、`.infinityshader` 或编译器：重写快照（`-- snapshot`），编译器生成结果变化则升 `Version`，再跑 `-- check` 与 `static_check`。
- Schema 变更、player build、删除用户资产仍需用户批准（AGENTS §5）。

### 8.2 最可能出问题的地方（按概率，附 owner 文件）
| 现象 | 优先查 | 说明 |
|---|---|---|
| C# 编译错误 | 报错文件本身 | 容器无编译器，只做过人工审阅；最新改动集中在 `Tests/Editor/*Atlas*Tests.cs`、`MaterialRouteUtility.cs`、`MeshWorld*.cs`、`MeshComponent*.cs`、`InfinityWizardChecks.cs` |
| `.infinityshader` 导入失败或占位 shader | `InfinityShaderImporter.cs`、生成源码（菜单 View Generated Shader） | `ShaderUtil.CreateShaderAsset` 行为、依赖声明、主对象 ID |
| 生成 shader 编译错误 | 对应 `Shaders/Library/**` 或 `.infinityshaderlib` | 快照可对照；修 HLSL 或组合声明，不要改生成文本 |
| Terrain 缺 normal / mask | `InfinityTerrainLitGUI`、`TerrainGeometry.hlsl` | 引擎是否设置这些 keyword 未验证 |
| SG 材质异常 | `Editor/ShaderGraph/*`、`Includes/*` | 适配器映射到 `SurfaceData` |
| Clustered decal 贴图上下颠倒 / 偏移 | `Shaders/Utility/DecalTextureCopy.shader`、`DBufferPass.cs` | 各 API 拷贝方向未验证 |
| Replace Normal 通道不对 | `DecalTarget.cs`（mask 计算）、`Decal.shader`（`ColorMask [prop]`） | |
| 风物体被剔除或拖影 | `MeshEntityBounds.cs`、`MeshComponent.cs` Sync、`MeshGeometry.hlsl` 上一帧位置 | |
| MeshRenderer 风无 motion | `MaterialRouteUtility.ApplyPassState`（`AlwaysRenderMotionVectors`） | Unity 是否认这个覆盖标签未验证；不行就在 §16 记录限制，不要绕过 |
| 升级脚本改动不幂等 | `Tools/AssetUpgrade~/InfinityAssetUpgrade.cs` | 第二次 Apply 必须 0 改动 |

### 8.3 禁止事项
- 不要恢复旧 shader、旧属性名别名、`clustered*` 字段或任何兼容层。
- 不要在 Editor 加载或 `ValidateMaterial` 中写资产。
- 不要用默认值 / 空纹理 / `return` 掩盖缺失的生产者或非法输入。
- 不要为了让测试变绿而跳过、删除或弱化测试断言；测试走真实路径（R15）。
