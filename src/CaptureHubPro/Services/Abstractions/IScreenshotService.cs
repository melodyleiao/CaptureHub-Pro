using System;
using System.Threading;
using System.Threading.Tasks;
using CaptureHub.App.Models;

namespace CaptureHub.App.Services.Abstractions;

public interface IScreenshotService
{
	Task<ScreenshotResult> CaptureAsync(CancellationToken cancellationToken = default(CancellationToken));

	/// <summary>V2.1：弹出框选覆盖层，保存用户选择的区域；用户取消时返回 null。</summary>
	Task<ScreenshotResult?> CaptureRegionInteractiveAsync(CancellationToken cancellationToken = default(CancellationToken))
		=> Task.FromException<ScreenshotResult?>(new NotSupportedException("当前截图服务未实现框选截图。"));
}
