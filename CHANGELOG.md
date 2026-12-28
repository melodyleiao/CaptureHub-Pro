# Changelog

## v2.1.0 — 2026-12-28

### 新增
- **框选截图**：全屏冻结画面覆盖层，拖动选区（遮罩高亮、实时显示像素尺寸），松开保存该区域 PNG；右键 / Esc 取消。
- **框选录屏**：同一覆盖层选区，基于 ScreenRecorderLib `SourceRect` / `OutputSize` 原生裁剪编码；跨屏 / 越界 / 过小选区给出明确错误。
- 全局快捷键 `L+A`（两键组合，低级键盘钩子只观察不拦截）；空闲时框选录屏，录制中结束保存。
- `HotkeyGesture.Prefix` 两键组合模型；`ChordGestureTracker`；`DisplayTopology` 显示器枚举；`ScreenRegionService`。

### 改进
- 设置版本号 `SettingsVersion`：旧配置中录屏键若仍为旧默认 `F12` 自动升级为 `L+A`，用户自定义键保留。
- 主界面重排：截图卡（立即截图 / 框选截图），录屏卡（开始录制 / 框选录屏 / 暂停 / 重置），状态与文案同步 L+A。
- 新增单文件 WinForms 安装程序（`installer/src/Setup`），内嵌完整载荷与 .NET 10 运行时，支持桌面/开始菜单快捷方式与 HKCU 卸载项。

### 测试
- 逻辑测试 43 → 73 项；新增真实键盘钩子 E2E、真实鼠标拖拽框选截图 + 区域录屏 E2E。

## v2.0.0 — 2026-12-28

基于 `CaptureHub V1.0` 反编译源码的兼容重构增强版。

- 录制画质可配：15/30/60 FPS、2–80 Mbps（预设 4–40）；系统声音、麦克风独立开关，可静音；光标可选；硬件编码可关。
- 磁盘保护：启动门槛 + 录制中每 200 ms 巡检，低于保留空间自动安全收尾并提示；`GetDiskFreeSpaceExW` 支持非根目录。
- 未完成录像：失败/异常遗留暂存自动归档 `Videos\Incomplete\Recording_incomplete_*.mp4`；启动时清扫遗留。
- 配置：JSON 可读枚举、完整校验、`.bak` 备份、损坏自愈、V1 旧配置直接迁移、保存串行化。
- 截图：主显示器 / 光标所在显示器 / 全部显示器合并；光标可选；WGC 多显示器枚举与 D3D FeatureLevel 回退。
- 独立单实例互斥量 `Local\CaptureHubPro.SingleInstance.v2`；`DispatcherUnhandledException` 可读提示。
- 界面重写：浅色 Fluent 风格、自定义标题栏、四个设置标签页。
- 保留 V1 的 PNG 三重校验写盘、MP4 结构校验、超时收尾、目录防呆等工程标准。

## v1.0.0 — 原始样本

用户提供的 `CaptureHub V1.0`（.NET 10 WPF + ScreenRecorderLib + Vortice/WGC）仅作为逆向分析对象，原样本不改动；反编译结论见 `docs/01-逆向分析报告.md`。
