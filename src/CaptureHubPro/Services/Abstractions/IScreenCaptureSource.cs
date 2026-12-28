using System.Threading;
using System.Threading.Tasks;
using CaptureHub.App.Models;

namespace CaptureHub.App.Services.Abstractions;

public interface IScreenCaptureSource
{
    Task<CapturedScreen> CapturePrimaryAsync(CancellationToken cancellationToken = default(CancellationToken));

    /// <summary>
    /// V2 扩展：按截图设置选择主屏 / 光标所在屏 / 全部显示器，并决定是否包含光标。
    /// 旧实现只需实现 CapturePrimaryAsync，此默认实现保持源码兼容。
    /// </summary>
    Task<CapturedScreen> CaptureAsync(ScreenshotSettings options, CancellationToken cancellationToken = default(CancellationToken))
        => CapturePrimaryAsync(cancellationToken);
}
