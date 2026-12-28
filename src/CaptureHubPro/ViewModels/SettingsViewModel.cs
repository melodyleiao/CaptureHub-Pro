using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CaptureHub.App.Models;
using CaptureHub.App.Services.Abstractions;
using CaptureHub.App.ViewModels.Infrastructure;

namespace CaptureHub.App.ViewModels;

public sealed class SettingsViewModel : ObservableObject, IDisposable
{
	private readonly ISettingsService _settingsService;

	private readonly IHotkeyValidationService _hotkeyValidator;

	private readonly IDirectoryRuleService _directoryRules;

	private readonly IFolderPickerService _folderPicker;

	private HotkeySettings _draftHotkeys;

	private HotkeyAction? _activeCapture;

	private DirectoryRuleResult _directoryPreview;

	private string _directoryPath;

	private bool _isSaving;

	private string _saveStatusMessage = string.Empty;

	private NoticeKind _saveStatusKind;

	private bool _disposed;

	private int _draftFrameRate;

	private int _draftBitrateMbps;

	private int _draftStorageReserveMb;

	private bool _draftCaptureSystemAudio;

	private bool _draftCaptureMicrophone;

	private bool _draftCaptureCursor;

	private bool _draftPreferHardware;

	private ScreenshotScope _draftScreenshotScope;

	private bool _draftScreenshotCursor;

	public HotkeyItemViewModel ScreenshotHotkey { get; }

	public HotkeyItemViewModel ToggleRecordingHotkey { get; }

	public HotkeyItemViewModel TogglePauseHotkey { get; }

	public IReadOnlyList<HotkeyItemViewModel> Hotkeys { get; }

	public IReadOnlyList<SettingOption<int>> FrameRateOptions { get; } = new SettingOption<int>[]
	{
		new SettingOption<int>(15, "15 FPS · 省资源"),
		new SettingOption<int>(30, "30 FPS · 推荐"),
		new SettingOption<int>(60, "60 FPS · 高流畅")
	};

	public IReadOnlyList<SettingOption<int>> BitrateOptions { get; } = new SettingOption<int>[]
	{
		new SettingOption<int>(4, "4 Mbps · 轻量"),
		new SettingOption<int>(8, "8 Mbps · 均衡"),
		new SettingOption<int>(12, "12 Mbps · 清晰（推荐）"),
		new SettingOption<int>(20, "20 Mbps · 高画质"),
		new SettingOption<int>(30, "30 Mbps · 超清"),
		new SettingOption<int>(40, "40 Mbps · 极致")
	};

	public IReadOnlyList<SettingOption<int>> StorageReserveOptions { get; } = new SettingOption<int>[]
	{
		new SettingOption<int>(256, "256 MB"),
		new SettingOption<int>(512, "512 MB（推荐）"),
		new SettingOption<int>(1024, "1 GB"),
		new SettingOption<int>(2048, "2 GB"),
		new SettingOption<int>(4096, "4 GB")
	};

	public IReadOnlyList<SettingOption<ScreenshotScope>> ScreenshotScopeOptions { get; } = new SettingOption<ScreenshotScope>[]
	{
		new SettingOption<ScreenshotScope>(ScreenshotScope.PrimaryMonitor, "主显示器"),
		new SettingOption<ScreenshotScope>(ScreenshotScope.CursorMonitor, "光标所在显示器"),
		new SettingOption<ScreenshotScope>(ScreenshotScope.AllMonitors, "全部显示器（合并为一张）")
	};

	public int DraftFrameRate
	{
		get => _draftFrameRate;
		set { if (SetProperty(ref _draftFrameRate, value, "DraftFrameRate")) DraftOptionsChanged(); }
	}

	public int DraftBitrateMbps
	{
		get => _draftBitrateMbps;
		set { if (SetProperty(ref _draftBitrateMbps, value, "DraftBitrateMbps")) DraftOptionsChanged(); }
	}

	public int DraftStorageReserveMb
	{
		get => _draftStorageReserveMb;
		set { if (SetProperty(ref _draftStorageReserveMb, value, "DraftStorageReserveMb")) DraftOptionsChanged(); }
	}

	public bool DraftCaptureSystemAudio
	{
		get => _draftCaptureSystemAudio;
		set { if (SetProperty(ref _draftCaptureSystemAudio, value, "DraftCaptureSystemAudio")) DraftOptionsChanged(); }
	}

	public bool DraftCaptureMicrophone
	{
		get => _draftCaptureMicrophone;
		set { if (SetProperty(ref _draftCaptureMicrophone, value, "DraftCaptureMicrophone")) DraftOptionsChanged(); }
	}

