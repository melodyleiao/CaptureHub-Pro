using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CaptureHub.App.Models;
using CaptureHub.App.Services.Abstractions;

namespace CaptureHub.App.Services;

/// <summary>
/// JSON 持久化设置（V2）：
/// - 读写均做完整校验；枚举用可读字符串保存，同时兼容 V1 的数字枚举与缺少新属性的旧文件；
/// - 保存前保留 .bak 上一份有效配置；主文件损坏时自动回退备份并尝试自愈；
/// - 用信号量串行化并发保存，失败时不更新内存中的 Current。
/// </summary>
public sealed class JsonSettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly HashSet<int> AllowedFrameRates = new HashSet<int> { 15, 30, 60 };

    private readonly object _sync = new object();
    private readonly SemaphoreSlim _saveGate = new SemaphoreSlim(1, 1);
    private readonly string _settingsPath;
    private readonly string _backupPath;
    private readonly IHotkeyValidationService _hotkeyValidator;
    private readonly IDirectoryRuleService _directoryRules;
    private AppSettings _current;

    public string SettingsPath => _settingsPath;

    public string BackupPath => _backupPath;

    public string? RecoveryWarning { get; }

    public AppSettings Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public event EventHandler<AppSettings>? SettingsChanged;

    public JsonSettingsService(string? settingsPath, IHotkeyValidationService hotkeyValidator, IDirectoryRuleService directoryRules)
    {
        _hotkeyValidator = hotkeyValidator ?? throw new ArgumentNullException(nameof(hotkeyValidator));
        _directoryRules = directoryRules ?? throw new ArgumentNullException(nameof(directoryRules));
        _settingsPath = Path.GetFullPath(settingsPath ?? GetDefaultSettingsPath());
        _backupPath = _settingsPath + ".bak";
        _current = LoadOrFallback(out string recoveryWarning);
        RecoveryWarning = recoveryWarning;
    }

    public static string GetDefaultSettingsPath()
    {
        string environmentVariable = Environment.GetEnvironmentVariable("CAPTUREHUB_SETTINGS_PATH");
        if (!string.IsNullOrWhiteSpace(environmentVariable))
        {
            return Path.GetFullPath(environmentVariable);
        }
        // 与 V1 共用同一路径，升级后保留原快捷键与媒体目录。
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaptureHub", "settings.json");
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string? error = Validate(settings);
        if (error != null)
        {
            throw new InvalidOperationException(error);
        }
        AppSettings normalized = Normalize(settings);
        string json = JsonSerializer.Serialize(normalized, SerializerOptions);
        await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() => PersistAtomically(json), CancellationToken.None).ConfigureAwait(false);
            lock (_sync)
            {
                _current = normalized;
            }
            SettingsChanged?.Invoke(this, normalized);
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private AppSettings LoadOrFallback(out string? recoveryWarning)
    {
        recoveryWarning = null;
        bool mainExists = File.Exists(_settingsPath);
        bool backupExists = File.Exists(_backupPath);
        string? mainError = null;

        if (mainExists)
        {
            if (TryRead(_settingsPath, out AppSettings? loaded, out mainError))
            {
                return Normalize(loaded!);
            }
        }

        if (backupExists)
        {
            if (TryRead(_backupPath, out AppSettings? backupLoaded, out string? backupError))
            {
                string reason = mainExists ? $"主设置文件未能载入（{mainError}）" : "主设置文件缺失";
                recoveryWarning = $"{reason}，已从上一份有效备份恢复快捷键、保存位置与录制选项。";
                TrySelfHeal(backupLoaded!);
                return Normalize(backupLoaded!);
            }
            recoveryWarning = $"设置文件与备份均未能载入（主文件：{mainError ?? "缺失"}；备份：{backupError}），已使用默认设置。";
            return AppSettings.CreateDefault();
        }

        if (mainExists)
        {
            recoveryWarning = $"设置文件未能载入（{mainError}），已使用默认快捷键与默认保存位置。";
        }
        return AppSettings.CreateDefault();
    }

    private bool TryRead(string path, out AppSettings? settings, out string? error)
    {
        settings = null;
        error = null;
        try
        {
            AppSettings? parsed = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), SerializerOptions);
            if (parsed == null)
            {
                error = "配置文件内容为空。";
                return false;
            }
            string? validationError = Validate(parsed);
            if (validationError != null)
            {
                error = validationError;
                return false;
            }
            settings = parsed;
            return true;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is NotSupportedException || ex is ArgumentException)
        {
            error = ex.Message;
            return false;
        }
    }

    private void TrySelfHeal(AppSettings backup)
    {
        try
        {
            string json = JsonSerializer.Serialize(Normalize(backup), SerializerOptions);
            string? directory = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(_settingsPath, json);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
        {
            // 自愈失败也不影响本次使用已成功读出的备份内容。
        }
    }

    private AppSettings Normalize(AppSettings settings)
    {
        AppSettings result = settings with
        {
            MediaRootPath = _directoryRules.Evaluate(settings.MediaRootPath).NormalizedRoot,
            Recording = settings.Recording ?? RecordingSettings.Default,
            Screenshot = settings.Screenshot ?? ScreenshotSettings.Default
        };
        if (result.SettingsVersion < AppSettings.CurrentSettingsVersion)
        {
            HotkeySettings hotkeys = result.Hotkeys;
            HotkeyGesture? recording = hotkeys.ToggleRecording;
            if (recording != null && !recording.IsChord && recording.Key == Key.F12 && recording.Modifiers == ModifierKeys.None)
            {
                hotkeys = hotkeys.With(HotkeyAction.ToggleRecording, HotkeySettings.Default.ToggleRecording);
            }
            result = result with { Hotkeys = hotkeys, SettingsVersion = AppSettings.CurrentSettingsVersion };
        }
        return result;
    }

    private string? Validate(AppSettings settings)
    {
        if (settings.Hotkeys == null)
        {
            return "快捷键配置缺失。";
        }
        HotkeyValidationResult hotkeyValidationResult = _hotkeyValidator.Validate(settings.Hotkeys);
        if (!hotkeyValidationResult.IsValid)
        {
            return string.Join("；", hotkeyValidationResult.Errors.Values.Distinct());
        }
        DirectoryRuleResult directoryRuleResult = _directoryRules.Evaluate(settings.MediaRootPath);
        if (!directoryRuleResult.IsValid)
        {
            return directoryRuleResult.ErrorMessage;
        }
        if (settings.Screenshot == null)
        {
            return "截图设置缺失。";
        }
        if (!Enum.IsDefined(typeof(ScreenshotScope), settings.Screenshot.Scope))
        {
            return "截图范围设置无效。";
        }
        RecordingSettings? recording = settings.Recording;
        if (recording == null)
        {
            return "录制设置缺失。";
        }
        if (!AllowedFrameRates.Contains(recording.FrameRate))
        {
            return "录制帧率只支持 15 / 30 / 60 FPS。";
        }
        if (recording.BitrateMbps < 2 || recording.BitrateMbps > 80)
        {
            return "录制码率需在 2–80 Mbps 之间。";
        }
        if (recording.StorageReserveMb < 128 || recording.StorageReserveMb > 102400)
        {
            return "磁盘保留空间需在 128–102400 MB 之间。";
        }
        if (!recording.CaptureSystemAudio && !recording.CaptureMicrophone)
        {
            // 合法：允许用户明确选择无声录制。
        }
        return null;
    }

    private void PersistAtomically(string json)
    {
        string directory = Path.GetDirectoryName(_settingsPath) ?? throw new IOException("设置文件路径无效。");
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".settings-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(_settingsPath))
            {
                try
                {
                    File.Copy(_settingsPath, _backupPath, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // 备份是附加保障；备份失败不应阻止新的有效配置落盘。
                }
            }
            File.Move(temporary, _settingsPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
