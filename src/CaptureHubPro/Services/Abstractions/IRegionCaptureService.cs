using System.Threading;
using System.Threading.Tasks;
using CaptureHub.App.Models;

namespace CaptureHub.App.Services.Abstractions;

public enum RegionSelectionPurpose
{
    Screenshot,
    Recording
}

/// <summary>捕获整个虚拟桌面并显示框选覆盖层；用户取消时返回 null。</summary>
public interface IRegionCaptureService
{
    Task<RegionSelection?> SelectAsync(RegionSelectionPurpose purpose, bool includeCursor, CancellationToken cancellationToken = default);
}
