using System.Collections.Generic;

namespace CaptureHub.App.Services;

public sealed record Mp4Inspection(bool IsValid, string? ErrorMessage, IReadOnlyList<string> VideoCodecs, IReadOnlyList<string> AudioCodecs, int Width, int Height);
