using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using CaptureHub.App.Models;
using CaptureHub.App.Services.Abstractions;

namespace CaptureHub.App.Services;

public sealed class HotkeyValidationService : IHotkeyValidationService
{
	private sealed class HotkeyGestureEqualityComparer : IEqualityComparer<HotkeyGesture>
	{
		public static HotkeyGestureEqualityComparer Instance { get; } = new HotkeyGestureEqualityComparer();

		public bool Equals(HotkeyGesture? x, HotkeyGesture? y)
		{
			if ((object)x != y)
			{
				if ((object)x != null && (object)y != null && x.Key == y.Key)
				{
					return x.Modifiers == y.Modifiers;
				}
				return false;
			}
			return true;
		}

		public int GetHashCode(HotkeyGesture obj)
		{
			return HashCode.Combine(obj.Key, obj.Modifiers);
		}
	}

	private static readonly HashSet<HotkeyGesture> ReservedCombinations = new HashSet<HotkeyGesture>
	{
		new HotkeyGesture(Key.Tab, ModifierKeys.Alt),
		new HotkeyGesture(Key.Tab, ModifierKeys.Alt | ModifierKeys.Shift),
		new HotkeyGesture(Key.F4, ModifierKeys.Alt),
		new HotkeyGesture(Key.Escape, ModifierKeys.Alt),
		new HotkeyGesture(Key.Escape, ModifierKeys.Control),
		new HotkeyGesture(Key.Escape, ModifierKeys.Control | ModifierKeys.Shift),
		new HotkeyGesture(Key.Delete, ModifierKeys.Alt | ModifierKeys.Control),
		new HotkeyGesture(Key.D, ModifierKeys.Windows),
		new HotkeyGesture(Key.E, ModifierKeys.Windows),
		new HotkeyGesture(Key.I, ModifierKeys.Windows),
		new HotkeyGesture(Key.L, ModifierKeys.Windows),
		new HotkeyGesture(Key.R, ModifierKeys.Windows),
		new HotkeyGesture(Key.S, ModifierKeys.Windows),
		new HotkeyGesture(Key.Tab, ModifierKeys.Windows),
		new HotkeyGesture(Key.Snapshot, ModifierKeys.Windows),
		new HotkeyGesture(Key.S, ModifierKeys.Shift | ModifierKeys.Windows),
		new HotkeyGesture(Key.O, ModifierKeys.Control | ModifierKeys.Windows)
	};

	public HotkeyValidationResult Validate(HotkeySettings settings)
	{
		ArgumentNullException.ThrowIfNull(settings, "settings");
		Dictionary<HotkeyAction, HotkeyGesture> dictionary = new Dictionary<HotkeyAction, HotkeyGesture>
		{
			[HotkeyAction.Screenshot] = settings.Screenshot,
			[HotkeyAction.ToggleRecording] = settings.ToggleRecording,
			[HotkeyAction.TogglePause] = settings.TogglePause
		};
		Dictionary<HotkeyAction, string> errors = new Dictionary<HotkeyAction, string>();
		foreach (KeyValuePair<HotkeyAction, HotkeyGesture> item in dictionary)
		{
			item.Deconstruct(out var key, out var value);
			HotkeyAction key2 = key;
			string text = ValidateSingle(value);
			if (text != null)
			{
				errors[key2] = text;
			}
		}
		foreach (IGrouping<HotkeyGesture, KeyValuePair<HotkeyAction, HotkeyGesture>> item2 in from @group in dictionary.Where((KeyValuePair<HotkeyAction, HotkeyGesture> pair) => (object)pair.Value != null && !errors.ContainsKey(pair.Key)).GroupBy((KeyValuePair<HotkeyAction, HotkeyGesture> pair) => pair.Value, HotkeyGestureEqualityComparer.Instance)
			where @group.Count() > 1
			select @group)
		{
			List<KeyValuePair<HotkeyAction, HotkeyGesture>> list = item2.ToList();
			foreach (KeyValuePair<HotkeyAction, HotkeyGesture> member in list)
			{
				KeyValuePair<HotkeyAction, HotkeyGesture> keyValuePair = list.First((KeyValuePair<HotkeyAction, HotkeyGesture> candidate) => candidate.Key != member.Key);
				errors[member.Key] = member.Value.DisplayText + " 已被「" + HotkeyActionMetadata.GetTitle(keyValuePair.Key) + "」使用，请重新设置。";
			}
		}
		return new HotkeyValidationResult(errors);
	}

	private static string? ValidateSingle(HotkeyGesture? gesture)
	{
		if ((object)gesture == null || gesture.Key == Key.None)
		{
			return "未设置快捷键，请按下一个按键组合。";
		}
		if (gesture.Prefix != Key.None)
		{
			if (gesture.Modifiers != ModifierKeys.None)
			{
				return "两键组合不再叠加 Ctrl / Alt / Shift / Win：请直接使用类似 L+A 的两键，或改用普通组合键。";
			}
			if (gesture.Prefix == gesture.Key)
			{
				return "两键组合的两个按键需要不同。";
			}
			if (HotkeyDisplay.IsModifierOnly(gesture.Prefix))
			{
				return "两键组合的第一个键需为普通按键（例如 L）。";
			}
		}
		if (gesture.Key == Key.Escape && gesture.Modifiers == ModifierKeys.None)
		{
			return "Esc 用于取消录入，请选择其他按键。";
		}
		if (HotkeyDisplay.IsModifierOnly(gesture.Key))
		{
			return "单独按下修饰键不能作为快捷键，请再按一个主键。";
		}
		if (HotkeyDisplay.IsMouseButton(gesture.Key))
		{
			return "原型仅接受键盘快捷键。";
		}
		if (ReservedCombinations.Contains(gesture))
		{
			return gesture.DisplayText + " 是 Windows 系统保留组合，请选择其他快捷键。";
		}
		return null;
	}
}
