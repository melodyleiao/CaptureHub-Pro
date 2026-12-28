using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace CaptureHub.App.Services;

/// <summary>
/// 统一查询本地盘与 UNC 路径的可用空间；不假设路径一定是盘符根目录。
/// </summary>
public static class StorageSpace
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(string? directoryName, out ulong freeBytesAvailable, out ulong totalNumberOfBytes, out ulong totalNumberOfFreeBytes);

    public static long GetAvailableFreeBytes(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            throw new ArgumentException("目录路径不能为空。", nameof(directoryPath));
        }
        string full = Path.GetFullPath(directoryPath);
        if (!GetDiskFreeSpaceExW(full, out ulong available, out _, out _))
        {
            throw new IOException($"读取磁盘可用空间失败：{new Win32Exception(Marshal.GetLastWin32Error()).Message}");
        }
        return available > long.MaxValue ? long.MaxValue : (long)available;
    }
}
