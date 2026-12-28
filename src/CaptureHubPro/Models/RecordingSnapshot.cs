using System;
using System.Runtime.CompilerServices;

namespace CaptureHub.App.Models;

public sealed record RecordingSnapshot(RecordingState State, TimeSpan Elapsed, string? ErrorMessage = null)
{
	public static RecordingSnapshot Idle { get; } = new RecordingSnapshot(RecordingState.Idle, TimeSpan.Zero);

	public bool IsSessionActive
	{
		get
		{
			RecordingState state = State;
			if ((uint)(state - 1) <= 1u)
			{
				return true;
			}
			return false;
		}
	}

	public string StateLabel => State switch
	{
		RecordingState.Idle => "未录制", 
		RecordingState.Recording => "正在录制", 
		RecordingState.Paused => "已暂停", 
		RecordingState.Finishing => "正在结束和保存", 
		RecordingState.Failed => "录制失败", 
		_ => "未知状态", 
	};

	[CompilerGenerated]
	private RecordingSnapshot(RecordingSnapshot original)
	{
		State = original.State;
		Elapsed = original.Elapsed;
		ErrorMessage = original.ErrorMessage;
	}
}
