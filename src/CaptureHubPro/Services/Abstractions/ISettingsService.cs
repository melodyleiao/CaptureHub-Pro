using System;
using System.Threading;
using System.Threading.Tasks;
using CaptureHub.App.Models;

namespace CaptureHub.App.Services.Abstractions;

public interface ISettingsService
{
	AppSettings Current { get; }

	event EventHandler<AppSettings>? SettingsChanged;

	Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default(CancellationToken));
}
