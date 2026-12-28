using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using Microsoft.Win32;

namespace CaptureHubPro.Setup;

internal sealed record InstallResult(bool Success, string Message, string? ExePath = null);

internal static class Installer
{
    public const string ProductName = "CaptureHub Pro 2.1";
    public const string Version = "2.1.0.0";
    public const string DefaultTarget = @"E:\应用软件\CaptureHub Pro 2.1";
    private const string ResourceName = "CaptureHubPro.payload.zip";
    private const long PayloadUncompressedBytes = 192_642_349L;
    private const long ExtraHeadroomBytes = 100L * 1024 * 1024;
    private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\CaptureHubPro2.1";

    public static InstallResult Install(string targetInput, bool createDesktopShortcut, bool createStartMenuShortcut, bool registerUninstall, bool launchAfter, string? logPath, Action<int, string> report)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(targetInput))
            {
                return Fail("请填写安装目录。");
            }
            string target = Path.GetFullPath(targetInput.Trim());
            string? driveRoot = Path.GetPathRoot(target);
            if (string.IsNullOrEmpty(driveRoot))
            {
                return Fail("安装路径无效，请选择带盘符的完整路径。");
            }
            if (string.Equals(target.TrimEnd(Path.DirectorySeparatorChar), driveRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                return Fail("不要直接安装到磁盘根目录，请使用专用文件夹（默认：E:\\应用软件\\CaptureHub Pro 2.1）。");
            }
            var drive = new DriveInfo(driveRoot);
            if (!drive.IsReady)
            {
                return Fail($"目标磁盘 {driveRoot} 当前不可用。");
            }
            Log($"开始安装 {ProductName} 到：{target}");
            if (drive.AvailableFreeSpace < PayloadUncompressedBytes + ExtraHeadroomBytes)
            {
                return Fail($"磁盘空间不足：{driveRoot} 仅剩 {FormatBytes(drive.AvailableFreeSpace)}，安装至少需要约 {FormatBytes(PayloadUncompressedBytes + ExtraHeadroomBytes)}。");
            }

            // 升级安装：先结束正在运行的 CaptureHubPro（本次测试/使用中均为空闲状态）。
            foreach (Process process in Process.GetProcessesByName("CaptureHubPro"))
            {
                try
                {
                    Log($"关闭正在运行的 CaptureHubPro（PID {process.Id}）…");
                    report(3, "正在关闭正在运行的 CaptureHub Pro…");
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
                catch (Exception ex)
                {
                    Log("结束进程提示：" + ex.Message);
                }
            }
            Thread.Sleep(400);

            if (Directory.Exists(target))
            {
                bool looksLikeOurInstall = File.Exists(Path.Combine(target, "CaptureHubPro.exe")) || !Directory.EnumerateFileSystemEntries(target).Any();
                if (!looksLikeOurInstall)
                {
                    return Fail($"目标目录已存在且不是 CaptureHub Pro 的安装目录：{target}。请换一个空文件夹。");
                }
                Log("目标目录已存在，按升级方式覆盖安装。");
                Directory.Delete(target, recursive: true);
            }
            Directory.CreateDirectory(target);
            report(8, "正在准备解压…");

            using Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException("安装包内部缺少程序载荷（payload）。");
            using var archive = new ZipArchive(resource, ZipArchiveMode.Read, leaveOpen: false);
            int total = archive.Entries.Count;
            int done = 0;
            string targetFull = Path.GetFullPath(target);
            string prefix = targetFull.EndsWith(Path.DirectorySeparatorChar) ? targetFull : targetFull + Path.DirectorySeparatorChar;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
                string destination = Path.GetFullPath(Path.Combine(targetFull, relative));
                if (!destination.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("安装载荷包含非法路径：" + entry.FullName);
                }
                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destination);
                }
                else
                {
                    string? parent = Path.GetDirectoryName(destination);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }
                    entry.ExtractToFile(destination, overwrite: true);
                }
                done++;
                if (done == 1 || done % 15 == 0 || done == total)
                {
                    int percent = 10 + (int)(Math.Min(1.0, (double)done / Math.Max(1, total)) * 75);
                    report(percent, $"正在解压程序文件… {done}/{total}");
                }
            }

            string exePath = Path.Combine(targetFull, "CaptureHubPro.exe");
            if (!File.Exists(exePath))
            {
                return Fail("解压后未找到 CaptureHubPro.exe，安装未完成。");
            }
            Log($"程序文件解压完成，共 {done} 个条目。");

            if (createDesktopShortcut || createStartMenuShortcut)
            {
                report(88, "正在创建快捷方式…");
                if (createDesktopShortcut)
                {
                    string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CaptureHub Pro.lnk");
                    CreateShortcut(desktopLnk, exePath, targetFull, "CaptureHub Pro 2.1 — 截图 / 框选截图 / 录屏 / 框选录屏");
                    Log("已创建桌面快捷方式：" + desktopLnk);
                }
                if (createStartMenuShortcut)
                {
                    string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                    string startLnk = Path.Combine(programs, "CaptureHub Pro.lnk");
                    CreateShortcut(startLnk, exePath, targetFull, "CaptureHub Pro 2.1 — 截图 / 框选截图 / 录屏 / 框选录屏");
                    Log("已创建开始菜单快捷方式：" + startLnk);
                }
            }

            if (registerUninstall)
            {
                report(94, "正在写入卸载信息…");
                RegisterUninstall(targetFull, exePath, createDesktopShortcut, createStartMenuShortcut);
                Log("已注册卸载信息（HKCU\\" + UninstallKeyPath + "）。");
            }

            report(100, "安装完成");
            Log("安装成功：" + targetFull);
            if (launchAfter)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(exePath) { WorkingDirectory = targetFull, UseShellExecute = true });
                    Log("已启动 CaptureHub Pro。");
                }
                catch (Exception ex)
                {
                    Log("启动失败：" + ex.Message);
                }
            }
            return new InstallResult(true, "安装完成", exePath);
        }
        catch (Exception ex)
        {
            Log("安装异常：" + ex);
            return Fail("安装失败：" + ex.Message);
        }

        InstallResult Fail(string message)
        {
            Log(message);
            report(0, message);
            return new InstallResult(false, message);
        }
    }

    private static void Log(string message)
    {
        // 日志由调用方按需写入文件；这里统一走 LogToFile（如果有 logPath 由调用方另行处理）。
    }

    private static void LogTo(string? logPath, string message)
    {
        if (string.IsNullOrWhiteSpace(logPath))
        {
            return;
        }
        try
        {
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}", Encoding.UTF8);
        }
        catch
        {
        }
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDirectory, string description)
    {
        string? folder = Path.GetDirectoryName(shortcutPath);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null)
        {
            throw new InvalidOperationException("系统缺少 WScript.Shell，无法创建快捷方式。");
        }
        object shell = Activator.CreateInstance(shellType) ?? throw new InvalidOperationException("无法初始化 WScript.Shell。");
        object? shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
        if (shortcut == null)
        {
            throw new InvalidOperationException("无法创建快捷方式对象。");
        }
        Type shortcutType = shortcut.GetType();
        shortcutType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetPath });
        shortcutType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workingDirectory });
        shortcutType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { targetPath + ",0" });
        shortcutType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { description });
        shortcutType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
    }

    private static void RegisterUninstall(string targetFull, string exePath, bool desktopShortcut, bool startMenuShortcut)
    {
        string localFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaptureHubPro");
        Directory.CreateDirectory(localFolder);
        string scriptPath = Path.Combine(localFolder, "uninstall.ps1");
        string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CaptureHub Pro.lnk");
        string startLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "CaptureHub Pro.lnk");
        string template = """
            $ErrorActionPreference = 'SilentlyContinue'
            Get-Process -Name 'CaptureHubPro' | Stop-Process -Force
            Start-Sleep -Milliseconds 900
            if (__REMOVE_DESKTOP__) { Remove-Item -LiteralPath __DESKTOP_LNK__ -Force }
            if (__REMOVE_START__) { Remove-Item -LiteralPath __START_LNK__ -Force }
            Remove-Item -LiteralPath __REG_KEY__ -Force
            Remove-Item -LiteralPath __TARGET__ -Recurse -Force
            $folder = Split-Path -Path $PSCommandPath -Parent
            $cmd = 'ping -n 2 127.0.0.1 >nul & rmdir /s /q "' + $folder + '"'
            Start-Process -FilePath 'cmd.exe' -ArgumentList '/c', $cmd -WindowStyle Hidden
            """;
        string script = template
            .Replace("__REMOVE_DESKTOP__", desktopShortcut ? "$true" : "$false")
            .Replace("__REMOVE_START__", startMenuShortcut ? "$true" : "$false")
            .Replace("__DESKTOP_LNK__", PwQuote(desktopLnk))
            .Replace("__START_LNK__", PwQuote(startLnk))
            .Replace("__REG_KEY__", PwQuote("Registry::HKEY_CURRENT_USER\\" + UninstallKeyPath))
            .Replace("__TARGET__", PwQuote(targetFull));
        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        using RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath, writable: true);
        key.SetValue("DisplayName", ProductName);
        key.SetValue("DisplayVersion", Version);
        key.SetValue("Publisher", "CaptureHub");
        key.SetValue("InstallLocation", targetFull);
        key.SetValue("DisplayIcon", exePath + ",0");
        key.SetValue("UninstallString", $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)(PayloadUncompressedBytes / 1024), RegistryValueKind.DWord);
    }

    private static string PwQuote(string value) => "'" + value.Replace("'", "''") + "'";

    private static string FormatBytes(long bytes) => bytes >= 1073741824L ? $"{(double)bytes / 1073741824.0:0.0} GB" : $"{(double)bytes / 1048576.0:0.0} MB";

    // 供带日志的入口使用：Install 内部统一调用带日志的版本。
    public static InstallResult InstallLogged(string targetInput, bool createDesktopShortcut, bool createStartMenuShortcut, bool registerUninstall, bool launchAfter, string? logPath, Action<int, string> report)
    {
        void Report(int percent, string message)
        {
            LogTo(logPath, message);
            report(percent, message);
        }
        try
        {
            if (string.IsNullOrWhiteSpace(targetInput)) return FailWith("请填写安装目录。");
            string target = Path.GetFullPath(targetInput.Trim());
            string? driveRoot = Path.GetPathRoot(target);
            if (string.IsNullOrEmpty(driveRoot)) return FailWith("安装路径无效，请选择带盘符的完整路径。");
            if (string.Equals(target.TrimEnd(Path.DirectorySeparatorChar), driveRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                return FailWith("不要直接安装到磁盘根目录，请使用专用文件夹（默认：E:\\应用软件\\CaptureHub Pro 2.1）。");
            var drive = new DriveInfo(driveRoot);
            if (!drive.IsReady) return FailWith($"目标磁盘 {driveRoot} 当前不可用。");
            LogTo(logPath, $"开始安装 {ProductName} {Version} 到：{target}");
            if (drive.AvailableFreeSpace < PayloadUncompressedBytes + ExtraHeadroomBytes)
                return FailWith($"磁盘空间不足：{driveRoot} 仅剩 {FormatBytes(drive.AvailableFreeSpace)}，安装至少需要约 {FormatBytes(PayloadUncompressedBytes + ExtraHeadroomBytes)}。");

            foreach (Process process in Process.GetProcessesByName("CaptureHubPro"))
            {
                try
                {
                    LogTo(logPath, $"关闭正在运行的 CaptureHubPro（PID {process.Id}）…");
                    Report(3, "正在关闭正在运行的 CaptureHub Pro…");
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
                catch (Exception ex)
                {
                    LogTo(logPath, "结束进程提示：" + ex.Message);
                }
            }
            Thread.Sleep(400);

            if (Directory.Exists(target))
            {
                bool looksLikeOurInstall = File.Exists(Path.Combine(target, "CaptureHubPro.exe")) || !Directory.EnumerateFileSystemEntries(target).Any();
                if (!looksLikeOurInstall)
                    return FailWith($"目标目录已存在且不是 CaptureHub Pro 的安装目录：{target}。请换一个空文件夹。");
                LogTo(logPath, "目标目录已存在，按升级方式覆盖安装（旧版程序文件将被替换）。");
                Directory.Delete(target, recursive: true);
            }
            Directory.CreateDirectory(target);
            Report(8, "正在准备解压…");

            using Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException("安装包内部缺少程序载荷（payload）。");
            using var archive = new ZipArchive(resource, ZipArchiveMode.Read, leaveOpen: false);
            int total = archive.Entries.Count;
            int done = 0;
            string targetFull = Path.GetFullPath(target);
            string prefix = targetFull.EndsWith(Path.DirectorySeparatorChar) ? targetFull : targetFull + Path.DirectorySeparatorChar;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
                string destination = Path.GetFullPath(Path.Combine(targetFull, relative));
                if (!destination.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("安装载荷包含非法路径：" + entry.FullName);
                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destination);
                }
                else
                {
                    string? parent = Path.GetDirectoryName(destination);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    entry.ExtractToFile(destination, overwrite: true);
                }
                done++;
                if (done == 1 || done % 15 == 0 || done == total)
                {
                    int percent = 10 + (int)(Math.Min(1.0, (double)done / Math.Max(1, total)) * 75);
                    Report(percent, $"正在解压程序文件… {done}/{total}");
                }
            }

            string exePath = Path.Combine(targetFull, "CaptureHubPro.exe");
            if (!File.Exists(exePath)) return FailWith("解压后未找到 CaptureHubPro.exe，安装未完成。");
            LogTo(logPath, $"程序文件解压完成，共 {done} 个条目。");

            if (createDesktopShortcut || createStartMenuShortcut)
            {
                Report(88, "正在创建快捷方式…");
                if (createDesktopShortcut)
                {
                    string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CaptureHub Pro.lnk");
                    CreateShortcut(desktopLnk, exePath, targetFull, "CaptureHub Pro 2.1 — 截图 / 框选截图 / 录屏 / 框选录屏");
                    LogTo(logPath, "已创建桌面快捷方式：" + desktopLnk);
                }
                if (createStartMenuShortcut)
                {
                    string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                    string startLnk = Path.Combine(programs, "CaptureHub Pro.lnk");
                    CreateShortcut(startLnk, exePath, targetFull, "CaptureHub Pro 2.1 — 截图 / 框选截图 / 录屏 / 框选录屏");
                    LogTo(logPath, "已创建开始菜单快捷方式：" + startLnk);
                }
            }

            if (registerUninstall)
            {
                Report(94, "正在写入卸载信息…");
                RegisterUninstall(targetFull, exePath, createDesktopShortcut, createStartMenuShortcut);
                LogTo(logPath, "已注册卸载信息（HKCU\\" + UninstallKeyPath + "）。");
            }

            Report(100, "安装完成");
            LogTo(logPath, "安装成功：" + targetFull);
            if (launchAfter)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(exePath) { WorkingDirectory = targetFull, UseShellExecute = true });
                    LogTo(logPath, "已启动 CaptureHub Pro。");
                }
                catch (Exception ex)
                {
                    LogTo(logPath, "启动失败：" + ex.Message);
                }
            }
            return new InstallResult(true, "安装完成", exePath);
        }
        catch (Exception ex)
        {
            LogTo(logPath, "安装异常：" + ex);
            return FailWith("安装失败：" + ex.Message);
        }

        InstallResult FailWith(string message)
        {
            LogTo(logPath, message);
            report(0, message);
            return new InstallResult(false, message);
        }
    }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? dirOverride = null;
        string? logPath = null;
        bool silent = false;
        bool noShortcuts = false;
        bool noRegistry = false;
        bool launch = false;
        foreach (string arg in args)
        {
            if (arg.Equals("/S", StringComparison.OrdinalIgnoreCase) || arg.Equals("--silent", StringComparison.OrdinalIgnoreCase)) silent = true;
            else if (arg.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase)) dirOverride = arg.Substring("--dir=".Length).Trim('"');
            else if (arg.StartsWith("--log=", StringComparison.OrdinalIgnoreCase)) logPath = arg.Substring("--log=".Length).Trim('"');
            else if (arg.Equals("--no-shortcuts", StringComparison.OrdinalIgnoreCase)) noShortcuts = true;
            else if (arg.Equals("--no-registry", StringComparison.OrdinalIgnoreCase)) noRegistry = true;
            else if (arg.Equals("--launch", StringComparison.OrdinalIgnoreCase)) launch = true;
        }
        string target = dirOverride ?? Installer.DefaultTarget;

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        if (silent)
        {
            InstallResult result = Installer.InstallLogged(target, !noShortcuts, !noShortcuts, !noRegistry, launch, logPath, (_, _) => { });
            return result.Success ? 0 : 1;
        }

        using var form = new SetupForm(target, logPath);
        Application.Run(form);
        return form.ExitCode;
    }
}

