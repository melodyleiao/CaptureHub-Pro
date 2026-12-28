using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CaptureHub.App.Models;
using CaptureHub.App.Services.Abstractions;
using CaptureHub.App.Views;

namespace CaptureHub.App.Services;

/// <summary>
/// 框选服务：先用 WGC 抓取全部显示器的冻结画面，再在 UI 线程弹出全屏覆盖层让用户拖拽。
/// 返回的 VirtualRegion 是帧内像素坐标（用于裁剪截图），PhysicalRegion 是虚拟桌面物理坐标（用于区域录屏）。
/// </summary>
public sealed class ScreenRegionService : IRegionCaptureService
{
    public async Task<RegionSelection?> SelectAsync(RegionSelectionPurpose purpose, bool includeCursor, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var captureSource = new WgcDesktopCapture();
        var options = new ScreenshotSettings { Scope = ScreenshotScope.AllMonitors, CaptureCursor = includeCursor };
        CapturedScreen frame = await captureSource.CaptureAsync(options, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        Dispatcher dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        CaptureRegion? selected = await dispatcher.InvokeAsync(() => ShowOverlay(frame, purpose, cancellationToken)).Task.ConfigureAwait(false);
        if (selected == null)
        {
            return null;
        }
        CaptureRegion region = selected.Value;
        if (region.IsEmpty || region.X < 0 || region.Y < 0 || region.Right > frame.Width || region.Bottom > frame.Height)
        {
            return null;
        }
        int virtualLeft = GetSystemMetrics(76);
        int virtualTop = GetSystemMetrics(77);
        var physical = new CaptureRegion(virtualLeft + region.X, virtualTop + region.Y, region.Width, region.Height);
        return new RegionSelection(frame, region, physical);
    }

    private static CaptureRegion? ShowOverlay(CapturedScreen frame, RegionSelectionPurpose purpose, CancellationToken cancellationToken)
    {
        var window = new SelectionOverlayWindow(frame, purpose);
        using CancellationTokenRegistration registration = cancellationToken.Register(() =>
        {
            if (window.Dispatcher.CheckAccess())
            {
                window.CancelFromToken();
            }
            else
            {
                window.Dispatcher.BeginInvoke(new Action(window.CancelFromToken));
            }
        });
        window.ShowDialog();
        return window.Result;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
