using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace CaptureHub.App.ViewModels.Infrastructure;

public sealed class AsyncRelayCommand : ICommand
{
	private readonly Func<CancellationToken, Task> _execute;

	private readonly Func<bool>? _canExecute;

	private readonly Action<Exception>? _onException;

	private CancellationTokenSource? _cts;

	private bool _isExecuting;

	public bool IsExecuting => _isExecuting;

	public event EventHandler? CanExecuteChanged;

	public AsyncRelayCommand(Func<CancellationToken, Task> execute, Func<bool>? canExecute = null, Action<Exception>? onException = null)
	{
		_execute = execute ?? throw new ArgumentNullException("execute");
		_canExecute = canExecute;
		_onException = onException;
	}

	public bool CanExecute(object? parameter)
	{
		if (!_isExecuting)
		{
			return _canExecute?.Invoke() ?? true;
		}
		return false;
	}

	public async void Execute(object? parameter)
	{
		await ExecuteAsync();
	}

	public async Task ExecuteAsync()
	{
		if (!CanExecute(null))
		{
			return;
		}
		CancellationTokenSource cts = (_cts = new CancellationTokenSource());
		_isExecuting = true;
		RaiseCanExecuteChanged();
		try
		{
			await _execute(cts.Token);
		}
		catch (OperationCanceledException) when (cts.IsCancellationRequested)
		{
		}
		catch (Exception obj)
		{
			_onException?.Invoke(obj);
		}
		finally
		{
			_isExecuting = false;
			if (_cts == cts)
			{
				_cts = null;
			}
			cts.Dispose();
			RaiseCanExecuteChanged();
		}
	}

	public void Cancel()
	{
		_cts?.Cancel();
	}

	public void RaiseCanExecuteChanged()
	{
		this.CanExecuteChanged?.Invoke(this, EventArgs.Empty);
	}
}
