using System;

namespace CaptureHub.App.Models;

public sealed record RecordingResult(string DisplayFileName, TimeSpan EffectiveDuration, string? FilePath = null, long FileSizeBytes = 0L, string? CodecSummary = null);
