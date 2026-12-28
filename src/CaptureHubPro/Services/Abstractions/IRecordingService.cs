using System;
using System.Threading;
using System.Threading.Tasks;
using CaptureHub.App.Models;

namespace CaptureHub.App.Services.Abstractions;

public interface IRecordingService : IDisposable
{
	bool IsSimulation => false;

	RecordingSnapshot Snapshot { get; }

	event EventHandler<RecordingSnapshot>? SnapshotChanged;

	Task StartAsync(CancellationToken cancellationToken = default(CancellationToken));

	/// <summary>V2.1：开始录制指定物理屏幕区域（虚拟桌面坐标）。</summary>
	Task StartRegionAsync(CaptureRegion physicalRegion, CancellationToken cancellationToken = default(CancellationToken))
		=> throw new NotSupportedException("当前录屏服务未实现区域录制。");

	Task PauseAsync(CancellationToken cancellationToken = default(CancellationToken));

	Task ResumeAsync(CancellationToken cancellationToken = default(CancellationToken));

	Task<RecordingResult> StopAsync(CancellationToken cancellationToken = default(CancellationToken));

	Task FailAsync(string reason, CancellationToken cancellationToken = default(CancellationToken));

	Task ResetAsync(CancellationToken cancellationToken = default(CancellationToken));
}
