using System;

namespace CaptureHub.App.Services;

public sealed class SettingsLoadException : Exception
{
	public SettingsLoadException(string message, Exception innerException)
		: base(message, innerException)
	{
	}
}