internal sealed class SetupForm : Form
{
    private readonly TextBox _pathBox;
    private readonly CheckBox _desktopCheck;
    private readonly CheckBox _startMenuCheck;
    private readonly CheckBox _launchCheck;
    private readonly Button _installButton;
    private readonly Button _browseButton;
    private readonly Button _closeButton;
    private readonly ProgressBar _progress;
    private readonly Label _status;
    private readonly string? _logPath;
    private bool _busy;

    public int ExitCode { get; private set; }

    public SetupForm(string defaultTarget, string? logPath)
    {
        _logPath = logPath;
        Text = "CaptureHub Pro 2.1 安装程序";
        ClientSize = new Size(620, 520);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(243, 246, 251);
        Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Regular, GraphicsUnit.Point);
        AutoScaleMode = AutoScaleMode.Dpi;
        try
        {
            Icon? icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (icon != null) Icon = icon;
        }
        catch
        {
        }

        var header = new Panel { Dock = DockStyle.Top, Height = 96, BackColor = Color.FromArgb(37, 99, 235) };
        var title = new Label { Text = "CaptureHub Pro 2.1", ForeColor = Color.White, Font = new Font("Microsoft YaHei UI", 20F, FontStyle.Bold), AutoSize = true, Location = new Point(26, 18), BackColor = Color.Transparent };
        var subtitle = new Label { Text = "截图 · 框选截图 · 录屏 · 框选录屏 · L+A 录屏快捷键", ForeColor = Color.FromArgb(219, 234, 254), Font = new Font("Microsoft YaHei UI", 10.5F), AutoSize = true, Location = new Point(28, 60), BackColor = Color.Transparent };
        header.Controls.Add(title);
        header.Controls.Add(subtitle);
        Controls.Add(header);

