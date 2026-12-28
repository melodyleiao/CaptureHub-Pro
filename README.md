# CaptureHub Pro 2.1

Windows 本地截图与录屏工具（V1.0 样本逆向重构增强版）。全部功能在本机完成，无联网、无账号、无遥测。

> 说明：本项目是对用户提供的 `CaptureHub V1.0` 安装样本做反编译分析后、保留命名空间与核心流程的清洁重构增强版，不代表原厂官方版本。

## 功能特性

| 功能 | 说明 |
|---|---|
| 截图 | 主显示器 / 光标所在显示器 / 全部显示器合并（可配是否包含光标），无损 PNG |
| 框选截图 | 点「框选截图」→ 冻结画面全屏覆盖层拖动选区 → 松开保存该区域 PNG；右键 / Esc 取消 |
| 录屏 | H.264 High + AAC（MP4），硬件编码优先、失败自动回退软件编码；支持主显示器全屏 |
| 框选录屏 | 点「框选录屏」或空闲时按录屏快捷键 → 拖动选区 → 仅录制该区域（ScreenRecorderLib `SourceRect` 原生裁剪，输出分辨率 = 选区尺寸） |
| 画质与音频 | 15 / 30 / 60 FPS；2–80 Mbps（界面预设 4–40）；系统声音、麦克风独立开关，可静音录制；光标可选 |
| 磁盘保护 | 可配保留空间（默认 512 MB）；录制中低于阈值自动安全收尾 |
| 未完成录像处理 | 失败/异常遗留暂存自动归档到 `Videos\Incomplete\Recording_incomplete_*.mp4`；启动时自动整理 |
| 配置 | `%LOCALAPPDATA%\CaptureHub\settings.json`；`.bak` 备份、损坏自愈、完整校验、并发串行化；旧版配置自动迁移 |
| 托盘与热键 | 关闭窗口仅隐藏到托盘；全局快捷键；单实例 |

## 默认快捷键

| 快捷键 | 行为 |
|---|---|
| `F10` | 按设置整屏截图（主屏 / 光标屏 / 全部屏） |
| `L+A` | **按住 `L` 再按 `A`**。空闲或失败状态：弹出框选录屏；录制或暂停中再按一次：结束并保存 |
| `Space` | 仅在录制/暂停状态生效：暂停 / 继续 |

- `L+A` 是两键组合（不是 Ctrl/Alt 这类修饰键）：通过低级键盘钩子只观察不拦截，不影响正常输入；在游戏等对按键敏感的场景可能不适用。
- 框选覆盖层：左键拖动松开 = 确认；右键或 Esc = 取消；小于 8 像素按误触处理不结束。
- 设置页可查看/更改三个热键；两键组合当前以默认 `L+A` 提供，可在设置里改回普通组合键；框选截图仅有界面按钮。

## 下载安装

从本仓库 **Releases** 下载 `CaptureHub-Pro-2.1-Setup.exe`（约 119.6 MB，win-x64 自包含，内置 .NET 10 运行时）。

- 双击运行安装向导：默认安装到 `E:\应用软件\CaptureHub Pro 2.1`，可改目录；可勾选创建桌面/开始菜单 `CaptureHub Pro` 快捷方式与安装后启动。
- 安装前会自动关闭正在运行的 CaptureHub Pro，按升级方式覆盖安装目录；写入系统卸载项（HKCU `...\Uninstall\CaptureHubPro2.1`）。
- 静默安装：`"CaptureHub-Pro-2.1-Setup.exe" --silent [--dir=目录] [--log=日志文件] [--launch] [--no-shortcuts] [--no-registry]`

发布资产校验（SHA-256）：

```
647E7C2E674A140C0880699760DA1231A50BAF5AD9B3C804043BB0D81FF0E77E  CaptureHub-Pro-2.1-Setup.exe
```

## 从源码构建

需要 Windows x64、.NET SDK 10.0.405（或兼容 10.0.x）。`src/CaptureHubPro/lib/` 已随仓库提供所需第三方 DLL，无需 NuGet 还原。

```powershell
dotnet build src\CaptureHubPro\CaptureHubPro.csproj -c Release
dotnet build tests\CaptureHubPro.Verify\CaptureHubPro.Verify.csproj -c Release
dotnet publish src\CaptureHubPro\CaptureHubPro.csproj -c Release -r win-x64 --self-contained true -o dist
```

