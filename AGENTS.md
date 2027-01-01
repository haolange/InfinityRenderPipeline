# InfinityRP contributor and agent specification

This document is normative for `com.infinity.render-pipeline`. System contracts are normative in [ARCHITECTURE.md](ARCHITECTURE.md) (§16: known limits). [FeatureStatus](Docs~/Project/Status/FeatureStatus.md) records verification, the [Manual](Docs~/Manual/index.md) covers authoring, [History](Docs~/Record/History) is immutable evidence. Each fact lives in exactly one of them.

## 1. Model and principles

A program is facts, their representations (fields, buffers, keys), readers and writers, and clocks (CPU frame, GPU queue, submission). It is correct when every reader sees the right version of each fact when it reads. Its cost is each representation times its evaluation rate times its unit cost, plus maintenance that grows with representations.

Correctness (every path, hot or cold):

- **P1 Single authority.** Each fact has one writer. Every other representation is derived, names its source and version, and is rebuilt or invalidated by that source, never written independently. A silent fallback (default value, dummy resource, `return false`, a dispatch of zero) is a non-owner forging the fact.
- **P2 References carry time.** A reference carries a version or generation and is rejected when stale.
- **P3 原子发布。** 准备完整后一次发布，失败回滚。Frame Debugger 重放可截断命令，只推进物理提交与回收，禁止推进逻辑历史或覆盖反馈输入。
- **P4 最后读者决定寿命。** 按读者时钟完成后才能复用。延长持有须明确新所有者。防御性复制意味着最后读者不明。

Structure:

- **P5 Dependencies point down.** A lower layer defines a generic slot; the upper layer adapts its concepts into it. A lower layer never names an upper concept.
- **P6 Semantics and optimization are separate.** What changes only cost, never results (occlusion, batching, caching, backend choice), stays out of the caller's semantic interface and is owned by the mechanism.

Economy (weighted by rate; cold paths may relax it):

- **P7 Rate matching.** Evaluate a fact at min(change rate, read rate). A reader is a current caller, an in-development consumer with a named owner, or a shared skeleton contract (one module lifecycle for every scene type). Uncalled code is classified by R15, never deleted for that alone.

Knowledge:

- **P8 Evidence strength.** A claim is as strong as the cheapest check that could falsify it. A lower-level check does not close a higher-level claim: static checks do not prove runtime. A silent fallback also destroys the evidence.

On conflict: P1–P4, then P5–P6, then P7, then local readability. P8 decides what may be claimed.

## 2. Design rules

| # | Rule | Test |
|---|---|---|
| R1 | Variation is data. The mechanism offers a slot (key, context, descriptor); callers fill their policy. | Deleting a parameter breaks only one kind of caller: a special-case knob, kept out of the shared API. |
| R2 | Parameters and results are different facts. | One type carries both inputs and result state. |
| R3 | A handle is created next to its consumer; its scope is its lifetime. | A handle crosses more than one parameter hop to reach its consumer. |
| R4 | One verb per lifecycle transition. | One object has Create, Request and Prepare. |
| R5 | Read an engine-owned fact once from its snapshot (`CullingResults`, `VisibleLight`, `TransformAccessArray`, camera setup); downstream reads plain data. | An engine getter inside a hot loop, or live getters mixed with a snapshot. |
| R6 | The container follows its reader: native for Burst or GPU readers, reused managed arrays for managed APIs. | A per-frame conversion between the two. |
| R7 | A property costs what a field costs. A lookup or computation is a method with a verb. | A property that calls `GetComponent`, a dictionary or a computation. |
| R8 | The owner of an invariant raises its failure once, where the invariant is established. Downstream neither rechecks nor substitutes. | One condition checked twice; `?.` or `TryGet` that silently continues. |
| R9 | A replaced path is deleted in the same change that moves its last reader. No commit holds old and new side by side; no shim, transitional overload, `[Obsolete]` or self-registering bridge. | Two paths for one responsibility are reachable. |
| R10 | A pile of special cases means the representation is wrong. Change the representation before adding a patch. | A third flag or branch of the same kind. |
| R11 | Mirror a platform abstraction that is right (renderer lists, BatchRendererGroup); deviate only for a named reason. | A parallel concept beside a platform one. |
| R12 | Diagnostics are observers installed at construction, outside the success path and the measured scope, produced at failure or request rate. | Validation or capture calls in the core loop; a query that writes debug state. |
| R13 | Code duplicated per kind becomes one generic or one core. | Two or more method bodies identical line for line. |
| R14 | Setup-time facts (kernel index, property ID, keyword, sampler, pass index) are resolved once into a table when resources change. | A string lookup in record or execute. |
| R15 | Classify uncalled code before acting: in-development feature, domain query, or mechanism API completeness: keep off hot paths; replaced design remnant, dependency duplicate, or unowned vendored code: delete (R9); write-only/unwired meaningful code: wire it; test-only read: test the real path; diagnostics: R16. | Code deleted only because nothing calls it today. |
| R16 | Diagnostics and validation compile only under UNITY_EDITOR or UNITY_ENABLE_CHECKS; a release build has no branch to them. | A validation, capture or debug symbol reachable in a release build. |
| R17 | Scratch lives as long as its last reader (P4) and avoids the managed heap at evaluation rate. Use the shortest class covering the last reader: none (direct write), `stackalloc`/fixed list, `Allocator.Temp`, `TempJob`, the graph arena, or a persistent owner container cleared by count with named high water. Managed APIs use one caller-owned array (R6). | At evaluation rate: managed `new`, capturing lambda, boxing, string building, `ArrayPool.Shared`, or same-call persistent scratch. |
| R18 | Order is derived. A dependency is a parameter or a declared read; a call means the same whatever ran before it. | A registry where the latest entry wins, a second identical call that changes meaning, or a key whose referent changes with record order. |
| R19 | Format matches physical domain: `[0, 1]` coverage, confidence, occlusion and compressed-luma spread use `UNorm` (`R8`/`R8G8_UNorm`, `±0.5/255` IGN dither before recurrent EMA store); HDR radiance uses `B10G11R11_UFloatPack32`; `16/32-bit Float` is only for motion, unbounded distance, depth or signed radiance moments. Validity comes from `HistoryDepthBuffer` + `HistoryGBufferB`, never per-effect age textures. | An `SFloat` `[0, 1]` weight, mask or variance target, or a per-effect age texture. |