	public bool DraftCaptureCursor
	{
		get => _draftCaptureCursor;
		set { if (SetProperty(ref _draftCaptureCursor, value, "DraftCaptureCursor")) DraftOptionsChanged(); }
	}

	public bool DraftPreferHardware
	{
		get => _draftPreferHardware;
		set { if (SetProperty(ref _draftPreferHardware, value, "DraftPreferHardware")) DraftOptionsChanged(); }
	}

	public ScreenshotScope DraftScreenshotScope
	{
		get => _draftScreenshotScope;
		set { if (SetProperty(ref _draftScreenshotScope, value, "DraftScreenshotScope")) DraftOptionsChanged(); }
	}

	public bool DraftScreenshotCursor
	{
		get => _draftScreenshotCursor;
		set { if (SetProperty(ref _draftScreenshotCursor, value, "DraftScreenshotCursor")) DraftOptionsChanged(); }
	}

	public string DraftRecordingSummary
	{
		get
		{
			RecordingSettings draft = BuildRecordingDraft();
			return draft.Summary + $" · 保留 {draft.StorageReserveMb} MB";
		}
	}

	public string DraftScreenshotSummary => new ScreenshotSettings { Scope = DraftScreenshotScope, CaptureCursor = DraftScreenshotCursor }.Summary;

	public string DirectoryPath
	{
		get
		{
			return _directoryPath;
		}
		set
		{
			if (SetProperty(ref _directoryPath, value ?? string.Empty, "DirectoryPath") && !_isSaving)
			{
				EvaluateDirectory();
				ClearSaveStatus();
			}
		}
	}

	public string PreviewRoot
	{
		get
		{
			if (!_directoryPreview.IsValid)
			{
				return "—";
			}
			return _directoryPreview.NormalizedRoot;
		}
	}

	public string PreviewPhotosPath
	{
		get
		{
			if (!_directoryPreview.IsValid)
			{
				return "—";
			}
			return _directoryPreview.PhotosPath;
		}
	}

	public string PreviewVideosPath
	{
		get
		{
			if (!_directoryPreview.IsValid)
			{
				return "—";
			}
			return _directoryPreview.VideosPath;
		}
	}

	public string? DirectoryError => _directoryPreview.ErrorMessage;

	public bool HasDirectoryError => !string.IsNullOrWhiteSpace(DirectoryError);

	public bool IsDirectoryValid => _directoryPreview.IsValid;

	public bool IsDirectoryPreviewVisible => _directoryPreview.IsValid;

	public bool IsCapturing
	{
		get
		{
			HotkeyAction? activeCapture = _activeCapture;
			return activeCapture.HasValue;
		}
	}

	public bool IsCapturingHintVisible => IsCapturing;

	public bool IsSaving
	{
		get
		{
			return _isSaving;
		}
		private set
		{
			if (SetProperty(ref _isSaving, value, "IsSaving"))
			{
				OnPropertyChanged("IsEditingEnabled");
				OnPropertyChanged("SaveButtonText");
				RefreshCommands();
			}
		}
	}

	public bool IsEditingEnabled
	{
		get
		{
			if (!_disposed)
			{
				return !IsSaving;
			}
			return false;
		}
	}

	public string SaveButtonText
	{
		get
		{
			if (!IsSaving)
			{
				return "保存设置";
			}
			return "正在应用…";
		}
	}

	public string SaveStatusMessage
	{
		get
		{
			return _saveStatusMessage;
		}
		private set
		{
			if (SetProperty(ref _saveStatusMessage, value, "SaveStatusMessage"))
			{
				OnPropertyChanged("HasSaveStatus");
			}
		}
	}

	public NoticeKind SaveStatusKind
	{
		get
		{
			return _saveStatusKind;
		}
		private set
		{
			SetProperty(ref _saveStatusKind, value, "SaveStatusKind");
		}
	}

	public bool HasSaveStatus => !string.IsNullOrWhiteSpace(SaveStatusMessage);

	public bool CanSave
	{
		get
		{
			if (!_disposed && !IsSaving && !IsCapturing && IsDirectoryValid && Hotkeys.All((HotkeyItemViewModel item) => !item.HasError))
			{
				return _hotkeyValidator.Validate(_draftHotkeys).IsValid;
			}
			return false;
		}
	}

	public AsyncRelayCommand SaveCommand { get; }

	public RelayCommand BrowseDirectoryCommand { get; }