重新打安装包、生成 `payload.zip` 的完整步骤见 [`docs/BUILD.md`](docs/BUILD.md)。

## 测试

验证器 `tests/CaptureHubPro.Verify` 为控制台程序，支持：

```powershell
$v = 'tests\CaptureHubPro.Verify\bin\Release\net10.0-windows10.0.26100.0\CaptureHubPro.Verify.dll'
dotnet $v --tests      D:\temp\verify-logic     # 逻辑测试（73 项）
dotnet $v --snapshots  D:\temp\verify-snapshots # 离屏导出界面 PNG
dotnet $v --smoke      D:\temp\verify-smoke     # 真实 WGC 整屏截图 + 整屏 H.264/AAC 录屏
dotnet $v --hotkey-e2e D:\temp\verify-hotkey    # 真实键盘事件注入测试 L+A
dotnet $v --region-e2e D:\temp\verify-region    # 真实鼠标拖拽框选截图 + SourceRect 区域录屏
```

最新一次验收结果摘要（详见 `artifacts/` 与 `docs/03-V2.1-更新说明与验收记录.md`）：

- 逻辑测试 **73/73 通过**。
- 真实键盘钩子：单按 L 不触发、`L+A` 两次各触发一次、单按 A 不触发。
- 真实鼠标拖拽框选：选区 600×450 → PNG 600×450（139,795 字节），Esc 取消不写盘。
- 真实区域录屏：选区 640×360 → `H.264 + AAC · 30 FPS · 640×360`，约 5.02 秒、6.41 MB，结构校验通过；越界选区被明确拒绝。
- 单文件安装包静默安装实测：退出码 0，4.3 秒解压 283 个文件，278 个程序文件哈希与发布源逐一一致。

> 说明：包含真实桌面内容/声音的测试录屏与原始整屏截图只保留在本地，不随公开仓库上传；`artifacts/` 中仅含文本日志与软件自身界面快照。

## 项目结构

```
CaptureHub-Pro/
├─ src/CaptureHubPro/            主程序（.NET 10 WPF，自包含发布）
│  ├─ Models/                    截图/录制/热键/选区等数据模型
│  ├─ Services/                  截图、录屏、全局热键、配置、磁盘守护等
│  ├─ ViewModels/                MVVM 视图模型
│  ├─ Views/                     主窗口、设置窗口、框选覆盖层
│  ├─ Themes/                    浅色 Fluent 风格资源字典
│  └─ lib/                       第三方 DLL（见 THIRD_PARTY_NOTICES.md）
├─ tests/CaptureHubPro.Verify/   逻辑测试 / 快照 / 真实交互验证器
├─ installer/src/Setup/          单文件 WinForms 安装程序源码（payload.zip 由构建脚本生成）
├─ docs/                         逆向分析报告、V2.0 与 V2.1 验收记录、构建说明
├─ artifacts/                    日志与界面快照
├─ CHANGELOG.md
└─ THIRD_PARTY_NOTICES.md
```

## 已知限制

- 本机实测环境为单显示器（2560×1600、150% 缩放）；多显示器的覆盖层定位与跨屏拒绝按物理虚拟桌面坐标实现，但未在双屏硬件上实测。区域录屏要求选区完整落在同一台显示器内，跨屏按设计拒绝而非拼接。
- 麦克风实机录音与低磁盘自动收尾的真实写满实验未执行。
- 自动回退编码路径日志无法区分最终由硬件还是软件编码完成；录屏输出通过 MP4 结构与编解码信息校验，未逐帧解码。
- `L+A` 为全局观察两键组合；设置页暂不能重新录入两键组合。
- 安装包为本仓库自制 WinForms 安装程序，未做商业代码签名；首次运行如遇系统 SmartScreen 提示由用户自行决定。

## 第三方组件与许可

运行时依赖与 `lib/` 中的二进制均为各自版权方的 MIT 许可组件（.NET Runtime、ScreenRecorderLib、Vortice.*、SharpGen、WinRT 投影等），详见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。本仓库不包含任何商业授权代码或原厂商标素材；`CaptureHub` 名称与图标来自用户提供的样本，仅用于本次本地工具重构。
