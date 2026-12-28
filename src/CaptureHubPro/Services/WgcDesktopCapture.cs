using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using CaptureHub.App.Models;
using CaptureHub.App.Services.Abstractions;
using SharpGen.Runtime;
using Vortice.DXGI;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using WinRT;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace CaptureHub.App.Services;

/// <summary>
/// Windows Graphics Capture 截图源（V2）。
/// 相比 V1：支持光标所在显示器与全部显示器合成；光标可选；D3D 特性级别带回退。
/// </summary>
public sealed class WgcDesktopCapture : IScreenCaptureSource
{
    private readonly struct NativePoint
    {
        public int X { get; }
        public int Y { get; }
        public NativePoint(int x, int y) { X = x; Y = y; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    private sealed record MonitorTarget(nint Handle, NativeRect Bounds, bool IsPrimary);

    private sealed record CapturedTile(MonitorTarget Target, CapturedScreen Frame);

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig]
        int CreateForWindow(nint window, ref Guid iid, out nint result);

        [PreserveSig]
        int CreateForMonitor(nint monitor, ref Guid iid, out nint result);
    }

    private static readonly Guid GraphicsCaptureItemIid = new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid GraphicsCaptureItemInteropIid = new Guid("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid DxgiInterfaceAccessIid = new Guid("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");

    private static readonly TimeSpan DefaultFrameTimeout = TimeSpan.FromSeconds(8L);
    private const uint MonitorDefaultToPrimary = 1u;
    private const uint MonitorDefaultToNearest = 2u;
    private const uint MonitorInfoPrimary = 1u;

    private readonly TimeSpan _frameTimeout;

    public WgcDesktopCapture(TimeSpan? frameTimeout = null)
    {
        _frameTimeout = frameTimeout ?? DefaultFrameTimeout;
        if (_frameTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(frameTimeout));
        }
    }

    public Task<CapturedScreen> CapturePrimaryAsync(CancellationToken cancellationToken = default)
        => CaptureAsync(ScreenshotSettings.Default, cancellationToken);

    public Task<CapturedScreen> CaptureAsync(ScreenshotSettings options, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options ??= ScreenshotSettings.Default;
        return Task.Run(() => CaptureCoreAsync(options, cancellationToken), cancellationToken);
    }

    private async Task<CapturedScreen> CaptureCoreAsync(ScreenshotSettings options, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            throw new ScreenshotException(ScreenshotErrorCode.CaptureNotSupported, "当前 Windows 版本不支持 Windows Graphics Capture。");
        }

