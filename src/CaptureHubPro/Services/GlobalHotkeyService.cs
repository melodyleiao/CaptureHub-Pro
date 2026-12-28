using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using CaptureHub.App.Models;
using CaptureHub.App.Services.Abstractions;

namespace CaptureHub.App.Services;

public sealed class GlobalHotkeyService : IDisposable
{
	private sealed record Registration(HotkeyGesture Gesture, uint NativeId);

	[StructLayout(LayoutKind.Sequential)]
	private struct KbdLowLevelHookStruct
	{
		public uint VirtualKeyCode;
		public uint ScanCode;
		public uint Flags;
		public uint Time;
		public nuint ExtraInfo;
	}

	private delegate nint LowLevelKeyboardProc(int nCode, nint wParam, nint lParam);

	private const int WmHotkey = 786;

	private const uint ModNoRepeat = 16384u;

	private const int ScreenshotId = 18945;

	private const int RecordingId = 18946;

	private const int PauseId = 18947;

	private const int WhKeyboardLl = 13;

	private const int WmKeyDown = 0x0100;

	private const int WmKeyUp = 0x0101;

	private const int WmSysKeyDown = 0x0104;

	private const int WmSysKeyUp = 0x0105;

	private static readonly nint MessageOnlyParent = new IntPtr(-3);

	private readonly Dispatcher _dispatcher;

	private readonly ISettingsService _settingsService;

	private readonly IRecordingService _recordingService;

	private readonly Dictionary<HotkeyAction, Registration> _registered = new Dictionary<HotkeyAction, Registration>();

	private readonly Dictionary<HotkeyAction, HotkeyGesture> _failed = new Dictionary<HotkeyAction, HotkeyGesture>();

	private readonly Dictionary<HotkeyAction, HotkeyGesture> _activeChords = new Dictionary<HotkeyAction, HotkeyGesture>();

	private readonly ChordGestureTracker _chordTracker = new ChordGestureTracker();

	private HwndSource? _source;

	private LowLevelKeyboardProc? _keyboardProc;

	private nint _keyboardHook;

	private bool _started;

	private bool _suspended;

	private bool _disposed;

	public event EventHandler<HotkeyAction>? HotkeyPressed;

	public event EventHandler<string>? RegistrationIssue;

	/// <summary>当前是否安装了低级键盘钩子（用于两键组合热键）。</summary>
	public bool IsChordHookInstalled => _keyboardHook != IntPtr.Zero;

	public GlobalHotkeyService(ISettingsService settingsService, IRecordingService recordingService, Dispatcher dispatcher)
	{
		_settingsService = settingsService ?? throw new ArgumentNullException("settingsService");
		_recordingService = recordingService ?? throw new ArgumentNullException("recordingService");
		_dispatcher = dispatcher ?? throw new ArgumentNullException("dispatcher");
	}

	public bool IsRegistered(HotkeyAction action)
	{
		return _registered.ContainsKey(action);
	}

	public bool IsChordActive(HotkeyAction action)
	{
		return _activeChords.ContainsKey(action);
	}

