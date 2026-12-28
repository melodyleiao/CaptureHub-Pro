using System.Collections.Generic;

namespace CaptureHub.App.Models;

public sealed record HotkeyValidationResult(IReadOnlyDictionary<HotkeyAction, string> Errors)
{
	public bool IsValid => Errors.Count == 0;
}
