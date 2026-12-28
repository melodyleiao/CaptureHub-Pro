using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CaptureHub.App.Models;
using CaptureHub.App.Services;
using CaptureHub.App.Services.Abstractions;
using CaptureHub.App.ViewModels.Infrastructure;

namespace CaptureHub.App.ViewModels;

public sealed class MainViewModel : ObservableObject, IDisposable
{
	private readonly IRecordingService _recordingService;

	private readonly IScreenshotService _screenshotService;

	private readonly ISettingsService _settingsService;

	private readonly IDialogService _dialogService;

	private readonly IUiDispatcher _dispatcher;

	private readonly IRegionCaptureService? _regionService;

	private RecordingSnapshot _snapshot;

	private AppSettings _settings;

	private bool _isScreenshotBusy;

	private bool _isSelectingRecordingRegion;

	private string _noticeMessage = string.Empty;

	private NoticeKind _noticeKind;

	private bool _disposed;

	public RecordingSnapshot Snapshot => _snapshot;

	public bool IsSimulation => _recordingService.IsSimulation;

	public string ElapsedLabel
	{
		get
		{
			if (!IsSimulation)
			{
				return "已录制时长";
			}
			return "模拟有效时长";
		}
	}

	public string FooterText
	{
		get
		{
			if (!IsSimulation)
			{
				return "CaptureHub Pro 2.1 · 本地运行";
			}
			return "阶段 3 · 真实截图 / 录屏模拟";
		}
	}

	public string SimulationBadgeText
	{
		get
		{
			if (!IsSimulation)
			{
				return (_settings.Recording ?? RecordingSettings.Default).Summary;
			}
			return "录屏为界面模拟 · 仅截图写盘";
		}
	}

	public RecordingState RecordingState => Snapshot.State;

	public bool IsIdle => RecordingState == RecordingState.Idle;

	public bool IsRecording => RecordingState == RecordingState.Recording;

	public bool IsPaused => RecordingState == RecordingState.Paused;

	public bool IsFinishing => RecordingState == RecordingState.Finishing;

	public bool IsFailed => RecordingState == RecordingState.Failed;

	public bool IsSessionActive => Snapshot.IsSessionActive;

	public string RecordingStateLabel => Snapshot.StateLabel;

	public string ElapsedText => FormatElapsed(Snapshot.Elapsed);

	public string RecordingStatusDetail => RecordingState switch
	{
		RecordingState.Idle => IsSimulation ? ("等待开始 · 按 " + PauseHotkeyText + " 仅在录制时暂停") : $"待机 · 按 {_settings.Hotkeys.ToggleRecording.DisplayText} 框选录屏，或点「全屏录屏」直接录制；{PauseHotkeyText} 仅录制中暂停 / 继续", 
		RecordingState.Recording => IsSimulation ? ("模拟计时中 · " + PauseHotkeyText + " 可暂停，暂停期间不累计时长") : ("正在录制 · " + (_settings.Recording ?? RecordingSettings.Default).AudioSummary + " · " + PauseHotkeyText + " 暂停，关闭窗口不影响录制"), 
		RecordingState.Paused => IsSimulation ? "已暂停 · 模拟计时与录制状态已冻结" : ("已暂停 · 画面与系统声音暂停写入，按 " + PauseHotkeyText + " 或点击继续"), 
		RecordingState.Finishing => IsSimulation ? "正在模拟封装、写入与完整性检查，请稍候…" : "正在封装 MP4、写入并检查视频，请稍候…", 
		RecordingState.Failed => Snapshot.ErrorMessage ?? (IsSimulation ? "模拟编码异常，未生成文件。" : "录制失败，请查看提示后重试。"), 
		_ => string.Empty, 
	};

	public string RecordButtonText
	{
		get
		{
			switch (RecordingState)
			{
			case RecordingState.Idle:
				return "开始录制";
			case RecordingState.Recording:
			case RecordingState.Paused:
				return "结束并保存";
			case RecordingState.Finishing:
				return "正在结束和保存…";
			case RecordingState.Failed:
				return "重新开始";
			default:
				return string.Empty;
			}
		}
	}

