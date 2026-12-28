using System;
using System.Collections.Generic;
using System.Windows.Input;

namespace CaptureHub.App.Models;

public static class HotkeyDisplay
{
	public static string Format(HotkeyGesture gesture)
	{
		ArgumentNullException.ThrowIfNull(gesture, "gesture");
		if (gesture.Key == Key.None)
		{
			return "未设置";
		}
		List<string> list = new List<string>(5);
		if (gesture.Modifiers.HasFlag(ModifierKeys.Control))
		{
			list.Add("Ctrl");
		}
		if (gesture.Modifiers.HasFlag(ModifierKeys.Alt))
		{
			list.Add("Alt");
		}
		if (gesture.Modifiers.HasFlag(ModifierKeys.Shift))
		{
			list.Add("Shift");
		}
		if (gesture.Modifiers.HasFlag(ModifierKeys.Windows))
		{
			list.Add("Win");
		}
		if (gesture.Prefix != Key.None)
		{
			list.Add(FormatKey(gesture.Prefix));
		}
		list.Add(FormatKey(gesture.Key));
		return string.Join('+', list);
	}

	public static string FormatKey(Key key)
	{
		if (key >= Key.D0 && key <= Key.D9)
		{
			return ((int)(key - 34)).ToString();
		}
		if (key >= Key.NumPad0 && key <= Key.NumPad9)
		{
			return "Num" + (int)(key - 74);
		}
		return key switch
		{
			Key.Return => "Enter", 
			Key.Escape => "Esc", 
			Key.Space => "Space", 
			Key.Back => "Backspace", 
			Key.Next => "PageDown", 
			Key.Prior => "PageUp", 
			Key.Capital => "CapsLock", 
			Key.Snapshot => "PrintScreen", 
			Key.OemPlus => "=", 
			Key.OemMinus => "-", 
			Key.OemComma => ",", 
			Key.OemPeriod => ".", 
			Key.Oem2 => "/", 
			Key.Oem1 => ";", 
			Key.Oem7 => "'", 
			Key.Oem4 => "[", 
			Key.Oem6 => "]", 
			Key.Oem5 => "\\", 
			Key.Oem3 => "`", 
			Key.Add => "Num+", 
			Key.Subtract => "Num-", 
			Key.Multiply => "Num*", 
			Key.Divide => "Num/", 
			Key.Decimal => "Num.", 
			_ => key.ToString(), 
		};
	}

	public static bool IsModifierOnly(Key key)
	{
		if ((uint)(key - 70) <= 1u || (uint)(key - 116) <= 5u || key == Key.System)
		{
			return true;
		}
		return false;
	}

	public static bool IsMouseButton(Key key)
	{
		return false;
	}
}
