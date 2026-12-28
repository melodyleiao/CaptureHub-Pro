using System;
using System.IO;
using System.Linq;
using CaptureHub.App.Models;
using CaptureHub.App.Services.Abstractions;

namespace CaptureHub.App.Services;

public sealed class DirectoryRuleService : IDirectoryRuleService
{
	private readonly string _applicationBaseDirectory;

	public DirectoryRuleService(string? applicationBaseDirectory = null)
	{
		_applicationBaseDirectory = NormalizePath(applicationBaseDirectory ?? AppContext.BaseDirectory);
	}

	public DirectoryRuleResult Evaluate(string? rootPath)
	{
		string text = rootPath?.Trim();
		if (string.IsNullOrWhiteSpace(text))
		{
			return Invalid("请输入媒体根目录。");
		}
		string text2;
		try
		{
			text2 = Environment.ExpandEnvironmentVariables(text);
		}
		catch (Exception ex) when (((ex is ArgumentException || ex is FormatException) ? 1 : 0) != 0)
		{
			return Invalid("路径格式无效，请重新选择文件夹。");
		}
		if (text2.IndexOfAny(new char[6] { '"', '<', '>', '|', '?', '*' }) >= 0 || text2.Any(char.IsControl))
		{
			return Invalid("路径包含无效字符，请重新选择文件夹。");
		}
		if (!Path.IsPathFullyQualified(text2))
		{
			return Invalid("请输入完整的绝对路径，例如 D:\\CaptureHubMedia。");
		}
		string text3;
		try
		{
			text3 = NormalizePath(text2);
		}
		catch (Exception ex2) when (((ex2 is ArgumentException || ex2 is NotSupportedException || ex2 is PathTooLongException) ? 1 : 0) != 0)
		{
			return Invalid("路径格式无效或过长，请重新选择文件夹。");
		}
		string pathRoot = Path.GetPathRoot(text3);
		if (string.Equals(text3, NormalizePath(pathRoot ?? string.Empty), StringComparison.OrdinalIgnoreCase))
		{
			return Invalid("请选择专用媒体根目录，不要直接使用磁盘根目录。");
		}
		try
		{
			if (File.Exists(text3))
			{
				return Invalid("此路径指向已有文件，请选择文件夹作为媒体根目录。");
			}
		}
		catch (Exception ex3) when (((ex3 is IOException || ex3 is UnauthorizedAccessException) ? 1 : 0) != 0)
		{
			return Invalid("暂时无法检查该路径，请选择其他文件夹。");
		}
		if (IsSameOrNested(text3, _applicationBaseDirectory) || IsSameOrNested(_applicationBaseDirectory, text3))
		{
			return Invalid("媒体根目录与程序目录不能相同或互相嵌套，请另行选择文件夹。");
		}
		return new DirectoryRuleResult(IsValid: true, text3, Path.Combine(text3, "Photos"), Path.Combine(text3, "Videos"), null);
	}

	private static bool IsSameOrNested(string candidate, string parent)
	{
		if (string.Equals(candidate, parent, StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		string value = (Path.EndsInDirectorySeparator(parent) ? parent : (parent + Path.DirectorySeparatorChar));
		return candidate.StartsWith(value, StringComparison.OrdinalIgnoreCase);
	}

	private static string NormalizePath(string path)
	{
		return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
	}

	private static DirectoryRuleResult Invalid(string message)
	{
		return new DirectoryRuleResult(IsValid: false, string.Empty, string.Empty, string.Empty, message);
	}
}