## 3. Conventions

Conventions are uniform choices, not principles; static checks enforce some, review the rest.

| Kind | Convention | Examples |
|---|---|---|
| Namespace | `InfinityTech.<Domain>[.<Sub>][.Editor]` | `InfinityTech.Rendering.MeshPipeline` |
| Enum | `E` prefix | `EPassType` |
| GPU record | Same name in C# and HLSL (a pass cbuffer adds `CBV_`), tagged `// GPU-RECORD: <HlslStruct> <hlsl file>` | `LightRecord` |
| Handle | `Handle` suffix | `TextureHandle` |
| Render-graph type | `RG` prefix | `RGBuilder` |
| Job | `*Job` suffix | `MeshCellCullingJob` |
| Private instance field | `m_` + PascalCase | `m_RGBuilder` |
| Static field | `s_` prefix; IDs, keywords and samplers are `static readonly` | `s_NameID` |
| Shader property IDs | One ID per property name; shared names on a `*ShaderIDs` holder | `PassShaderIDs.SRV_DepthTexture` |
| Shader bindings | `SRV_` / `UAV_` / `CBV_` | `SRV_DepthTexture` |

- A name says what a type holds or does. Borrow no type prefix from another engine. On a collision choose a more descriptive name, never a prefix or number. No generation version or maturity in a name, path or document title. `Version` and `Revision` name a data snapshot.
- A variable keeps its type's head noun and may drop the domain prefix (`MeshCullingContext cullingContext`). A Handle type keeps the suffix (`RGTextureHandle depthTextureHandle`). No abbreviations. Time words are `previous` and `current`.
- Acronyms stay uppercase in type and method names; a camelCase identifier starting with an acronym lowercases it. A verb is not repeated in one name; an ordinal does not stand in for meaning. `Draw` alone is a verb, never a noun prefix.
- Correct a misspelled symbol when a change touches it. A misspelled serialized field is corrected only in an approved migration (§5). Add no divergent spelling or old-name alias.
- A pipeline derives `InfinityRenderPipelineBase` with `PipelineCapabilities` and overrides `RecordFrame` and `RecordCamera`. A pass is an `internal sealed class XxxPass` in `Runtime/Pipeline/Pass/<domain>/` with its `XxxPassData` and optional `XxxPassUtilityData`; its constructor takes setup-time dependencies; it records from `in ViewContext` and handles and never names the pipeline or render context. One primary type per file.
- Follow [Style](Docs~/Project/Style). Inspector edits go to their serialized owner.
- Assemblies are `Unity.RenderPipelines.Infinity.*`. Components use `[ExecuteAlways]`, `AddComponentMenu("InfinityRenderer/...")`. Asset fields are `[SerializeField] private`, names kept (§5).
- Shader names start with `InfinityPipeline/`; the tag is `RenderPipeline=InfinityRenderPipeline`; compute files are `Compute_<Feature>.compute`. Owned LightModes are `RasterXXXPass` (`InfinityPassIDs`), other owned raster passes `Raster*`; Unity `ShadowCaster`, `MotionVectors`, `Meta` and `SRPDefaultUnlit` stay. Pass 用 Raster/Compute/RayTracing（Transfer 用 Copy/Upload）+ PascalCase。Feature 用名词，Stage 用操作名。局部名省父级，身份取完整路径。CPU 按职责分域（§5）。 A surface shader is an `.infinityshader` composition (ARCHITECTURE §8); a feature is a `_FEATURE` local keyword.
- Comments are English. A TODO is `// TODO: <action>`. No large commented-out blocks.

