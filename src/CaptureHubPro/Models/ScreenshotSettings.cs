namespace CaptureHub.App.Models;

public enum ScreenshotScope
{
    PrimaryMonitor = 0,
    CursorMonitor = 1,
    AllMonitors = 2
}

/// <summary>截图范围与光标选项。</summary>
public sealed record ScreenshotSettings
{
    public ScreenshotScope Scope { get; init; } = ScreenshotScope.PrimaryMonitor;

    public bool CaptureCursor { get; init; } = true;

    public static ScreenshotSettings Default { get; } = new();

    public string ScopeLabel => Scope switch
    {
        ScreenshotScope.PrimaryMonitor => "主显示器",
        ScreenshotScope.CursorMonitor => "光标所在显示器",
        ScreenshotScope.AllMonitors => "全部显示器",
        _ => "主显示器"
    };

    public string Summary => $"{ScopeLabel} · {(CaptureCursor ? "包含光标" : "不含光标")} · PNG 无损";
}
