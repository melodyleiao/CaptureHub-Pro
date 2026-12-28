using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using CaptureHub.App.Models;

namespace CaptureHub.App.Services;

/// <summary>通过 Win32 枚举显示器的物理像素边界与设备名（\\\\.\\DISPLAYn）。</summary>
public static class DisplayTopology
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    public sealed record MonitorEntry(nint Handle, string DeviceName, int Left, int Top, int Width, int Height, bool IsPrimary)
    {
        public int Right => Left + Width;
        public int Bottom => Top + Height;

        public bool Contains(CaptureRegion region)
            => region.X >= Left && region.Y >= Top && region.Right <= Right && region.Bottom <= Bottom;
    }

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref NativeRect lprcMonitor, nint dwData);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint hMonitor, ref MonitorInfoEx lpmi);

    public static IReadOnlyList<MonitorEntry> Enumerate()
    {
        var list = new List<MonitorEntry>();
        EnumDisplayMonitors(nint.Zero, nint.Zero, (nint monitor, nint hdc, ref NativeRect rect, nint data) =>
        {
            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>(), DeviceName = string.Empty };
            bool ok = GetMonitorInfoW(monitor, ref info);
            NativeRect bounds = ok ? info.Monitor : rect;
            string device = ok ? info.DeviceName ?? string.Empty : string.Empty;
            if (bounds.Right > bounds.Left && bounds.Bottom > bounds.Top)
            {
                list.Add(new MonitorEntry(monitor, device, bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, ok && (info.Flags & 1) != 0));
            }
            return true;
        }, nint.Zero);
        list.Sort((a, b) => a.Left != b.Left ? a.Left.CompareTo(b.Left) : a.Top.CompareTo(b.Top));
        return list;
    }

    /// <summary>找到完全包含该物理区域的那台显示器；跨屏或越界时返回 null。</summary>
    public static MonitorEntry? FindContaining(CaptureRegion physicalRegion)
    {
        foreach (MonitorEntry monitor in Enumerate())
        {
            if (monitor.Contains(physicalRegion))
            {
                return monitor;
            }
        }
        return null;
    }
}
