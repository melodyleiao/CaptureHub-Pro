using System;
using CaptureHub.App.Models;
using CaptureHub.App.ViewModels.Infrastructure;

namespace CaptureHub.App.ViewModels;

public sealed class HotkeyItemViewModel : ObservableObject
{
	private readonly Action<HotkeyAction> _toggleCapture;

	private HotkeyGesture _gesture;

	private string? _error;

	private bool _isCapturing;

	public HotkeyAction Action { get; }

	public string Title => HotkeyActionMetadata.GetTitle(Action);

	public string Description => HotkeyActionMetadata.GetDescription(Action);

	public HotkeyGesture Gesture
	{
		get
		{
			return _gesture;
		}
		internal set
		{
			if (SetProperty(ref _gesture, value, "Gesture"))
			{
				OnPropertyChanged("GestureText");
			}
		}
	}

	public bool IsCapturing
	{
		get
		{
			return _isCapturing;
		}
		internal set
		{
			if (SetProperty(ref _isCapturing, value, "IsCapturing"))
			{
				OnPropertyChanged("GestureText");
				OnPropertyChanged("CaptureButtonText");
			}
		}
	}

	public string GestureText
	{
		get
		{
			if (!IsCapturing)
			{
				return Gesture.DisplayText;
			}
			return "请按下新快捷键…";
		}
	}

	public string CaptureButtonText
	{
		get
		{
			if (!IsCapturing)
			{
				return "更改";
			}
			return "取消";
		}
	}

	public string? Error
	{
		get
		{
			return _error;
		}
		internal set
		{
			if (SetProperty(ref _error, value, "Error"))
			{
				OnPropertyChanged("HasError");
			}
		}
	}

	public bool HasError => !string.IsNullOrWhiteSpace(Error);

	public RelayCommand ToggleCaptureCommand { get; }

	public HotkeyItemViewModel(HotkeyAction action, HotkeyGesture gesture, Action<HotkeyAction> toggleCapture)
	{
		Action = action;
		_gesture = gesture;
		_toggleCapture = toggleCapture ?? throw new ArgumentNullException("toggleCapture");
		ToggleCaptureCommand = new RelayCommand(delegate
		{
			_toggleCapture(Action);
		});
	}
}
