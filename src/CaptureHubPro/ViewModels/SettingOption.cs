namespace CaptureHub.App.ViewModels;

/// <summary>供下拉框显示的可读选项。</summary>
public sealed record SettingOption<T>(T Value, string Label);