	public RelayCommand ResetDefaultsCommand { get; }

	public event EventHandler? Applied;

	public SettingsViewModel(ISettingsService settingsService, IHotkeyValidationService hotkeyValidator, IDirectoryRuleService directoryRules, IFolderPickerService folderPicker)
	{
		_settingsService = settingsService ?? throw new ArgumentNullException("settingsService");
		_hotkeyValidator = hotkeyValidator ?? throw new ArgumentNullException("hotkeyValidator");
		_directoryRules = directoryRules ?? throw new ArgumentNullException("directoryRules");
		_folderPicker = folderPicker ?? throw new ArgumentNullException("folderPicker");
		AppSettings current = _settingsService.Current;
		_draftHotkeys = current.Hotkeys;
		_directoryPath = current.MediaRootPath;
		_directoryPreview = _directoryRules.Evaluate(_directoryPath);
		LoadDraftOptions(current);
		ScreenshotHotkey = new HotkeyItemViewModel(HotkeyAction.Screenshot, _draftHotkeys.Screenshot, ToggleCapture);
		ToggleRecordingHotkey = new HotkeyItemViewModel(HotkeyAction.ToggleRecording, _draftHotkeys.ToggleRecording, ToggleCapture);
		TogglePauseHotkey = new HotkeyItemViewModel(HotkeyAction.TogglePause, _draftHotkeys.TogglePause, ToggleCapture);
		Hotkeys = new HotkeyItemViewModel[3] { ScreenshotHotkey, ToggleRecordingHotkey, TogglePauseHotkey };
		SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave, ReportUnexpectedSaveError);
		BrowseDirectoryCommand = new RelayCommand(BrowseDirectory, () => !_disposed && !IsSaving);
		ResetDefaultsCommand = new RelayCommand(ResetDefaults, () => !_disposed && !IsSaving);
	}

	public void ToggleCapture(HotkeyAction action)
	{
		if (_disposed || IsSaving)
		{
			return;
		}
		if (_activeCapture == action)
		{
			CancelCapture();
			return;
		}
		HotkeyAction? activeCapture = _activeCapture;
		if (activeCapture.HasValue)
		{
			RestoreCapturedItem();
		}
		ClearSaveStatus();
		_activeCapture = action;
		GetItem(action).IsCapturing = true;
		RaiseCaptureStateChanged();
	}

	public bool HandleCaptureKey(Key key, ModifierKeys modifiers)
	{
		if (!_disposed)
		{
			HotkeyAction? activeCapture = _activeCapture;
			if (activeCapture.HasValue)
			{
				HotkeyAction valueOrDefault = activeCapture.GetValueOrDefault();
				switch (key)
				{
				case Key.None:
					return false;
				case Key.Escape:
					if (modifiers == ModifierKeys.None)
					{
						CancelCapture();
						return true;
					}
					break;
				}
				if (HotkeyDisplay.IsModifierOnly(key))
				{
					return true;
				}
				HotkeyGesture gesture = new HotkeyGesture(key, modifiers);
				HotkeyItemViewModel item = GetItem(valueOrDefault);
				HotkeySettings hotkeySettings = _draftHotkeys.With(valueOrDefault, gesture);
				HotkeyValidationResult hotkeyValidationResult = _hotkeyValidator.Validate(hotkeySettings);
				item.Gesture = gesture;
				if (hotkeyValidationResult.Errors.TryGetValue(valueOrDefault, out string value))
				{
					item.Error = value;
					RefreshCommands();
					return true;
				}
				item.Error = null;
				_draftHotkeys = hotkeySettings;
				_activeCapture = null;
				item.IsCapturing = false;
				ClearSaveStatus();
				RaiseCaptureStateChanged();
				return true;
			}
		}
		return false;
	}

	public void CancelCapture()
	{
		HotkeyAction? activeCapture = _activeCapture;
		if (activeCapture.HasValue)
		{
			RestoreCapturedItem();
			RaiseCaptureStateChanged();
		}
	}

	public void CancelPendingOperations()
	{
		SaveCommand.Cancel();
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			HotkeyAction? activeCapture = _activeCapture;
			if (activeCapture.HasValue)
			{
				RestoreCapturedItem();
			}
			_disposed = true;
			SaveCommand.Cancel();
			OnPropertyChanged("IsEditingEnabled");
			RaiseCaptureStateChanged();
		}
	}

	private async Task SaveAsync(CancellationToken cancellationToken)
	{
		if (!CanSave)
		{
			return;
		}
		IsSaving = true;
		SaveStatusKind = NoticeKind.Info;
		SaveStatusMessage = "正在保存并应用设置…";
		bool applied = false;
		try
		{
			HotkeyValidationResult hotkeyValidationResult = _hotkeyValidator.Validate(_draftHotkeys);
			if (!hotkeyValidationResult.IsValid)
			{
				ApplyErrors(hotkeyValidationResult);
				SaveStatusKind = NoticeKind.Error;
				SaveStatusMessage = "快捷键仍有冲突或无效项，请修正后再保存。";
				return;
			}
			DirectoryRuleResult directory = _directoryRules.Evaluate(_directoryPath);
			if (!directory.IsValid)
			{
				ApplyDirectoryPreview(directory);
				SaveStatusKind = NoticeKind.Error;
				SaveStatusMessage = directory.ErrorMessage ?? "保存位置无效，请修正后再保存。";
				return;
			}
			AppSettings settings = new AppSettings(_draftHotkeys, directory.NormalizedRoot)
			{
				Recording = BuildRecordingDraft(),
				Screenshot = new ScreenshotSettings { Scope = DraftScreenshotScope, CaptureCursor = DraftScreenshotCursor }
			};
			await _settingsService.SaveAsync(settings, cancellationToken);
			ApplyDirectoryPreview(directory);
			SetDirectoryText(directory.NormalizedRoot);
			SaveStatusKind = NoticeKind.Success;
			SaveStatusMessage = "设置已保存并立即生效。";
			applied = true;
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			if (!_disposed)
			{
				SaveStatusKind = NoticeKind.Info;
				SaveStatusMessage = "已取消应用，原设置保持不变。";
			}
			throw;
		}
		catch (Exception exception)
		{
			ReportUnexpectedSaveError(exception);
		}
		finally
		{
			IsSaving = false;
		}
		if (applied)
		{
			this.Applied?.Invoke(this, EventArgs.Empty);
		}
	}

	private void BrowseDirectory()
	{
		if (_disposed || IsSaving)
		{
			return;
		}
		CancelCapture();
		try
		{
			string initialDirectory = (IsDirectoryValid ? PreviewRoot : null);
			string text = _folderPicker.PickFolder(initialDirectory);
			if (text != null)
			{
				DirectoryPath = text;
				SaveStatusKind = NoticeKind.Info;
				SaveStatusMessage = "已选择文件夹，尚未应用。点击「保存设置」后生效。";
			}
		}
		catch (Exception exception)
		{
			ReportUnexpectedSaveError(exception);
		}
	}

	private void ResetDefaults()
	{
		if (_disposed || IsSaving)
		{
			return;
		}
		HotkeyAction? activeCapture = _activeCapture;
		if (activeCapture.HasValue)
		{
			RestoreCapturedItem();
			RaiseCaptureStateChanged();
		}
		_draftHotkeys = HotkeySettings.Default;
		foreach (HotkeyItemViewModel hotkey in Hotkeys)
		{
			hotkey.Gesture = _draftHotkeys.Get(hotkey.Action);
			hotkey.Error = null;
		}
		ResetOptionDrafts();
		SetDirectoryText(CaptureHubPaths.GetDefaultMediaRoot());
		ApplyDirectoryPreview(_directoryRules.Evaluate(_directoryPath));
		SaveStatusKind = NoticeKind.Info;
		SaveStatusMessage = "已载入默认值，尚未应用。点击「保存设置」生效。";
		RefreshCommands();
	}

	private void LoadDraftOptions(AppSettings current)
	{
		RecordingSettings recording = current.Recording ?? RecordingSettings.Default;
		ScreenshotSettings screenshot = current.Screenshot ?? ScreenshotSettings.Default;
		_draftFrameRate = recording.FrameRate;
		_draftBitrateMbps = recording.BitrateMbps;
		_draftStorageReserveMb = recording.StorageReserveMb;
		_draftCaptureSystemAudio = recording.CaptureSystemAudio;
		_draftCaptureMicrophone = recording.CaptureMicrophone;
		_draftCaptureCursor = recording.CaptureCursor;
		_draftPreferHardware = recording.PreferHardwareEncoding;
		_draftScreenshotScope = screenshot.Scope;
		_draftScreenshotCursor = screenshot.CaptureCursor;
	}

	private RecordingSettings BuildRecordingDraft()
	{
		return new RecordingSettings
		{
			FrameRate = DraftFrameRate,
			BitrateMbps = DraftBitrateMbps,
			StorageReserveMb = DraftStorageReserveMb,
			CaptureSystemAudio = DraftCaptureSystemAudio,
			CaptureMicrophone = DraftCaptureMicrophone,
			CaptureCursor = DraftCaptureCursor,
			PreferHardwareEncoding = DraftPreferHardware
		};
	}

	private void ResetOptionDrafts()
	{
		RecordingSettings recording = RecordingSettings.Default;
		ScreenshotSettings screenshot = ScreenshotSettings.Default;
		_draftFrameRate = recording.FrameRate;
		_draftBitrateMbps = recording.BitrateMbps;
		_draftStorageReserveMb = recording.StorageReserveMb;
		_draftCaptureSystemAudio = recording.CaptureSystemAudio;
		_draftCaptureMicrophone = recording.CaptureMicrophone;
		_draftCaptureCursor = recording.CaptureCursor;
		_draftPreferHardware = recording.PreferHardwareEncoding;
		_draftScreenshotScope = screenshot.Scope;
		_draftScreenshotCursor = screenshot.CaptureCursor;
		foreach (string name in new[] { "DraftFrameRate", "DraftBitrateMbps", "DraftStorageReserveMb", "DraftCaptureSystemAudio", "DraftCaptureMicrophone", "DraftCaptureCursor", "DraftPreferHardware", "DraftScreenshotScope", "DraftScreenshotCursor" })
		{
			OnPropertyChanged(name);
		}
		DraftOptionsChanged();
	}

	private void DraftOptionsChanged()
	{
		OnPropertyChanged("DraftRecordingSummary");
		OnPropertyChanged("DraftScreenshotSummary");
		if (!_isSaving)
		{
			ClearSaveStatus();
		}
	}

	private void EvaluateDirectory()
	{
		ApplyDirectoryPreview(_directoryRules.Evaluate(_directoryPath));
	}

	private void ApplyDirectoryPreview(DirectoryRuleResult result)
	{
		_directoryPreview = result;
		OnPropertyChanged("PreviewRoot");
		OnPropertyChanged("PreviewPhotosPath");
		OnPropertyChanged("PreviewVideosPath");
		OnPropertyChanged("DirectoryError");
		OnPropertyChanged("HasDirectoryError");
		OnPropertyChanged("IsDirectoryValid");
		OnPropertyChanged("IsDirectoryPreviewVisible");
		RefreshCommands();
	}

	private void SetDirectoryText(string path)
	{
		_directoryPath = path;
		OnPropertyChanged("DirectoryPath");
	}

	private void RestoreCapturedItem()
	{
		HotkeyAction? activeCapture = _activeCapture;
		if (activeCapture.HasValue)
		{
			HotkeyAction valueOrDefault = activeCapture.GetValueOrDefault();
			HotkeyItemViewModel item = GetItem(valueOrDefault);
			item.Gesture = _draftHotkeys.Get(valueOrDefault);
			item.Error = null;
			item.IsCapturing = false;
			_activeCapture = null;
			RefreshCommands();
		}
	}

	private void ApplyErrors(HotkeyValidationResult validation)
	{
		foreach (HotkeyItemViewModel hotkey in Hotkeys)
		{
			hotkey.Error = validation.Errors.GetValueOrDefault(hotkey.Action);
		}
	}

	private HotkeyItemViewModel GetItem(HotkeyAction action)
	{
		return action switch
		{
			HotkeyAction.Screenshot => ScreenshotHotkey, 
			HotkeyAction.ToggleRecording => ToggleRecordingHotkey, 
			HotkeyAction.TogglePause => TogglePauseHotkey, 
			_ => throw new ArgumentOutOfRangeException("action", action, "Unknown hotkey action."), 
		};
	}

	private void RaiseCaptureStateChanged()
	{
		OnPropertyChanged("IsCapturing");
		OnPropertyChanged("IsCapturingHintVisible");
		RefreshCommands();
	}

	private void RefreshCommands()
	{
		OnPropertyChanged("CanSave");
		SaveCommand.RaiseCanExecuteChanged();
		BrowseDirectoryCommand.RaiseCanExecuteChanged();
		ResetDefaultsCommand.RaiseCanExecuteChanged();
	}

	private void ReportUnexpectedSaveError(Exception exception)
	{
		if (!_disposed)
		{
			SaveStatusKind = NoticeKind.Error;
			SaveStatusMessage = "应用设置未完成：" + exception.Message;
		}
	}

	private void ClearSaveStatus()
	{
		SaveStatusMessage = string.Empty;
	}
}