	public string PauseButtonText
	{
		get
		{
			if (!IsPaused)
			{
				return "暂停录制";
			}
			return "继续录制";
		}
	}

	public bool IsPauseButtonVisible
	{
		get
		{
			if (!IsRecording)
			{
				return IsPaused;
			}
			return true;
		}
	}

	public bool IsSimulateFailureButtonVisible
	{
		get
		{
			if (IsSimulation)
			{
				if (!IsRecording)
				{
					return IsPaused;
				}
				return true;
			}
			return false;
		}
	}

	public bool IsResetFailedButtonVisible => IsFailed;

	public bool IsRegionRecordButtonVisible => IsIdle || IsFailed;

	public string RegionScreenshotButtonText => IsScreenshotBusy ? "框选中…" : "框选截图";

	public string RecordingHotkeyHint => "快捷键：" + _settings.Hotkeys.ToggleRecording.DisplayText + " · 空闲时框选，录制中结束保存";

	public string ScreenshotHotkeyText => "快捷键：" + _settings.Hotkeys.Screenshot.DisplayText;

	public string RecordingHotkeyText => "快捷键：" + _settings.Hotkeys.ToggleRecording.DisplayText;

	public string PauseHotkeyText => _settings.Hotkeys.TogglePause.DisplayText;

	public string SavedMediaRootPath => _settings.MediaRootPath;

	public bool IsScreenshotBusy
	{
		get
		{
			return _isScreenshotBusy;
		}
		private set
		{
			if (SetProperty(ref _isScreenshotBusy, value, "IsScreenshotBusy"))
			{
				OnPropertyChanged("ScreenshotButtonText");
				OnPropertyChanged("RegionScreenshotButtonText");
				ScreenshotCommand.RaiseCanExecuteChanged();
				CaptureRegionCommand.RaiseCanExecuteChanged();
			}
		}
	}

	public string ScreenshotButtonText
	{
		get
		{
			if (!IsScreenshotBusy)
			{
				return "立即截图";
			}
			return "截图中…";
		}
	}

	public string NoticeMessage
	{
		get
		{
			return _noticeMessage;
		}
		private set
		{
			if (SetProperty(ref _noticeMessage, value, "NoticeMessage"))
			{
				OnPropertyChanged("HasNotice");
			}
		}
	}

	public NoticeKind NoticeKind
	{
		get
		{
			return _noticeKind;
		}
		private set
		{
			SetProperty(ref _noticeKind, value, "NoticeKind");
		}
	}

	public bool HasNotice => !string.IsNullOrWhiteSpace(NoticeMessage);

	public AsyncRelayCommand ScreenshotCommand { get; }

	public AsyncRelayCommand CaptureRegionCommand { get; }

	public AsyncRelayCommand ToggleRecordingCommand { get; }

	public AsyncRelayCommand RegionRecordingCommand { get; }

	public AsyncRelayCommand TogglePauseCommand { get; }

	public AsyncRelayCommand SimulateFailureCommand { get; }

	public AsyncRelayCommand ResetRecordingCommand { get; }

	public RelayCommand OpenSettingsCommand { get; }

	public RelayCommand OpenPhotosCommand { get; }

	public RelayCommand OpenVideosCommand { get; }

	public RelayCommand DismissNoticeCommand { get; }

	public event EventHandler<NoticeRaisedEventArgs>? NoticeRaised;

