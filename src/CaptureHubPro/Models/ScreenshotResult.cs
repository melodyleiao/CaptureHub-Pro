using System;

namespace CaptureHub.App.Models;

public sealed record ScreenshotResult(string DisplayFileName, DateTimeOffset CompletedAt)
{
	public string? FilePath { get; init; }

	public int PixelWidth { get; init; }

	public int PixelHeight { get; init; }

	public long FileSizeBytes { get; init; }
}
