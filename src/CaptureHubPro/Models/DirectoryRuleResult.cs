namespace CaptureHub.App.Models;

public sealed record DirectoryRuleResult(bool IsValid, string NormalizedRoot, string PhotosPath, string VideosPath, string? ErrorMessage);
