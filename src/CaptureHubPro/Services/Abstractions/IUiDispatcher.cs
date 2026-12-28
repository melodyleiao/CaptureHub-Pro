using System;

namespace CaptureHub.App.Services.Abstractions;

public interface IUiDispatcher
{
	void Post(Action action);
}
