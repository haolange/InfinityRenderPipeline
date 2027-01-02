# Infinity Rendering Debugger

## 查看某台相机

- Scene 视口在工具栏的 **Infinity Debug Views** Overlay 打开视图选择。隐藏后可从 Overlays 菜单重新显示。Unity 的 Shaded、Wireframe 等原生模式仍归 Scene View 管理。
- 从 **Window > Analysis > Infinity Rendering Debugger** 选择 Game 相机或 Scene View。两处使用同一选择器。切换目标不会把上一台相机的模式复制过来。选 Lit 回到正常画面。
- 在 Material、Lighting、Shadows、Global Illumination、Screen Space、Temporal & Output 间切换，或直接搜索。灰色项的说明来自该相机最近一次应请求录制的图。首次打开要等目标渲染一帧。功能关闭、当前视角没有相应数据或后端不支持时，检查说明中的条件。选中后输入消失会恢复正常显示并报告原因。
- Stable 让材质、灯光、阴影等空间视图使用无抖动投影。查看运动、TAA、色调映射前亮度和屏幕空间信号时保留真实采样。TAA Confidence 显示 Native 后端最终采用的历史权重。SSR 的额外中间结果只在需要时生成。

## 定位渲染问题

先看 Frame Settings 的有效值与来源，再看 Frame Features 的实际生产情况。Volume 开关、可见灯光和后端能力都会影响是否产出。Configuration 显示目标格式、重建后端和分辨率。Lighting 可核对阴影图集占用、灯光和反射探针统计。Mesh 后端覆盖和 Timings 属于整条管线，计时汇总可能包含多台相机。

Render Graph 跳转到目标所在的[图](editor.md#render-graph-viewer)。Volume 跳转至 Unity Rendering Debugger。调试选择不写入资产，不应用于 Preview 或 Reflection 相机。Release Player 不包含视图和抓帧实现。
