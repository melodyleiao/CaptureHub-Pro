using System;
using System.Windows.Threading;
using CaptureHub.App.Services.Abstractions;

namespace CaptureHub.App.Services;

public sealed class WpfUiDispatcher : IUiDispatcher
{
	private readonly Dispatcher _dispatcher;

	public WpfUiDispatcher(Dispatcher dispatcher)
	{
		_dispatcher = dispatcher ?? throw new ArgumentNullException("dispatcher");
	}

	public void Post(Action action)
	{
		ArgumentNullException.ThrowIfNull(action, "action");
		if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
		{
			if (_dispatcher.CheckAccess())
			{
				action();
			}
			else
			{
				_dispatcher.BeginInvoke(action);
			}
		}
	}
}
