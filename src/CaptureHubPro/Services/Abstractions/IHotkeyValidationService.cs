using CaptureHub.App.Models;

namespace CaptureHub.App.Services.Abstractions;

public interface IHotkeyValidationService
{
	HotkeyValidationResult Validate(HotkeySettings settings);
}