        string stage = "初始化";
        try
        {
            if (!GraphicsCaptureSession.IsSupported())
            {
                throw new ScreenshotException(ScreenshotErrorCode.CaptureNotSupported, "当前系统或会话不支持屏幕捕获。");
            }

            IReadOnlyList<MonitorTarget> targets = SelectTargets(options.Scope);
            if (targets.Count == 0)
            {
                throw new ScreenshotException(ScreenshotErrorCode.CaptureSourceUnavailable, "找不到可用的显示器，请确认显示器连接正常。");
            }

            stage = "创建 D3D11 设备";
            using ID3D11Device device = CreateDevice();
            using IDXGIDevice dxgiDevice = device.QueryInterface<IDXGIDevice>();
            stage = "创建 WinRT Direct3D 设备";
            using IDirect3DDevice direct3DDevice = CreateWinRtDevice(dxgiDevice);

            var tiles = new List<CapturedTile>(targets.Count);
            foreach (MonitorTarget target in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                stage = $"捕获显示器 {target.Bounds.Width}×{target.Bounds.Height}";
                CapturedScreen frame = await CaptureMonitorAsync(device, direct3DDevice, target.Handle, options.CaptureCursor, cancellationToken).ConfigureAwait(false);
                tiles.Add(new CapturedTile(target, frame));
            }

            if (tiles.Count == 1)
            {
                return tiles[0].Frame;
            }

            return Compose(tiles);
        }
        catch (ScreenshotException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw MapCaptureFailure(exception, stage);
        }
    }

    /// <summary>把多个显示器的 BGRA 帧按虚拟桌面坐标合成一张图；显示器之间的空隙填黑。</summary>
    private static CapturedScreen Compose(IReadOnlyList<CapturedTile> tiles)
    {
        int left = tiles.Min(t => t.Target.Bounds.Left);
        int top = tiles.Min(t => t.Target.Bounds.Top);
        int right = tiles.Max(t => t.Target.Bounds.Right);
        int bottom = tiles.Max(t => t.Target.Bounds.Bottom);
        int width = checked(right - left);
        int height = checked(bottom - top);
        if (width <= 0 || height <= 0)
        {
            throw new ScreenshotException(ScreenshotErrorCode.CaptureFailed, "虚拟桌面尺寸无效。");
        }

        int stride = checked(width * 4);
        byte[] canvas = new byte[checked(stride * height)];
        foreach (CapturedTile tile in tiles)
        {
            CapturedScreen frame = tile.Frame;
            int offsetX = tile.Target.Bounds.Left - left;
            int offsetY = tile.Target.Bounds.Top - top;
            // 高 DPI 缩放下若系统返回的帧与显示器坐标尺寸不同，按实际帧尺寸放入并给出明确错误以避免越界。
            if (offsetX < 0 || offsetY < 0 || offsetX + frame.Width > width || offsetY + frame.Height > height)
            {
                throw new ScreenshotException(ScreenshotErrorCode.CaptureFailed,
                    $"显示器布局与捕获帧不一致（显示器 {tile.Target.Bounds.Width}×{tile.Target.Bounds.Height}，帧 {frame.Width}×{frame.Height}）。");
            }
            int rowBytes = checked(frame.Width * 4);
            for (int row = 0; row < frame.Height; row++)
            {
                int sourceOffset = row * frame.Stride;
                int destinationOffset = (offsetY + row) * stride + offsetX * 4;
                Buffer.BlockCopy(frame.BgraPixels, sourceOffset, canvas, destinationOffset, rowBytes);
            }
        }
        return new CapturedScreen(width, height, stride, canvas);
    }

    private static IReadOnlyList<MonitorTarget> SelectTargets(ScreenshotScope scope)
    {
        List<MonitorTarget> monitors = EnumerateMonitors();
        if (monitors.Count == 0)
        {
            return monitors;
        }
        if (scope == ScreenshotScope.AllMonitors)
        {
            return monitors.OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ToList();
        }
        if (scope == ScreenshotScope.CursorMonitor)
        {
            if (GetCursorPos(out NativePoint cursor))
            {
                nint handle = MonitorFromPoint(cursor, MonitorDefaultToNearest);
                MonitorTarget? match = monitors.FirstOrDefault(m => m.Handle == handle);
                if (match != null)
                {
                    return new[] { match };
                }
            }
        }
        MonitorTarget? primary = monitors.FirstOrDefault(m => m.IsPrimary);
        return new[] { primary ?? monitors.OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).First() };
    }

    private static List<MonitorTarget> EnumerateMonitors()
    {
        var list = new List<MonitorTarget>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(nint monitor, nint hdc, ref NativeRect rect, nint data)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info))
            {
                info.Monitor = rect;
            }
            if (info.Monitor.Width > 0 && info.Monitor.Height > 0)
            {
                list.Add(new MonitorTarget(monitor, info.Monitor, (info.Flags & MonitorInfoPrimary) != 0));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static ID3D11Device CreateDevice()
    {
        try
        {
            return D3D11.D3D11CreateDevice(DriverType.Hardware, DeviceCreationFlags.BgraSupport, FeatureLevel.Level_11_1, FeatureLevel.Level_11_0);
        }
        catch (SharpGenException)
        {
            return D3D11.D3D11CreateDevice(DriverType.Hardware, DeviceCreationFlags.BgraSupport, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0);
        }
    }

    private async Task<CapturedScreen> CaptureMonitorAsync(ID3D11Device device, IDirect3DDevice direct3DDevice, nint monitorHandle, bool includeCursor, CancellationToken cancellationToken)
    {
        GraphicsCaptureItem item = CreateMonitorItem(monitorHandle);
        SizeInt32 size = item.Size;
        if (size.Width <= 0 || size.Height <= 0)
        {
            throw new ScreenshotException(ScreenshotErrorCode.CaptureFailed, "系统返回了无效的屏幕尺寸。");
        }

        using Direct3D11CaptureFramePool framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(direct3DDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
        using GraphicsCaptureSession session = framePool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = includeCursor;
        TryDisableCaptureBorder(session);

        var firstFrame = new TaskCompletionSource<Direct3D11CaptureFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        framePool.FrameArrived += OnFrameArrived;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Direct3D11CaptureFrame frame;
        try
        {
            timeout.CancelAfter(_frameTimeout);
            using (timeout.Token.Register(() => firstFrame.TrySetCanceled(timeout.Token)))
            {
                try
                {
                    session.StartCapture();
                    frame = await firstFrame.Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new ScreenshotException(ScreenshotErrorCode.CaptureTimeout, $"等待桌面画面超时（{_frameTimeout.TotalSeconds:0.#} 秒），请重试。");
                }
                finally
                {
                    framePool.FrameArrived -= OnFrameArrived;
                }
            }
        }
        finally
        {
            timeout.Cancel();
        }

        using (frame)
        {
            using ID3D11Texture2D texture = GetCaptureTexture(frame.Surface);
            Texture2DDescription description = texture.Description;
            if (description.Width == 0 || description.Height == 0 || description.Width > int.MaxValue || description.Height > int.MaxValue || description.Format != Format.B8G8R8A8_UNorm)
            {
                throw new ScreenshotException(ScreenshotErrorCode.CaptureFailed, $"系统返回了不支持的捕获帧（{description.Width}×{description.Height}，{description.Format}）。");
            }
            int width = (int)description.Width;
            int height = (int)description.Height;
            var stagingDescription = new Texture2DDescription(Format.B8G8R8A8_UNorm, description.Width, description.Height, 1u, 1u, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read);
            using ID3D11Texture2D staging = device.CreateTexture2D(in stagingDescription);
            using ID3D11DeviceContext context = device.ImmediateContext;
            context.CopyResource(staging, texture);
            MappedSubresource mapped = context.Map(staging, 0u);
            try
            {
                int rowBytes = checked(width * 4);
                byte[] pixels = new byte[checked(rowBytes * height)];
                if (mapped.RowPitch == rowBytes)
                {
                    Marshal.Copy(mapped.DataPointer, pixels, 0, pixels.Length);
                }
                else
                {
                    for (int row = 0; row < height; row++)
                    {
                        Marshal.Copy(IntPtr.Add(mapped.DataPointer, checked((int)(row * mapped.RowPitch))), pixels, row * rowBytes, rowBytes);
                    }
                }
                // 上面已按行去掉 RowPitch 填充，返回紧致排列的 BGRA 像素。
                return new CapturedScreen(width, height, rowBytes, pixels);
            }
            finally
            {
                context.Unmap(staging, 0u);
            }
        }

        void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
        {
            try
            {
                Direct3D11CaptureFrame? next = sender.TryGetNextFrame();
                if (next != null && !firstFrame.TrySetResult(next))
                {
                    next.Dispose();
                }
            }
            catch (Exception exception)
            {
                firstFrame.TrySetException(exception);
            }
        }
    }

    private static IDirect3DDevice CreateWinRtDevice(IDXGIDevice dxgiDevice)
    {
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out nint graphicsDevice));
        try
        {
            return MarshalInspectable<IDirect3DDevice>.FromAbi(graphicsDevice);
        }
        finally
        {
            Marshal.Release(graphicsDevice);
        }
    }

    private static unsafe ID3D11Texture2D GetCaptureTexture(IDirect3DSurface surface)
    {
        nint thisPtr = ((IWinRTObject)surface).NativeObject.ThisPtr;
        Guid iid = DxgiInterfaceAccessIid;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(thisPtr, in iid, out nint ppv));
        try
        {
            delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int> getTexture = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(IntPtr*)((nint)(*(IntPtr*)ppv) + (nint)3 * (nint)sizeof(void*)));
            Guid textureGuid = typeof(ID3D11Texture2D).GUID;
            nint nativePtr = default;
            Marshal.ThrowExceptionForHR(getTexture(ppv, &textureGuid, &nativePtr));
            return new ID3D11Texture2D(nativePtr);
        }
        finally
        {
            Marshal.Release(ppv);
        }
    }

    private static GraphicsCaptureItem CreateMonitorItem(nint monitorHandle)
    {
        nint hstring = IntPtr.Zero;
        nint factory = IntPtr.Zero;
        nint result = IntPtr.Zero;
        try
        {
            const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
            Marshal.ThrowExceptionForHR(WindowsCreateString(className, (uint)className.Length, out hstring));
            Guid iid = GraphicsCaptureItemInteropIid;
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(hstring, ref iid, out factory));
            var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factory);
            try
            {
                Guid itemIid = GraphicsCaptureItemIid;
                Marshal.ThrowExceptionForHR(interop.CreateForMonitor(monitorHandle, ref itemIid, out result));
                return GraphicsCaptureItem.FromAbi(result);
            }
            finally
            {
                Marshal.ReleaseComObject(interop);
            }
        }
        finally
        {
            if (factory != IntPtr.Zero)
            {
                Marshal.Release(factory);
            }
            if (hstring != IntPtr.Zero)
            {
                WindowsDeleteString(hstring);
            }
        }
    }

    private static void TryDisableCaptureBorder(GraphicsCaptureSession session)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
        {
            return;
        }
        try
        {
            session.IsBorderRequired = false;
        }
        catch (Exception ex) when (ex is COMException || ex is UnauthorizedAccessException || ex is SharpGenException)
        {
        }
    }

    private static ScreenshotException MapCaptureFailure(Exception exception, string stage)
    {
        int hResult = exception.HResult;
        if (exception is UnauthorizedAccessException || hResult == -2147024891)
        {
            return new ScreenshotException(ScreenshotErrorCode.CaptureAccessDenied, "系统拒绝访问屏幕捕获服务，请确认当前桌面会话可交互且未被安全策略阻止。", exception);
        }
        if ((uint)(hResult - -2005270523) <= 2u)
        {
            return new ScreenshotException(ScreenshotErrorCode.CaptureDeviceUnavailable, "显卡设备暂时不可用（设备已移除、挂起或驱动被重置），请重试。", exception);
        }
        switch (hResult)
        {
            case -2005270494:
                return new ScreenshotException(ScreenshotErrorCode.CaptureSourceUnavailable, "当前桌面会话没有可捕获的画面（可能已锁定、断开或正在切换桌面）。", exception);
            case -2147221164:
            case -2005270524:
                return new ScreenshotException(ScreenshotErrorCode.CaptureNotSupported, "当前系统或显卡不支持所需的屏幕捕获接口。", exception);
        }
        if (exception is OutOfMemoryException)
        {
            return new ScreenshotException(ScreenshotErrorCode.CaptureFailed, "为截图分配内存失败，请关闭占用内存较多的程序后重试。", exception);
        }
        return new ScreenshotException(ScreenshotErrorCode.CaptureFailed, $"屏幕画面采集失败（{stage}，HRESULT 0x{hResult:X8}）：{exception.Message}", exception);
    }

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref NativeRect lprcMonitor, nint dwData);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string source, uint length, out nint hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(nint activatableClassId, ref Guid iid, out nint factory);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);
}
