namespace CaptureHub.App.Services.Abstractions;

public interface IFolderPickerService
{
	string? PickFolder(string? initialDirectory);
}
