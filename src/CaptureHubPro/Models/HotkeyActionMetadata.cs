using System;

namespace CaptureHub.App.Models;

public static class HotkeyActionMetadata
{
	public static string GetTitle(HotkeyAction action)
	{
		return action switch
		{
			HotkeyAction.Screenshot => "全屏截图", 
			HotkeyAction.ToggleRecording => "开始 / 结束录屏", 
			HotkeyAction.TogglePause => "暂停 / 继续录屏", 
			_ => throw new ArgumentOutOfRangeException("action", action, "Unknown hotkey action."), 
		};
	}

	public static string GetDescription(HotkeyAction action)
	{
		return action switch
		{
			HotkeyAction.Screenshot => "全局触发一次全屏截图并自动保存为无损 PNG；框选截图请点击主界面的「框选截图」。", 
			HotkeyAction.ToggleRecording => "全局开始或结束录屏。默认 L+A（按住 L 再按 A）：空闲时弹出框选录屏，录制中再按一次结束并保存。", 
			HotkeyAction.TogglePause => "仅在录制或暂停状态生效；空闲时不拦截 Space。", 
			_ => throw new ArgumentOutOfRangeException("action", action, "Unknown hotkey action."), 
		};
	}
}