        var intro = new Label
        {
            Text = "安装包已内置完整程序与 .NET 10 运行时（自包含），无需联网下载。\n默认安装到 E 盘应用软件目录，并创建桌面与开始菜单快捷方式。",
            AutoSize = true,
            Location = new Point(28, 116),
            ForeColor = Color.FromArgb(55, 65, 81),
            MaximumSize = new Size(566, 0)
        };
        Controls.Add(intro);

        var pathLabel = new Label { Text = "安装位置", Location = new Point(28, 186), AutoSize = true, Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold), ForeColor = Color.FromArgb(17, 24, 39) };
        Controls.Add(pathLabel);
        _pathBox = new TextBox { Location = new Point(28, 214), Width = 460, Height = 30, Text = defaultTarget, Font = new Font("Microsoft YaHei UI", 10F) };
        Controls.Add(_pathBox);
        _browseButton = new Button { Text = "浏览…", Location = new Point(496, 213), Width = 96, Height = 32, BackColor = Color.White, FlatStyle = FlatStyle.Flat, ForeColor = Color.FromArgb(17, 24, 39) };
        _browseButton.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
        _browseButton.Click += Browse_Click;
        Controls.Add(_browseButton);

        var hint = new Label { Text = "升级安装会先关闭正在运行的 CaptureHub Pro，并用本次新版本替换同名安装目录。", Location = new Point(28, 252), AutoSize = true, ForeColor = Color.FromArgb(107, 114, 128), Font = new Font("Microsoft YaHei UI", 9F), MaximumSize = new Size(566, 0) };
        Controls.Add(hint);

        _desktopCheck = new CheckBox { Text = "创建桌面快捷方式（CaptureHub Pro）", Location = new Point(28, 288), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(17, 24, 39) };
        _startMenuCheck = new CheckBox { Text = "创建开始菜单快捷方式", Location = new Point(28, 318), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(17, 24, 39) };
        _launchCheck = new CheckBox { Text = "安装完成后启动 CaptureHub Pro", Location = new Point(28, 348), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(17, 24, 39) };
        Controls.Add(_desktopCheck);
        Controls.Add(_startMenuCheck);
        Controls.Add(_launchCheck);

        _progress = new ProgressBar { Location = new Point(28, 392), Width = 564, Height = 18, Minimum = 0, Maximum = 100, Style = ProgressBarStyle.Continuous };
        Controls.Add(_progress);
        _status = new Label { Text = "准备就绪。点击「立即安装」开始。", Location = new Point(28, 418), AutoSize = true, ForeColor = Color.FromArgb(75, 85, 99), MaximumSize = new Size(566, 0) };
        Controls.Add(_status);

        _installButton = new Button { Text = "立即安装", Location = new Point(386, 462), Width = 124, Height = 38, BackColor = Color.FromArgb(37, 99, 235), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Font = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold) };
        _installButton.FlatAppearance.BorderSize = 0;
        _installButton.Click += Install_Click;
        Controls.Add(_installButton);
        _closeButton = new Button { Text = "退出", Location = new Point(520, 462), Width = 72, Height = 38, BackColor = Color.White, ForeColor = Color.FromArgb(17, 24, 39), FlatStyle = FlatStyle.Flat };
        _closeButton.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
        _closeButton.Click += (_, _) => Close();
        Controls.Add(_closeButton);
        FormClosing += (_, e) =>
        {
            if (_busy)
            {
                e.Cancel = true;
            }
        };
    }

    private void Browse_Click(object? sender, EventArgs e)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "选择 CaptureHub Pro 2.1 的安装目录（建议保持默认的 E:\\应用软件\\CaptureHub Pro 2.1）",
            ShowNewFolderButton = true
        };
        try
        {
            string current = Path.GetFullPath(_pathBox.Text.Trim());
            if (Directory.Exists(current)) dialog.SelectedPath = current;
            else
            {
                string? parent = Path.GetDirectoryName(current);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) dialog.SelectedPath = parent;
            }
        }
        catch
        {
        }
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _pathBox.Text = dialog.SelectedPath;
        }
    }

    private async void Install_Click(object? sender, EventArgs e)
    {
        if (_busy) return;
        string target = _pathBox.Text.Trim();
        if (string.IsNullOrEmpty(target))
        {
            MessageBox.Show(this, "请填写安装目录。", "CaptureHub Pro 2.1 安装程序", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _busy = true;
        _installButton.Enabled = false;
        _browseButton.Enabled = false;
        _closeButton.Enabled = false;
        _pathBox.Enabled = false;
        _desktopCheck.Enabled = false;
        _startMenuCheck.Enabled = false;
        _launchCheck.Enabled = false;
        _progress.Value = 0;
        _status.Text = "正在准备安装…";
        var progress = new Progress<(int Percent, string Message)>(p =>
        {
            _progress.Value = Math.Clamp(p.Percent, 0, 100);
            _status.Text = p.Message;
        });
        bool createDesktop = _desktopCheck.Checked;
        bool createStart = _startMenuCheck.Checked;
        bool launchAfter = _launchCheck.Checked;
        InstallResult result = await Task.Run(() => Installer.InstallLogged(target, createDesktop, createStart, true, false, _logPath, (percent, message) => ((IProgress<(int, string)>)progress).Report((percent, message))));
        _busy = false;
        if (result.Success)
        {
            _progress.Value = 100;
            _status.Text = "安装完成。";
            if (launchAfter && result.ExePath != null)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(result.ExePath) { WorkingDirectory = Path.GetDirectoryName(result.ExePath)!, UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "程序已安装，但自动启动失败：" + ex.Message + "\n请从桌面快捷方式启动。", "CaptureHub Pro 2.1 安装程序", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            MessageBox.Show(this, "CaptureHub Pro 2.1 安装完成。\n\n安装位置：" + Path.GetFullPath(target) + "\n桌面快捷方式：CaptureHub Pro", "安装完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            ExitCode = 0;
            Close();
            return;
        }
        MessageBox.Show(this, result.Message, "安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        _status.Text = "安装失败，请查看上方提示后重试。";
        _installButton.Enabled = true;
        _browseButton.Enabled = true;
        _closeButton.Enabled = true;
        _pathBox.Enabled = true;
        _desktopCheck.Enabled = true;
        _startMenuCheck.Enabled = true;
        _launchCheck.Enabled = true;
        ExitCode = 1;
    }
}
