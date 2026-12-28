using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using CaptureHub.App.ViewModels;

namespace CaptureHub.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;
    private bool _hasClosed;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;
        _viewModel.Applied += OnSettingsApplied;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!e.IsRepeat && _viewModel.HandleCaptureKey(key, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel)
        {
            _hasClosed = true;
            _viewModel.CancelPendingOperations();
            _viewModel.Dispose();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.Applied -= OnSettingsApplied;
        base.OnClosed(e);
    }

    private void OnSettingsApplied(object? sender, EventArgs e)
    {
        if (!_hasClosed && IsVisible)
        {
            DialogResult = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.CancelCapture();
        if (IsVisible)
        {
            DialogResult = false;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
