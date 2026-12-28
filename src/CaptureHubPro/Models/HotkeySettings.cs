using System;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace CaptureHub.App.Models;

public sealed record HotkeySettings(HotkeyGesture Screenshot, HotkeyGesture ToggleRecording, HotkeyGesture TogglePause)
{
	/// <summary>V2.1 起录屏默认键改为两键组合 L+A（按住 L 再按 A）；截图 F10 与暂停 Space 保持不变。</summary>
	public static HotkeySettings Default { get; } = new HotkeySettings(
		new HotkeyGesture(Key.F10, ModifierKeys.None),
		new HotkeyGesture(Key.A, ModifierKeys.None, Key.L),
		new HotkeyGesture(Key.Space, ModifierKeys.None));

	/// <summary>V1/V2 旧版录屏默认键（用于配置升级时自动换成 L+A）。</summary>
	public static HotkeyGesture LegacyDefaultRecording { get; } = new HotkeyGesture(Key.F12, ModifierKeys.None);

	public HotkeyGesture Get(HotkeyAction action)
	{
		return action switch
		{
			HotkeyAction.Screenshot => Screenshot,
			HotkeyAction.ToggleRecording => ToggleRecording,
			HotkeyAction.TogglePause => TogglePause,
			_ => throw new ArgumentOutOfRangeException("action", action, "Unknown hotkey action."),
		};
	}

	public HotkeySettings With(HotkeyAction action, HotkeyGesture gesture)
	{
		return action switch
		{
			HotkeyAction.Screenshot => this with { Screenshot = gesture },
			HotkeyAction.ToggleRecording => this with { ToggleRecording = gesture },
			HotkeyAction.TogglePause => this with { TogglePause = gesture },
			_ => throw new ArgumentOutOfRangeException("action", action, "Unknown hotkey action."),
		};
	}

	[CompilerGenerated]
	private HotkeySettings(HotkeySettings original)
	{
		Screenshot = original.Screenshot;
		ToggleRecording = original.ToggleRecording;
		TogglePause = original.TogglePause;
	}
}
