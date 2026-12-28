using System;

namespace CaptureHub.App.Services;

public sealed class ScreenshotException : Exception
{
	public ScreenshotErrorCode Code { get; }

	public ScreenshotException(ScreenshotErrorCode code, string message, Exception? innerException = null)
		: base(message, innerException)
	{
		Code = code;
	}
}
