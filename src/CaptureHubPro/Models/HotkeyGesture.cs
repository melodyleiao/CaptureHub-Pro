using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace CaptureHub.App.Models;

/// <summary>
/// 快捷键手势。普通热键使用 Key + Modifiers（如 F10、Ctrl+Shift+F10）；
/// V2.1 起可用 Prefix 表示不按修饰键的“两键组合”：Prefix=L、Key=A 即按住 L 再按 A（显示为 L+A）。
/// </summary>
public sealed record HotkeyGesture(Key Key, ModifierKeys Modifiers, Key Prefix = Key.None)
{
	public static HotkeyGesture None { get; } = new HotkeyGesture(Key.None, ModifierKeys.None);

	public string DisplayText => HotkeyDisplay.Format(this);

	public bool IsChord => Prefix != Key.None;

	[CompilerGenerated]
	private HotkeyGesture(HotkeyGesture original)
	{
		Key = original.Key;
		Modifiers = original.Modifiers;
		Prefix = original.Prefix;
	}
}