	public void Start()
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (!_started)
		{
			if (!_dispatcher.CheckAccess())
			{
				throw new InvalidOperationException("全局快捷键需在 UI 线程启动。");
			}
			HwndSourceParameters hwndSourceParameters = new HwndSourceParameters("CaptureHub.Hotkeys");
			hwndSourceParameters.Width = 0;
			hwndSourceParameters.Height = 0;
			hwndSourceParameters.ParentWindow = MessageOnlyParent;
			hwndSourceParameters.WindowStyle = 0;
			_source = new HwndSource(hwndSourceParameters);
			_source.AddHook(WndProc);
			_settingsService.SettingsChanged += OnSettingsChanged;
			_recordingService.SnapshotChanged += OnSnapshotChanged;
			_started = true;
			SyncRegistrations();
		}
	}

	public void Suspend()
	{
		if (!_disposed && _started)
		{
			RunOnDispatcher(delegate
			{
				_suspended = true;
				UnregisterAll();
				_failed.Clear();
				_activeChords.Clear();
				UninstallKeyboardHook();
			});
		}
	}

	public void Resume()
	{
		if (!_disposed && _started)
		{
			RunOnDispatcher(delegate
			{
				_suspended = false;
				SyncRegistrations();
			});
		}
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		if (_dispatcher.CheckAccess())
		{
			DisposeCore();
			return;
		}
		try
		{
			_dispatcher.Invoke(DisposeCore);
		}
		catch (TaskCanceledException)
		{
		}
	}

	private void DisposeCore()
	{
		if (!_disposed)
		{
			_disposed = true;
			_settingsService.SettingsChanged -= OnSettingsChanged;
			_recordingService.SnapshotChanged -= OnSnapshotChanged;
			_activeChords.Clear();
			UnregisterAll();
			UninstallKeyboardHook();
			if (_source != null)
			{
				_source.RemoveHook(WndProc);
				_source.Dispose();
				_source = null;
			}
		}
	}

	private void OnSettingsChanged(object? sender, AppSettings settings)
	{
		PostSync();
	}

	private void OnSnapshotChanged(object? sender, RecordingSnapshot snapshot)
	{
		PostSync();
	}

	private void PostSync()
	{
		if (!_disposed && _started)
		{
			if (_dispatcher.CheckAccess())
			{
				SyncRegistrations();
			}
			else if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
			{
				_dispatcher.BeginInvoke(new Action(SyncRegistrations));
			}
		}
	}

	private void RunOnDispatcher(Action action)
	{
		if (_dispatcher.CheckAccess())
		{
			action();
		}
		else if (!_dispatcher.HasShutdownStarted)
		{
			_dispatcher.Invoke(action);
		}
	}

	private void SyncRegistrations()
	{
		if (_disposed || !_started || _suspended || _source == null)
		{
			return;
		}
		HotkeySettings hotkeys = _settingsService.Current.Hotkeys;
		Dictionary<HotkeyAction, HotkeyGesture> desired = new Dictionary<HotkeyAction, HotkeyGesture>
		{
			[HotkeyAction.Screenshot] = hotkeys.Screenshot,
			[HotkeyAction.ToggleRecording] = hotkeys.ToggleRecording
		};
		if (_recordingService.Snapshot.IsSessionActive)
		{
			desired[HotkeyAction.TogglePause] = hotkeys.TogglePause;
		}

		// 两键组合（如 L+A）不能用 RegisterHotKey，交由低级键盘钩子处理；其余仍走系统 RegisterHotKey。
		Dictionary<HotkeyAction, HotkeyGesture> normal = new Dictionary<HotkeyAction, HotkeyGesture>();
		_activeChords.Clear();
		foreach (KeyValuePair<HotkeyAction, HotkeyGesture> item in desired)
		{
			if (item.Value == null)
			{
				continue;
			}
			if (item.Value.IsChord)
			{
				_activeChords[item.Key] = item.Value;
			}
			else
			{
				normal[item.Key] = item.Value;
			}
		}
		if (_activeChords.Count > 0)
		{
			EnsureKeyboardHook();
		}
		else
		{
			UninstallKeyboardHook();
		}

		foreach (KeyValuePair<HotkeyAction, Registration> keyValuePair in _registered.ToArray())
		{
			if (!normal.TryGetValue(keyValuePair.Key, out HotkeyGesture? value2) || value2 != keyValuePair.Value.Gesture)
			{
				UnregisterHotKey(_source.Handle, (int)keyValuePair.Value.NativeId);
				_registered.Remove(keyValuePair.Key);
			}
		}
		foreach (HotkeyAction key3 in _failed.Keys.ToArray())
		{
			if (!normal.TryGetValue(key3, out HotkeyGesture? value3) || value3 != _failed[key3])
			{
				_failed.Remove(key3);
			}
		}
		foreach (KeyValuePair<HotkeyAction, HotkeyGesture> item in normal)
		{
			HotkeyAction hotkeyAction = item.Key;
			HotkeyGesture hotkeyGesture = item.Value;
			if (!_registered.ContainsKey(hotkeyAction) && !_failed.ContainsKey(hotkeyAction))
			{
				uint nativeId = ToNativeId(hotkeyAction);
				if (TryRegister(hotkeyGesture, nativeId))
				{
					_registered[hotkeyAction] = new Registration(hotkeyGesture, nativeId);
					continue;
				}
				_failed[hotkeyAction] = hotkeyGesture;
				string title = HotkeyActionMetadata.GetTitle(hotkeyAction);
				string value5 = ((_recordingService.Snapshot.IsSessionActive && hotkeyAction == HotkeyAction.TogglePause) ? "可能已被其他程序占用或不支持此组合" : "可能已被其他程序占用");
				this.RegistrationIssue?.Invoke(this, $"全局快捷键「{title}」({hotkeyGesture.DisplayText}) 注册失败，{value5}。请打开设置更换快捷键。");
			}
		}
	}

	private void EnsureKeyboardHook()
	{
		if (_keyboardHook != IntPtr.Zero)
		{
			return;
		}
		_keyboardProc = KeyboardHookCallback;
		_keyboardHook = SetWindowsHookExW(WhKeyboardLl, _keyboardProc, GetModuleHandleW(null), 0);
		if (_keyboardHook == IntPtr.Zero)
		{
			int error = Marshal.GetLastWin32Error();
			_keyboardProc = null;
			this.RegistrationIssue?.Invoke(this, $"无法安装键盘监听（Win32 错误 {error}），录屏组合键 L+A 当前不可用。");
		}
		else
		{
			_chordTracker.Reset();
		}
	}

	private void UninstallKeyboardHook()
	{
		_chordTracker.Reset();
		if (_keyboardHook != IntPtr.Zero)
		{
			UnhookWindowsHookEx(_keyboardHook);
			_keyboardHook = IntPtr.Zero;
		}
		_keyboardProc = null;
	}

	private nint KeyboardHookCallback(int nCode, nint wParam, nint lParam)
	{
		if (nCode >= 0 && _activeChords.Count > 0)
		{
			int message = (int)wParam;
			if (message == WmKeyDown || message == WmSysKeyDown || message == WmKeyUp || message == WmSysKeyUp)
			{
				KbdLowLevelHookStruct info = Marshal.PtrToStructure<KbdLowLevelHookStruct>(lParam);
				int virtualKey = (int)info.VirtualKeyCode;
				if (message == WmKeyDown || message == WmSysKeyDown)
				{
					HotkeyAction? triggered = _chordTracker.ProcessKeyDown(virtualKey, _activeChords);
					if (triggered.HasValue && !_disposed)
					{
						this.HotkeyPressed?.Invoke(this, triggered.Value);
					}
				}
				else
				{
					_chordTracker.ProcessKeyUp(virtualKey);
				}
			}
		}
		return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
	}

	private bool TryRegister(HotkeyGesture gesture, uint nativeId)
	{
		int virtualKey = KeyInterop.VirtualKeyFromKey(gesture.Key);
		if (virtualKey <= 0 || _source == null)
		{
			return false;
		}
		uint modifiers = 0u;
		if (gesture.Modifiers.HasFlag(ModifierKeys.Alt))
		{
			modifiers |= 1;
		}
		if (gesture.Modifiers.HasFlag(ModifierKeys.Control))
		{
			modifiers |= 2;
		}
		if (gesture.Modifiers.HasFlag(ModifierKeys.Shift))
		{
			modifiers |= 4;
		}
		if (gesture.Modifiers.HasFlag(ModifierKeys.Windows))
		{
			modifiers |= 8;
		}
		return RegisterHotKey(_source.Handle, nativeId, modifiers | 0x4000, (uint)virtualKey);
	}

	private void UnregisterAll()
	{
		if (_source != null)
		{
			foreach (Registration value in _registered.Values)
			{
				UnregisterHotKey(_source.Handle, (int)value.NativeId);
			}
		}
		_registered.Clear();
	}

	private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
	{
		if (msg != WmHotkey)
		{
			return IntPtr.Zero;
		}
		HotkeyAction? hotkeyAction = (int)wParam switch
		{
			18945 => HotkeyAction.Screenshot,
			18946 => HotkeyAction.ToggleRecording,
			18947 => HotkeyAction.TogglePause,
			_ => null,
		};
		if (hotkeyAction.HasValue)
		{
			handled = true;
			this.HotkeyPressed?.Invoke(this, hotkeyAction.Value);
		}
		return IntPtr.Zero;
	}

	private static uint ToNativeId(HotkeyAction action)
	{
		return action switch
		{
			HotkeyAction.Screenshot => 18945u,
			HotkeyAction.ToggleRecording => 18946u,
			HotkeyAction.TogglePause => 18947u,
			_ => throw new ArgumentOutOfRangeException("action"),
		};
	}

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool RegisterHotKey(nint hWnd, uint id, uint fsModifiers, uint vk);

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool UnregisterHotKey(nint hWnd, int id);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern nint SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, nint hMod, uint dwThreadId);

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool UnhookWindowsHookEx(nint hhk);

	[DllImport("user32.dll")]
	private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
	private static extern nint GetModuleHandleW(string? lpModuleName);
}
