# 构建指南（Windows x64）

## 环境

- Windows 10 19041+ / Windows 11 x64
- .NET SDK 10.0.405（或兼容的 10.0.x）；确认 `dotnet --list-sdks` 含 10.0
- PowerShell 5.1+（脚本用于生成安装载荷）

## 1. 编译主程序与验证器

```powershell
dotnet build src\CaptureHubPro\CaptureHubPro.csproj -c Release
dotnet build tests\CaptureHubPro.Verify\CaptureHubPro.Verify.csproj -c Release
```

## 2. 发布自包含运行版

```powershell
dotnet publish src\CaptureHubPro\CaptureHubPro.csproj -c Release -r win-x64 --self-contained true -o dist
```

`dist\` 生成后可直接运行 `dist\CaptureHubPro.exe`（无需另装运行时）。

## 3. 运行逻辑测试

```powershell
dotnet tests\CaptureHubPro.Verify\bin\Release\net10.0-windows10.0.26100.0\CaptureHubPro.Verify.dll --tests D:\temp\verify-logic
```

预期：`73 passed, 0 failed`。

另可选：`--snapshots`（离屏导出两张界面 PNG）、`--hotkey-e2e`（注入真实键盘事件测试 `L+A`，需独占当前桌面约几秒）、`--region-e2e`（控制真实鼠标拖拽框选截图并录一段 640×360 区域视频，结束后恢复，但不可有人在同时操作电脑）。

## 4. 生成安装载荷 payload.zip

安装程序通过嵌入资源 `CaptureHubPro.payload.zip` 携带完整程序与文档。需要先把 `dist`、README 与 docs 整理到一个临时目录，再压缩为 `installer\src\Setup\payload.zip`（该文件已列入 `.gitignore`，不入库）：

```powershell
$payload = 'build\payload'
if (Test-Path $payload) { Remove-Item $payload -Recurse -Force }
New-Item -ItemType Directory -Force -Path $payload | Out-Null
Copy-Item -Path 'dist\*' -Destination $payload -Recurse -Force
Copy-Item README.md -Destination $payload -Force
New-Item -ItemType Directory -Force -Path "$payload\docs" | Out-Null
Copy-Item 'docs\*.md' -Destination "$payload\docs" -Force

Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Force -Path 'installer\src\Setup' | Out-Null
[System.IO.Compression.ZipFile]::CreateFromDirectory($payload, (Join-Path (Get-Location) 'installer\src\Setup\payload.zip'), [System.IO.Compression.CompressionLevel]::Optimal, $false)
```

> 如果希望在安装目录附带 `使用说明.txt`，把该文件也复制到 `$payload` 再压缩。

`Program.cs` 中的 `PayloadUncompressedBytes` 常量用于磁盘空间预检；改动载荷内容后请按需同步该值（当前为 192,642,349 字节）。

## 5. 发布单文件安装程序

```powershell
dotnet publish installer\src\Setup\Setup.csproj -c Release -r win-x64 --self-contained true -o installer\out
```

产物：`installer\out\CaptureHub-Pro-2.1-Setup.exe`（约 119.6 MB，单文件自包含 WinForms 安装向导）。

静默测试安装（会自动关闭运行中的 CaptureHubPro 并覆盖目标目录）：

```powershell
& 'installer\out\CaptureHub-Pro-2.1-Setup.exe' --silent --log=D:\temp\setup.log
```

更详细的逆向结论与 V2.0/V2.1 验收记录见同目录其它文档。
