using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Threading;
using CaptureHub.App.Models;

namespace CaptureHub.App.Services;

public sealed class TrayIconService : IDisposable
{
	private readonly NotifyIcon _notifyIcon;

	private readonly Icon _icon;

	private readonly Dispatcher _dispatcher;

	private bool _disposed;

	public TrayIconService(Dispatcher dispatcher, Action showMain, Func<Task> toggleRecording, Func<Task> exitApplication)
	{
		_dispatcher = dispatcher ?? throw new ArgumentNullException("dispatcher");
		_icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? string.Empty) ?? ((Icon)SystemIcons.Application.Clone());
		ContextMenuStrip contextMenuStrip = new ContextMenuStrip
		{
			ShowImageMargin = false
		};
		contextMenuStrip.Items.Add("打开 CaptureHub", null, delegate
		{
			showMain();
		});
		contextMenuStrip.Items.Add("开始 / 结束录屏", null, async delegate
		{
			try
			{
				await toggleRecording();
			}
			catch
			{
			}
		});
		contextMenuStrip.Items.Add(new ToolStripSeparator());
		contextMenuStrip.Items.Add("退出 CaptureHub", null, async delegate
		{
			try
			{
				await exitApplication();
			}
			catch
			{
			}
		});
		_notifyIcon = new NotifyIcon
		{
			Icon = _icon,
			Text = "CaptureHub · 本地截图与录屏",
			ContextMenuStrip = contextMenuStrip,
			Visible = true
		};
		_notifyIcon.DoubleClick += delegate
		{
			showMain();
		};
	}

	public void ShowNotice(string message, NoticeKind kind)
	{
		if (!_disposed && !string.IsNullOrWhiteSpace(message))
		{
			string tipText = ((message.Length > 250) ? (message.Substring(0, 247) + "…") : message);
			_notifyIcon.ShowBalloonTip(3500, "CaptureHub", tipText, kind switch
			{
				NoticeKind.Success => ToolTipIcon.Info, 
				NoticeKind.Error => ToolTipIcon.Error, 
				_ => ToolTipIcon.Info, 
			});
		}
	}

	public void UpdateRecordingState(RecordingSnapshot snapshot)
	{
		if (!_disposed)
		{
			string text = snapshot.State switch
			{
				RecordingState.Recording => "正在录制", 
				RecordingState.Paused => "已暂停", 
				RecordingState.Finishing => "正在保存", 
				RecordingState.Failed => "录制失败", 
				_ => "待机", 
			};
			_notifyIcon.Text = "CaptureHub · " + text;
		}
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			_notifyIcon.Visible = false;
			_notifyIcon.ContextMenuStrip?.Dispose();
			_notifyIcon.Dispose();
			_icon.Dispose();
		}
	}
}