## 4. Work method

从用户目标和现状差距出发。任务须追溯到需求、契约或实证缺陷，关键决策须有代码、文档、日志、测试或明确指令支撑。根因明确的结构调整在范围内，禁止无关重构。每个分支、状态、选项、重试与降级都要有读者（P7）。

前置条件、失败责任与处理者按 R8 划分，本层不能处理就交给契约指定的所有者。临时绕行须标记 `// TODO: <root cause>` 并最终消除。迁移 API 前先确定所有权、顺序和寿命。

在同一轮内完成决策、修改、验证和交付。仅在可能丢数据、破坏序列化或外部契约、不可逆、越权或没有安全默认值时询问。其余说明默认选择、理由、风险与回滚方案并完成。

涉及渲染热路径须用 `infinity_cpu_markers_start` 实测。预热后分别跑相机静止、移动，覆盖单 Game 和 Game 与 Scene View 同开。逐视图核对每个窗口有样本且每次 Render 与 NativeSubmit 的 GC.Alloc 为零。非零须查栈，单列 Editor 自身分配，禁止用平均值取整、漏测视图或关闭功能宣称通过。采样改动复验层级与重放。

用可检出真实错误的代表用例验证机制。实现者自测，独立复核者按批验收，未通过则退回并阻塞依赖批次。无 Editor 时以 `Tools/StaticCheck/` 加独立复核为静态门槛。全仓核查消费方，含 `Editor/Cli`、文档和测试，运行及画面保留 `TODO(UNVERIFIED)`。

A format capability uses one usage mask on every graphics API. No scripting define or `graphicsDeviceType` selects it. An OS this machine cannot run stays open in FeatureStatus, cited from that API's format contract; one OS does not prove another.

Living documents: update `AGENTS.md` and `ARCHITECTURE.md` after changes (truth in, obsolete out, no log, one source per fact; no `DESIGN.md`).

Intermediate data lives only in `<Unity project root>/intermediate/<task-id>/<run-id>/` (git-ignored). Bound captures, check space, stop producers, drain readbacks, and delete that task's files when done (keep failure evidence while diagnosing). Never delete shared `intermediate/`, sources, baked data, `Library`, caches, logs or other tasks' files. State removed paths, reclaimed space and blockers.

Track active work in the conversation task list, not a repo ledger. Branch only when prescribed; unverified work merges after FeatureStatus has runtime evidence. History authorizes no work.

## 5. Repository safety

- Editor load and script reload never migrate, rebuild, delete or save user assets. Preflight never activates source scenes or instantiates prefabs.
- A serialized schema change needs approval, a written intent, a fresh backup, an exact allowed delta, stable GUIDs and local IDs, a byte-identical second save and a separate no-op; prove every non-approved field unchanged. Renaming a serialized field resets user values (`FormerlySerializedAs` is not used): prefer adding a field and list every unavoidable rename in the verification notes. A replaced serialized type is deleted after consumer closure and an explicit Example-project migration. Schema, compilation and image checks are separate gates.
- Player builds and packaging require explicit user authorization.
- Automate only via Unity CLI on an explicit project (`127.0.0.1`, bearer auth). Never print or archive credentials. Commands take explicit arguments, return status and evidence paths and never save assets.
- Never run `unity run`, a batch build or a second Editor against a project an Editor holds; confirm the project and process ID first, and use the authorized task mirror when the source project is occupied. A timeout is not permission to resubmit, release resources or restart.
- Scene views are created, closed, docked and restored on the Editor update pump, never inside their own render or `OnGUI` stack; the render callback may only advance a bounded motion pose. Preserve tab ownership and position (`EditorWindow.position` can undock a view).
- Use graph transfer capture on an explicit active Game camera (or the only one, never by tag) and inspect the real window. Never use `com.unity.pipeline` `screenshot` (replaces `targetTexture`). Long operations expose status and cancel.
- After CLI changes verify `unity command global` against declarations and run `infinity_reload_status`.
- GI 反射 A/B 固定机位和 SSR，核对深度并测共墙两侧。
- After code or shader edits confirm Editor ownership, refresh via Unity CLI or `Tools/RefreshUnityEditor.sh`/`.ps1`, await compile and domain reload, verify the DLL and read only new `Application.consoleLogPath` entries. Fix the first owner, order, lifetime or shader-contract defect. Capture with `Tools/CaptureUnityWindow.sh`/`.ps1` and inspect clears, depth, attachments, pass order and present. Repeat until the frame is correct and InfinityRP logs no longer flood. Logs alone leave images `TODO(UNVERIFIED)`.
