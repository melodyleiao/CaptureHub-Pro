namespace CaptureHub.App.Models;

/// <summary>
/// 录制画质与音频选项。所有取值在 JsonSettingsService 与设置界面双重校验。
/// </summary>
public sealed record RecordingSettings
{
    public int FrameRate { get; init; } = 30;

    public int BitrateMbps { get; init; } = 12;

    public bool CaptureSystemAudio { get; init; } = true;

    public bool CaptureMicrophone { get; init; } = false;

    public bool CaptureCursor { get; init; } = true;

    public bool PreferHardwareEncoding { get; init; } = true;

    /// <summary>录制过程中磁盘剩余空间低于该值时自动安全收尾。</summary>
    public int StorageReserveMb { get; init; } = 512;

    public static RecordingSettings Default { get; } = new();

    public string AudioSummary => (CaptureSystemAudio, CaptureMicrophone) switch
    {
        (true, true) => "系统声音 + 麦克风",
        (true, false) => "系统声音",
        (false, true) => "麦克风",
        _ => "静音"
    };

    public string Summary => $"{FrameRate} FPS · {BitrateMbps} Mbps · {AudioSummary} · {(PreferHardwareEncoding ? "硬件优先" : "软件编码")}";
}
