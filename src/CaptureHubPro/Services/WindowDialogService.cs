using System;
using System.Windows;
using CaptureHub.App.Services.Abstractions;
using CaptureHub.App.ViewModels;
using CaptureHub.App.Views;

namespace CaptureHub.App.Services;

public sealed class WindowDialogService : IDialogService
{
	private readonly ISettingsService _settingsService;

	private readonly IHotkeyValidationService _hotkeyValidator;

	private readonly IDirectoryRuleService _directoryRules;

	private readonly IFolderPickerService _folderPicker;

	private readonly Action<bool>? _visibilityChanged;

	public WindowDialogService(ISettingsService settingsService, IHotkeyValidationService hotkeyValidator, IDirectoryRuleService directoryRules, IFolderPickerService folderPicker, Action<bool>? visibilityChanged = null)
	{
		_settingsService = settingsService;
		_hotkeyValidator = hotkeyValidator;
		_directoryRules = directoryRules;
		_folderPicker = folderPicker;
		_visibilityChanged = visibilityChanged;
	}

	public bool? ShowSettings()
	{
		SettingsWindow settingsWindow = new SettingsWindow(new SettingsViewModel(_settingsService, _hotkeyValidator, _directoryRules, _folderPicker));
		Window window = Application.Current?.MainWindow;
		if (window != null && window != settingsWindow)
		{
			settingsWindow.Owner = window;
			settingsWindow.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		}
		_visibilityChanged?.Invoke(obj: true);
		try
		{
			return settingsWindow.ShowDialog();
		}
		finally
		{
			_visibilityChanged?.Invoke(obj: false);
		}
	}
}