	public MainViewModel(IRecordingService recordingService, IScreenshotService screenshotService, ISettingsService settingsService, IDialogService dialogService, IUiDispatcher dispatcher, IRegionCaptureService? regionService = null)
	{
		_recordingService = recordingService ?? throw new ArgumentNullException("recordingService");
		_screenshotService = screenshotService ?? throw new ArgumentNullException("screenshotService");
		_settingsService = settingsService ?? throw new ArgumentNullException("settingsService");
		_dialogService = dialogService ?? throw new ArgumentNullException("dialogService");
		_dispatcher = dispatcher ?? throw new ArgumentNullException("dispatcher");
		_regionService = regionService;
		_snapshot = _recordingService.Snapshot;
		_settings = _settingsService.Current;
		ScreenshotCommand = new AsyncRelayCommand(ScreenshotAsync, CanCapture, delegate(Exception exception)
		{
			ReportUnexpected("截图", exception);
		});
		CaptureRegionCommand = new AsyncRelayCommand(CaptureRegionAsync, CanCapture, delegate(Exception exception)
		{
			ReportUnexpected("框选截图", exception);
		});
		RegionRecordingCommand = new AsyncRelayCommand(SelectRegionRecordingAsync, CanSelectRegionRecording, delegate(Exception exception)
		{
			ReportUnexpected("框选录屏", exception);
		});
		ToggleRecordingCommand = new AsyncRelayCommand(ToggleRecordingAsync, CanToggleRecording, delegate(Exception exception)
		{
			ReportUnexpected("录屏", exception);
		});
		TogglePauseCommand = new AsyncRelayCommand(TogglePauseAsync, CanTogglePause, delegate(Exception exception)
		{
			ReportUnexpected("暂停或继续录屏", exception);
		});
		SimulateFailureCommand = new AsyncRelayCommand(SimulateFailureAsync, CanSimulateFailure, delegate(Exception exception)
		{
			ReportUnexpected("异常模拟", exception);
		});
		ResetRecordingCommand = new AsyncRelayCommand(ResetRecordingAsync, CanReset, delegate(Exception exception)
		{
			ReportUnexpected("状态重置", exception);
		});
		OpenSettingsCommand = new RelayCommand(OpenSettings);
		OpenPhotosCommand = new RelayCommand(OpenPhotos);
		OpenVideosCommand = new RelayCommand(OpenVideos);
		DismissNoticeCommand = new RelayCommand(delegate
		{
			NoticeMessage = string.Empty;
		});
		_recordingService.SnapshotChanged += OnRecordingSnapshotChanged;
		_settingsService.SettingsChanged += OnSettingsChanged;
	}

	public void ShowExternalNotice(string message, NoticeKind kind)
	{
		if (!_disposed)
		{
			SetNotice(message, kind);
		}
	}

