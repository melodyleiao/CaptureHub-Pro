using CaptureHub.App.Models;

namespace CaptureHub.App.Services.Abstractions;

public interface IDirectoryRuleService
{
	DirectoryRuleResult Evaluate(string? rootPath);
}
