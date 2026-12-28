using System;
using System.IO;
using System.Linq;

namespace CaptureHub.App.Models;

public static class CaptureHubPaths
{
	public const string ApplicationFolderName = "CaptureHub";

	public const string PhotosFolderName = "Photos";

	public const string VideosFolderName = "Videos";

	public static string GetDefaultMediaRoot()
	{
		string environmentVariable = Environment.GetEnvironmentVariable("CAPTUREHUB_MEDIA_ROOT");
		if (!string.IsNullOrWhiteSpace(environmentVariable))
		{
			return Path.GetFullPath(environmentVariable);
		}
		DriveInfo driveInfo = (from drive in DriveInfo.GetDrives()
			where drive.DriveType == DriveType.Fixed && drive.Name.StartsWith('D')
			select drive).OrderBy<DriveInfo, string>((DriveInfo drive) => drive.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
		if (driveInfo != null)
		{
			return Path.Combine(driveInfo.RootDirectory.FullName, "CaptureHub", "Media");
		}
		return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "CaptureHub");
	}
}