	public bool HandleWindowKey(Key key, ModifierKeys modifiers)
	{
		if (_disposed || !IsSimulation)
		{
			return false;
		}
		HotkeyGesture hotkeyGesture = new HotkeyGesture(key, modifiers);
		if (hotkeyGesture == _settings.Hotkeys.Screenshot)
		{
			return TryExecute(ScreenshotCommand);
		}
		if (hotkeyGesture == _settings.Hotkeys.ToggleRecording)
		{
			return TryExecute(ToggleRecordingCommand);
		}
		if (hotkeyGesture == _settings.Hotkeys.TogglePause && IsSessionActive)
		{
			return TryExecute(TogglePauseCommand);
		}
		return false;
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			_recordingService.SnapshotChanged -= OnRecordingSnapshotChanged;
			_settingsService.SettingsChanged -= OnSettingsChanged;
			ScreenshotCommand.Cancel();
			CaptureRegionCommand.Cancel();
			ToggleRecordingCommand.Cancel();
			RegionRecordingCommand.Cancel();
			TogglePauseCommand.Cancel();
			SimulateFailureCommand.Cancel();
			ResetRecordingCommand.Cancel();
		}
	}

	public void HandleGlobalHotkey(HotkeyAction action)
	{
		_dispatcher.Post(delegate
		{
			if (!_disposed)
			{
				AsyncRelayCommand asyncRelayCommand;
				switch (action)
				{
				case HotkeyAction.Screenshot:
					asyncRelayCommand = ScreenshotCommand;
					break;
				case HotkeyAction.ToggleRecording:
					// V2.1：空闲（或失败待重录）时按录屏键弹出框选录屏；录制/暂停中再按一次结束并保存。
					asyncRelayCommand = ((IsIdle || IsFailed) ? RegionRecordingCommand : ToggleRecordingCommand);
					break;
				case HotkeyAction.TogglePause:
					if (IsSessionActive)
					{
						asyncRelayCommand = TogglePauseCommand;
						break;
					}
					goto default;
				default:
					asyncRelayCommand = null;
					break;
				}
				AsyncRelayCommand asyncRelayCommand2 = asyncRelayCommand;
				if (asyncRelayCommand2 != null)
				{
					TryExecute(asyncRelayCommand2);
				}
			}
		});
	}

	public Task ToggleRecordingFromExternalAsync()
	{
		TaskCompletionSource completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		_dispatcher.Post(async delegate
		{
			try
			{
				if (!_disposed)
				{
					await ToggleRecordingCommand.ExecuteAsync();
				}
				completion.TrySetResult();
			}
			catch (Exception exception)
			{
				completion.TrySetException(exception);
			}
		});
		return completion.Task;
	}

	public async Task FinishForExitAsync()
	{
		if (!_disposed && !IsSimulation)
		{
			Stopwatch deadline = Stopwatch.StartNew();
			while (ToggleRecordingCommand.IsExecuting && (IsIdle || IsFailed) && deadline.Elapsed < TimeSpan.FromSeconds(32L))
			{
				await Task.Delay(100);
			}
			if (IsRecording || IsPaused)
			{
				await ToggleRecordingCommand.ExecuteAsync();
			}
			while ((ToggleRecordingCommand.IsExecuting || IsFinishing) && deadline.Elapsed < TimeSpan.FromSeconds(65L))
			{
				await Task.Delay(100);
			}
		}
	}

	private static bool TryExecute(ICommand command)
	{
		if (!command.CanExecute(null))
		{
			return false;
		}
		command.Execute(null);
		return true;
	}

	private bool CanCapture()
	{
		if (!_disposed)
		{
			return !IsScreenshotBusy;
		}
		return false;
	}

	private bool CanToggleRecording()
	{
		bool flag = !_disposed;
		if (flag)
		{
			RecordingState recordingState = RecordingState;
			bool flag2 = (((uint)recordingState <= 2u || recordingState == RecordingState.Failed) ? true : false);
			flag = flag2;
		}
		return flag;
	}

	private bool CanTogglePause()
	{
		if (!_disposed)
		{
			return IsSessionActive;
		}
		return false;
	}

	private bool CanSimulateFailure()
	{
		if (!_disposed)
		{
			return IsSessionActive;
		}
		return false;
	}

	private bool CanReset()
	{
		if (!_disposed)
		{
			return IsFailed;
		}
		return false;
	}

	private async Task ScreenshotAsync(CancellationToken cancellationToken)
	{
		IsScreenshotBusy = true;
		try
		{
			ScreenshotResult screenshotResult = await _screenshotService.CaptureAsync(cancellationToken);
			SetNotice($"截图已保存 · {screenshotResult.FilePath ?? screenshotResult.DisplayFileName} · {screenshotResult.PixelWidth}×{screenshotResult.PixelHeight} · {FormatFileSize(screenshotResult.FileSizeBytes)}", NoticeKind.Success);
		}
		catch (ScreenshotException ex)
		{
			SetNotice("截图失败 · " + ex.Message, NoticeKind.Error);
		}
		finally
		{
			IsScreenshotBusy = false;
		}
	}

	private bool CanSelectRegionRecording()
	{
		if (_disposed || _regionService == null)
		{
			return false;
		}
		RecordingState state = RecordingState;
		return !_isSelectingRecordingRegion && (state == RecordingState.Idle || state == RecordingState.Failed);
	}

	private async Task CaptureRegionAsync(CancellationToken cancellationToken)
	{
		IsScreenshotBusy = true;
		try
		{
			ScreenshotResult? screenshotResult = await _screenshotService.CaptureRegionInteractiveAsync(cancellationToken);
			if (screenshotResult == null)
			{
				SetNotice("已取消框选截图，未生成文件。", NoticeKind.Info);
			}
			else
			{
				SetNotice($"选区截图已保存 · {screenshotResult.FilePath ?? screenshotResult.DisplayFileName} · {screenshotResult.PixelWidth}×{screenshotResult.PixelHeight} · {FormatFileSize(screenshotResult.FileSizeBytes)}", NoticeKind.Success);
			}
		}
		catch (ScreenshotException ex)
		{
			SetNotice("框选截图失败 · " + ex.Message, NoticeKind.Error);
		}
		finally
		{
			IsScreenshotBusy = false;
		}
	}

	private async Task SelectRegionRecordingAsync(CancellationToken cancellationToken)
	{
		IRegionCaptureService regionService = _regionService ?? throw new RecordingException("框选服务未初始化，无法框选录屏。");
		if (!(IsIdle || IsFailed))
		{
			return;
		}
		_isSelectingRecordingRegion = true;
		RegionRecordingCommand.RaiseCanExecuteChanged();
		try
		{
			RecordingSettings options = _settingsService.Current.Recording ?? RecordingSettings.Default;
			RegionSelection? selection = await regionService.SelectAsync(RegionSelectionPurpose.Recording, options.CaptureCursor, cancellationToken);
			if (selection == null)
			{
				SetNotice("已取消框选录屏，未开始录制。", NoticeKind.Info);
				return;
			}
			CaptureRegion area = selection.PhysicalRegion;
			await _recordingService.StartRegionAsync(area, cancellationToken);
			if (RecordingState == RecordingState.Recording)
			{
				string joinKey = _settings.Hotkeys.ToggleRecording.DisplayText;
				string pauseKey = _settings.Hotkeys.TogglePause.DisplayText;
				SetNotice($"选区录屏已开始 · {area.Width}×{area.Height} · {options.AudioSummary}。按 {joinKey} 或点「结束并保存」结束，按 {pauseKey} 暂停 / 继续。", NoticeKind.Info);
			}
			else if (RecordingState == RecordingState.Failed)
			{
				SetNotice("选区录屏失败 · " + (Snapshot.ErrorMessage ?? "未能初始化选区录制。"), NoticeKind.Error);
			}
		}
		catch (RecordingException ex)
		{
			SetNotice("选区录屏失败 · " + ex.Message, NoticeKind.Error);
		}
		finally
		{
			_isSelectingRecordingRegion = false;
			RegionRecordingCommand.RaiseCanExecuteChanged();
		}
	}

	private static string FormatFileSize(long bytes)
	{
		if (bytes < 1048576)
		{
			if (bytes >= 1024)
			{
				return $"{(double)bytes / 1024.0:0.0} KB";
			}
			return $"{bytes} 字节";
		}
		return $"{(double)bytes / 1048576.0:0.00} MB";
	}

	private async Task ToggleRecordingAsync(CancellationToken cancellationToken)
	{
		if (!IsSimulation)
		{
			await ToggleRealRecordingAsync(cancellationToken);
			return;
		}
		switch (RecordingState)
		{
		case RecordingState.Idle:
		case RecordingState.Failed:
			await _recordingService.StartAsync(cancellationToken);
			SetNotice("模拟录制已开始 · 窗口内按 " + _settings.Hotkeys.ToggleRecording.DisplayText + " 或点击「结束并保存」结束。未采集屏幕、系统声音或文件。", NoticeKind.Info);
			break;
		case RecordingState.Recording:
		case RecordingState.Paused:
		{
			RecordingResult recordingResult = await _recordingService.StopAsync(cancellationToken);
			SetNotice($"模拟录屏已结束 · 已走完封装检查流程，返回 {recordingResult.DisplayFileName}（有效时长 {FormatElapsed(recordingResult.EffectiveDuration)}）。未生成真实视频。", NoticeKind.Info);
			break;
		}
		case RecordingState.Finishing:
			break;
		}
	}

	private async Task ToggleRealRecordingAsync(CancellationToken cancellationToken)
	{
		string joinKey = _settings.Hotkeys.ToggleRecording.DisplayText;
		string pauseKey = _settings.Hotkeys.TogglePause.DisplayText;
		try
		{
			RecordingState recordingState = RecordingState;
			if ((recordingState == RecordingState.Idle || recordingState == RecordingState.Failed) ? true : false)
			{
				await _recordingService.StartAsync(cancellationToken);
				if (RecordingState == RecordingState.Recording)
				{
					string audioSummary = (_settings.Recording ?? RecordingSettings.Default).AudioSummary;
					SetNotice($"录屏已开始 · 正在录制主显示器全屏（{audioSummary}）。按 {joinKey} 结束并保存，按 {pauseKey} 暂停 / 继续。", NoticeKind.Info);
				}
				else if (RecordingState == RecordingState.Failed)
				{
					SetNotice("录屏失败 · " + (Snapshot.ErrorMessage ?? "未能初始化录制。"), NoticeKind.Error);
				}
				return;
			}
			recordingState = RecordingState;
			if ((uint)(recordingState - 1) <= 1u)
			{
				RecordingResult recordingResult = await _recordingService.StopAsync(cancellationToken);
				string value = (string.IsNullOrWhiteSpace(recordingResult.CodecSummary) ? string.Empty : (" · " + recordingResult.CodecSummary));
				string value2 = ((recordingResult.FileSizeBytes > 0) ? (" · " + FormatFileSize(recordingResult.FileSizeBytes)) : string.Empty);
				SetNotice($"录屏已保存 · {recordingResult.FilePath ?? recordingResult.DisplayFileName} · {FormatElapsed(recordingResult.EffectiveDuration)}{value2}{value}", NoticeKind.Success);
			}
		}
		catch (RecordingException ex)
		{
			SetNotice("录制失败 · " + ex.Message, NoticeKind.Error);
		}
	}

	private async Task TogglePauseAsync(CancellationToken cancellationToken)
	{
		if (!IsSimulation)
		{
			try
			{
				if (RecordingState == RecordingState.Recording)
				{
					await _recordingService.PauseAsync(cancellationToken);
					SetNotice("录制已暂停 · 按 " + PauseHotkeyText + " 或点击「继续录制」恢复。", NoticeKind.Info);
				}
				else if (RecordingState == RecordingState.Paused)
				{
					await _recordingService.ResumeAsync(cancellationToken);
					SetNotice("录制已继续 · 有效时长从暂停位置累计。", NoticeKind.Info);
				}
				return;
			}
			catch (RecordingException ex)
			{
				SetNotice("录制失败 · " + ex.Message, NoticeKind.Error);
				return;
			}
		}
		if (RecordingState == RecordingState.Recording)
		{
			await _recordingService.PauseAsync(cancellationToken);
			SetNotice("模拟录制已暂停 · 按 " + PauseHotkeyText + " 或点击「继续录制」恢复；暂停期间不计入有效时长。", NoticeKind.Info);
		}
		else if (RecordingState == RecordingState.Paused)
		{
			await _recordingService.ResumeAsync(cancellationToken);
			SetNotice("模拟录制已继续 · 有效时长从暂停位置继续累计。", NoticeKind.Info);
		}
	}

	private async Task SimulateFailureAsync(CancellationToken cancellationToken)
	{
		if (IsSimulation)
		{
			await _recordingService.FailAsync("模拟编码异常：编码器输出中断，未生成文件。", cancellationToken);
			SetNotice("已进入「录制失败」状态 · 这是原型异常演示，没有真实编码器参与。", NoticeKind.Error);
		}
	}

	private async Task ResetRecordingAsync(CancellationToken cancellationToken)
	{
		if (!IsSimulation)
		{
			await _recordingService.ResetAsync(cancellationToken);
			SetNotice("已返回未录制状态，可重新开始录屏。", NoticeKind.Info);
		}
		else
		{
			await _recordingService.ResetAsync(cancellationToken);
			SetNotice("已清除失败状态并返回「未录制」，可重新开始模拟录制。", NoticeKind.Info);
		}
	}

	private void OpenSettings()
	{
		if (_disposed)
		{
			return;
		}
		try
		{
			_dialogService.ShowSettings();
		}
		catch (Exception ex) when (((ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
		{
			SetNotice("打开设置界面未完成：" + ex.Message, NoticeKind.Error);
		}
	}

	private void OpenPhotos()
	{
		if (IsSimulation)
		{
			ShowMockDirectoryEntry("Photos");
		}
		else
		{
			OpenMediaFolder("Photos");
		}
	}

	private void OpenVideos()
	{
		if (IsSimulation)
		{
			ShowMockDirectoryEntry("Videos");
		}
		else
		{
			OpenMediaFolder("Videos");
		}
	}

	private void ShowMockDirectoryEntry(string folderName)
	{
		if (!_disposed)
		{
			string text;
			try
			{
				text = Path.Combine(_settings.MediaRootPath, folderName);
			}
			catch (ArgumentException)
			{
				text = _settings.MediaRootPath + "\\" + folderName;
			}
			SetNotice(folderName + " 入口（原型）· 目标路径：" + text + "。本阶段不创建、不打开也不写入该目录。", NoticeKind.Info);
		}
	}

	private void OpenMediaFolder(string folderName)
	{
		if (_disposed)
		{
			return;
		}
		try
		{
			string text = Path.Combine(_settings.MediaRootPath, folderName);
			Directory.CreateDirectory(text);
			Process.Start(new ProcessStartInfo("explorer.exe", "\"" + text + "\"")
			{
				UseShellExecute = true
			});
			SetNotice("已打开 " + folderName + " · " + text, NoticeKind.Info);
		}
		catch (Exception ex) when (((ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException) ? 1 : 0) != 0)
		{
			SetNotice("打开 " + folderName + " 未完成：" + ex.Message, NoticeKind.Error);
		}
	}

	private void ReportUnexpected(string area, Exception exception)
	{
		SetNotice(area + "失败：" + exception.Message, NoticeKind.Error);
	}

	private void SetNotice(string message, NoticeKind kind)
	{
		NoticeKind = kind;
		NoticeMessage = message;
		this.NoticeRaised?.Invoke(this, new NoticeRaisedEventArgs(message, kind));
	}

	private void OnRecordingSnapshotChanged(object? sender, RecordingSnapshot snapshot)
	{
		_dispatcher.Post(delegate
		{
			if (!_disposed)
			{
				ApplySnapshot(snapshot);
			}
		});
	}

	private void OnSettingsChanged(object? sender, AppSettings settings)
	{
		_dispatcher.Post(delegate
		{
			if (!_disposed)
			{
				ApplySettings(settings);
			}
		});
	}

	private void ApplySnapshot(RecordingSnapshot snapshot)
	{
		if (!(_snapshot == snapshot))
		{
			_snapshot = snapshot;
			OnPropertyChanged("Snapshot");
			OnPropertyChanged("RecordingState");
			OnPropertyChanged("IsIdle");
			OnPropertyChanged("IsRecording");
			OnPropertyChanged("IsPaused");
			OnPropertyChanged("IsFinishing");
			OnPropertyChanged("IsFailed");
			OnPropertyChanged("IsSessionActive");
			OnPropertyChanged("RecordingStateLabel");
			OnPropertyChanged("ElapsedText");
			OnPropertyChanged("RecordingStatusDetail");
			OnPropertyChanged("RecordButtonText");
			OnPropertyChanged("PauseButtonText");
			OnPropertyChanged("IsPauseButtonVisible");
			OnPropertyChanged("IsSimulateFailureButtonVisible");
			OnPropertyChanged("IsResetFailedButtonVisible");
			OnPropertyChanged("IsRegionRecordButtonVisible");
			ToggleRecordingCommand.RaiseCanExecuteChanged();
			RegionRecordingCommand.RaiseCanExecuteChanged();
			TogglePauseCommand.RaiseCanExecuteChanged();
			SimulateFailureCommand.RaiseCanExecuteChanged();
			ResetRecordingCommand.RaiseCanExecuteChanged();
		}
	}

	private void ApplySettings(AppSettings settings)
	{
		_settings = settings;
		OnPropertyChanged("ScreenshotHotkeyText");
		OnPropertyChanged("RecordingHotkeyText");
		OnPropertyChanged("PauseHotkeyText");
		OnPropertyChanged("RecordingStatusDetail");
		OnPropertyChanged("RecordingHotkeyHint");
		OnPropertyChanged("SavedMediaRootPath");
		OnPropertyChanged("SimulationBadgeText");
	}

	public static string FormatElapsed(TimeSpan elapsed)
	{
		return $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
	}
}
