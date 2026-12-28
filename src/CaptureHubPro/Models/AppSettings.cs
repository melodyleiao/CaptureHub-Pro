namespace CaptureHub.App.Models;

public sealed record AppSettings(HotkeySettings Hotkeys, string MediaRootPath)
{
	public const int CurrentSettingsVersion = 3;

	/// <summary>配置结构版本：旧 V1/V2 文件缺少该属性时为 0，载入时自动升级（旧默认 F12 录屏键会换成 L+A）。</summary>
	public int SettingsVersion { get; init; }

	/// <summary>V2 新增；旧版 settings.json 没有该属性，反序列化后使用默认值。</summary>
	public RecordingSettings Recording { get; init; } = RecordingSettings.Default;

	/// <summary>V2 新增；默认行为与 V1 一致（主显示器 + 包含光标）。</summary>
	public ScreenshotSettings Screenshot { get; init; } = ScreenshotSettings.Default;

	public static AppSettings CreateDefault()
	{
		return new AppSettings(HotkeySettings.Default, CaptureHubPaths.GetDefaultMediaRoot()) { SettingsVersion = CurrentSettingsVersion };
	}
}
