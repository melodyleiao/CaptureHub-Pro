using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using CaptureHub.App.ViewModels;

namespace CaptureHub.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public bool AllowClose { get; set; }

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;
        Loaded += (_, _) => UpdateMaximizeState();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!e.IsRepeat && _viewModel.HandleWindowKey(key, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (IsInitialized)
        {
            UpdateMaximizeState();
        }
    }

    private void UpdateMaximizeState()
    {
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeRestoreButton.Content = maximized ? "\uE923" : "\uE922";
        MaximizeRestoreButton.ToolTip = maximized ? "还原" : "最大化";
        WindowFrame.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.Dispose();
        base.OnClosed(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
        }
        else
        {
            base.OnClosing(e);
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeRestore_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
