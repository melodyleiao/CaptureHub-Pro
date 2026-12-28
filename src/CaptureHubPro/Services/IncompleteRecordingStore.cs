using System;
using System.IO;

namespace CaptureHub.App.Services;

/// <summary>
/// 把失败/崩溃遗留的 .capturehub-recording-*.mp4 暂存文件归纳到 Videos\Incomplete，
/// 避免它们以隐藏文件形式悄悄占用磁盘，也给用户一个明确的恢复入口。
/// </summary>
public sealed class IncompleteRecordingStore
{
    public const string FolderName = "Incomplete";
    private const string StagingPrefix = ".capturehub-recording-";
    private const string StagingPattern = ".capturehub-recording-*.mp4";

    /// <summary>把暂存文件移入 Incomplete；零字节文件直接清理。返回归档后的路径，未能处理时返回 null。</summary>
    public static string? Archive(string? stagingPath, string videosDirectory)
    {
        if (string.IsNullOrWhiteSpace(stagingPath) || string.IsNullOrWhiteSpace(videosDirectory))
        {
            return null;
        }
        try
        {
            if (!File.Exists(stagingPath))
            {
                return null;
            }
            FileInfo info = new FileInfo(stagingPath);
            if (info.Length == 0)
            {
                info.Delete();
                return null;
            }
            string folder = Path.Combine(videosDirectory, FolderName);
            Directory.CreateDirectory(folder);
            string original = Path.GetFileNameWithoutExtension(stagingPath);
            string token = original.StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase)
                ? original.Substring(StagingPrefix.Length)
                : original;
            token = token.Length > 8 ? token.Substring(0, 8) : token;
            string baseName = $"Recording_incomplete_{DateTime.Now:yyyyMMdd_HHmmss}_{token}";
            string destination = Path.Combine(folder, baseName + ".mp4");
            int suffix = 2;
            while (File.Exists(destination))
            {
                destination = Path.Combine(folder, $"{baseName}_{suffix}.mp4");
                suffix++;
            }
            File.Move(stagingPath, destination, overwrite: false);
            return destination;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>在应用启动时调用：此时单实例锁已持有，不存在活动录制，暂存文件均为遗留物。</summary>
    public static int Sweep(string videosDirectory)
    {
        if (string.IsNullOrWhiteSpace(videosDirectory) || !Directory.Exists(videosDirectory))
        {
            return 0;
        }
        int archived = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(videosDirectory, StagingPattern, SearchOption.TopDirectoryOnly))
            {
                string? moved = Archive(file, videosDirectory);
                if (moved != null)
                {
                    archived++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
        }
        return archived;
    }
}
