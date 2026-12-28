using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CaptureHub.App.Models;
using CaptureHub.App.Services;
using CaptureHub.App.ViewModels;
using CaptureHub.App.Views;

namespace CaptureHub.App;

public partial class App : Application
{
    private const string MutexName = "Local\\CaptureHubPro.SingleInstance.v2";
    private const string ActivationEventName = "Local\\CaptureHubPro.Activate.v2";

    private JsonSettingsService? _settingsService;
    private RealRecordingService? _recordingService;
    private ScreenshotService? _screenshotService;
    private MainViewModel? _viewModel;
    private MainWindow? _window;
    private GlobalHotkeyService? _hotkeyService;
    private TrayIconService? _trayService;
    private Mutex? _instanceMutex;
    private EventWaitHandle? _activationEvent;
    private CancellationTokenSource? _activationCancellation;
    private bool _isExiting;
    private bool _ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            SignalExistingInstance();
            Shutdown(0);
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName);

        var hotkeyValidator = new HotkeyValidationService();
        var directoryRules = new DirectoryRuleService();
        _settingsService = new JsonSettingsService(null, hotkeyValidator, directoryRules);
        _recordingService = new RealRecordingService(_settingsService, directoryRules);
        var regionService = new ScreenRegionService();
        _screenshotService = new ScreenshotService(new WgcDesktopCapture(), _settingsService, directoryRules, null, regionService);
        Dispatcher dispatcher = Dispatcher;
        _hotkeyService = new GlobalHotkeyService(_settingsService, _recordingService, dispatcher);
        var folderPicker = new NativeFolderPickerService();
        var dialogService = new WindowDialogService(_settingsService, hotkeyValidator, directoryRules, folderPicker, suspendHotkeys =>
        {
            if (suspendHotkeys)
            {
                _hotkeyService.Suspend();
            }
            else
            {
                _hotkeyService.Resume();
            }
        });

        _viewModel = new MainViewModel(_recordingService, _screenshotService, _settingsService, dialogService, new WpfUiDispatcher(dispatcher), regionService);
        _window = new MainWindow(_viewModel);
        MainWindow = _window;
        _trayService = new TrayIconService(dispatcher, ShowMainWindow, () => _viewModel.ToggleRecordingFromExternalAsync(), ExitFromTrayAsync);

        _viewModel.NoticeRaised += (_, notice) => _trayService.ShowNotice(notice.Message, notice.Kind);
        _recordingService.NoticeRequested += (_, message) => dispatcher.BeginInvoke(() => _viewModel.ShowExternalNotice(message, NoticeKind.Warning));
        _hotkeyService.HotkeyPressed += (_, action) => _viewModel.HandleGlobalHotkey(action);
        _hotkeyService.RegistrationIssue += (_, message) => dispatcher.BeginInvoke(() => _viewModel.ShowExternalNotice(message, NoticeKind.Error));
        _recordingService.SnapshotChanged += (_, snapshot) => dispatcher.BeginInvoke(() => _trayService.UpdateRecordingState(snapshot));

        _window.Show();
        _hotkeyService.Start();

        // V2：启动时归档上次异常退出遗留的隐藏暂存文件，避免它们悄悄占用磁盘。
        int recovered = _recordingService.SweepIncompleteRecordings();
        if (recovered > 0)
        {
            _viewModel.ShowExternalNotice($"已把 {recovered} 个上次未完成的录制暂存文件整理到 Videos\\Incomplete 目录，如有需要可自行尝试恢复。", NoticeKind.Warning);
        }
        if (!string.IsNullOrWhiteSpace(_settingsService.RecoveryWarning))
        {
            _viewModel.ShowExternalNotice(_settingsService.RecoveryWarning, NoticeKind.Error);
        }
        StartActivationListener(dispatcher);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // 兜底：把未处理异常转为可读提示，避免应用静默退出。
        try
        {
            _viewModel?.ShowExternalNotice("发生未预期的界面异常：" + e.Exception.Message, NoticeKind.Error);
            e.Handled = true;
        }
        catch
        {
            e.Handled = false;
        }
    }

    private void StartActivationListener(Dispatcher dispatcher)
    {
        if (_activationEvent == null)
        {
            return;
        }
        _activationCancellation = new CancellationTokenSource();
        CancellationToken token = _activationCancellation.Token;
        Task.Run(() =>
        {
            try
            {
                WaitHandle[] waitHandles = { _activationEvent, token.WaitHandle };
                while (WaitHandle.WaitAny(waitHandles) == 0 && !token.IsCancellationRequested && !_isExiting)
                {
                    dispatcher.BeginInvoke(new Action(ShowMainWindow));
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    private void SignalExistingInstance()
    {
        try
        {
            using EventWaitHandle handle = EventWaitHandle.OpenExisting(ActivationEventName);
            handle.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
        }
    }

    private void ShowMainWindow()
    {
        if (!_isExiting && _window != null)
        {
            if (!_window.IsVisible)
            {
                _window.Show();
            }
            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }
            _window.Activate();
            _window.Focus();
        }
    }

    private async Task ExitFromTrayAsync()
    {
        if (_isExiting)
        {
            return;
        }
        _isExiting = true;
        try
        {
            if (_viewModel != null)
            {
                await _viewModel.FinishForExitAsync();
            }
        }
        finally
        {
            if (_window != null)
            {
                _window.AllowClose = true;
            }
            _window?.Close();
            Shutdown(0);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;
        _activationCancellation?.Cancel();
        try
        {
            _activationEvent?.Set();
        }
        catch (ObjectDisposedException)
        {
        }
        _hotkeyService?.Dispose();
        _trayService?.Dispose();
        _viewModel?.Dispose();
        _recordingService?.Dispose();
        _screenshotService?.Dispose();
        _activationCancellation?.Dispose();
        _activationEvent?.Dispose();
        if (_ownsMutex)
        {
            try
            {
                _instanceMutex?.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }
        }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
