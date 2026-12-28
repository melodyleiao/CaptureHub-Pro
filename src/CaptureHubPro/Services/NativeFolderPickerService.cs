using System.IO;
using System.Windows;
using CaptureHub.App.Services.Abstractions;
using Microsoft.Win32;

namespace CaptureHub.App.Services;

public sealed class NativeFolderPickerService : IFolderPickerService
{
	public string? PickFolder(string? initialDirectory)
	{
		OpenFolderDialog openFolderDialog = new OpenFolderDialog
		{
			Title = "选择 CaptureHub 媒体根目录",
			Multiselect = false
		};
		if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
		{
			openFolderDialog.InitialDirectory = initialDirectory;
		}
		if (openFolderDialog.ShowDialog(Application.Current?.MainWindow) != true)
		{
			return null;
		}
		return openFolderDialog.FolderName;
	}
}
