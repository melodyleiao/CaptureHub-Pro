using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Runtime.InteropServices;
using CaptureHub.App.Models;
using CaptureHub.App.Services.Abstractions;

namespace CaptureHub.App.Views;

/// <summary>
/// 全屏框选覆盖层：把进入框选时冻结的桌面画面铺满整个虚拟桌面，
/// 拖动鼠标划出高亮矩形，松开即完成，右键或 Esc 取消。
/// </summary>
public sealed class SelectionOverlayWindow : Window
{
    private const int MinimumSidePixels = 8;

    private readonly CapturedScreen _frame;
    private readonly Grid _root;
    private readonly Canvas _canvas;
    private readonly Rectangle _shadeTop;
    private readonly Rectangle _shadeBottom;
    private readonly Rectangle _shadeLeft;
    private readonly Rectangle _shadeRight;
    private readonly Rectangle _selectionBorder;
    private readonly Rectangle _selectionInnerBorder;
    private readonly Border _sizeBadge;
    private readonly TextBlock _sizeText;
    private readonly Border _hintBar;

    private Point _startPixel;
    private bool _dragging;
    private CaptureRegion _current;

    public CaptureRegion? Result { get; private set; }

    public SelectionOverlayWindow(CapturedScreen frame, RegionSelectionPurpose purpose)
    {
        _frame = frame ?? throw new ArgumentNullException(nameof(frame));
        if (frame.Width <= 0 || frame.Height <= 0 || frame.BgraPixels == null)
        {
            throw new ArgumentException("frame is invalid", nameof(frame));
        }

        Title = "CaptureHub Pro · 框选";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        AllowsTransparency = false;
        Background = Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        Cursor = Cursors.Cross;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        BitmapSource bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null, frame.BgraPixels, frame.Stride);
        bitmap.Freeze();
        var image = new Image
        {
            Source = bitmap,
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false
        };

        _root = new Grid { ClipToBounds = true, Background = Brushes.Black };
        _root.Children.Add(image);

        _canvas = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        _root.Children.Add(_canvas);

        SolidColorBrush shadeBrush = new SolidColorBrush(Color.FromArgb(0xB4, 6, 12, 24));
        shadeBrush.Freeze();
        _shadeTop = MakeRect(shadeBrush);
        _shadeBottom = MakeRect(shadeBrush);
        _shadeLeft = MakeRect(shadeBrush);
        _shadeRight = MakeRect(shadeBrush);
        foreach (Rectangle shade in new[] { _shadeTop, _shadeBottom, _shadeLeft, _shadeRight })
        {
            _canvas.Children.Add(shade);
        }

        SolidColorBrush borderBrush = new SolidColorBrush(Color.FromRgb(0x4D, 0xA3, 0xFF));
        borderBrush.Freeze();
        _selectionBorder = new Rectangle
        {
            Stroke = borderBrush,
            StrokeThickness = 2.5,
            Fill = Brushes.Transparent,
            Visibility = Visibility.Collapsed
        };
        SolidColorBrush innerBrush = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
        innerBrush.Freeze();
        _selectionInnerBorder = new Rectangle
        {
            Stroke = innerBrush,
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 4, 4 },
            Visibility = Visibility.Collapsed
        };
        _canvas.Children.Add(_selectionBorder);
        _canvas.Children.Add(_selectionInnerBorder);

        _sizeText = new TextBlock { Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Consolas, Microsoft YaHei UI") };
        _sizeBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE0, 15, 23, 42)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 4, 9, 4),
            Child = _sizeText,
            Visibility = Visibility.Collapsed
        };
        _canvas.Children.Add(_sizeBadge);

        string hint = purpose == RegionSelectionPurpose.Recording
            ? "拖动框选录制区域 · 松开后开始录制 · 右键 / Esc 取消"
            : "拖动框选截图区域 · 松开完成并保存 PNG · 右键 / Esc 取消";
        var hintText = new TextBlock { Text = hint, Foreground = Brushes.White, FontSize = 14, FontFamily = new FontFamily("Microsoft YaHei UI") };
        _hintBar = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xDD, 15, 23, 42)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 8, 16, 8),
            Child = hintText,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 24, 0, 0),
            IsHitTestVisible = false
        };
        _root.Children.Add(_hintBar);

        Content = _root;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        SizeChanged += (_, _) => UpdateVisuals();
        PreviewMouseLeftButtonDown += OnMouseLeftDown;
        PreviewMouseMove += OnMouseMove;
        PreviewMouseLeftButtonUp += OnMouseLeftUp;
        PreviewMouseRightButtonDown += OnMouseRightDown;
        PreviewKeyDown += OnOverlayKeyDown;
        Closed += (_, _) =>
        {
            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }
        };
    }

    private static Rectangle MakeRect(Brush brush) => new Rectangle { Fill = brush, Width = 0, Height = 0 };

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        int left = GetSystemMetrics(76);
        int top = GetSystemMetrics(77);
        int width = GetSystemMetrics(78);
        int height = GetSystemMetrics(79);
        if (width > 0 && height > 0)
        {
            SetWindowPos(hwnd, new nint(-1), left, top, width, height, 0x0040);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateVisuals();
        Activate();
        Focus();
        Keyboard.Focus(this);
    }

    private Point ToPixel(MouseEventArgs e)
    {
        Point pos = e.GetPosition(_root);
        double sx = _frame.Width / Math.Max(1.0, _root.ActualWidth);
        double sy = _frame.Height / Math.Max(1.0, _root.ActualHeight);
        return new Point(pos.X * sx, pos.Y * sy);
    }

    private void OnMouseLeftDown(object sender, MouseButtonEventArgs e)
    {
        if (_frame == null)
        {
            return;
        }
        Point start = ToPixel(e);
        _startPixel = new Point(CaptureRegion.ClampPixel(start.X, _frame.Width), CaptureRegion.ClampPixel(start.Y, _frame.Height));
        _current = default;
        _dragging = true;
        CaptureMouse();
        UpdateVisuals();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }
        Point current = ToPixel(e);
        int x2 = CaptureRegion.ClampPixel(current.X, _frame.Width);
        int y2 = CaptureRegion.ClampPixel(current.Y, _frame.Height);
        _current = CaptureRegion.FromPoints((int)Math.Round(_startPixel.X), (int)Math.Round(_startPixel.Y), x2, y2);
        UpdateVisuals();
        e.Handled = true;
    }

    private void OnMouseLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }
        _dragging = false;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
        Point current = ToPixel(e);
        int x2 = CaptureRegion.ClampPixel(current.X, _frame.Width);
        int y2 = CaptureRegion.ClampPixel(current.Y, _frame.Height);
        _current = CaptureRegion.FromPoints((int)Math.Round(_startPixel.X), (int)Math.Round(_startPixel.Y), x2, y2);
        if (_current.Width >= MinimumSidePixels && _current.Height >= MinimumSidePixels)
        {
            Result = _current;
            Close();
        }
        else
        {
            // 太小的误触不结束框选，清空后让用户重新拖拽。
            _current = default;
            UpdateVisuals();
        }
        e.Handled = true;
    }

    private void OnMouseRightDown(object sender, MouseButtonEventArgs e)
    {
        Cancel();
        e.Handled = true;
    }

    private void OnOverlayKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Cancel();
            e.Handled = true;
        }
    }

    public void Cancel()
    {
        Result = null;
        _dragging = false;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
        if (IsLoaded)
        {
            Close();
        }
    }

    public void CancelFromToken()
    {
        if (!IsLoaded)
        {
            return;
        }
        Cancel();
    }

    private void UpdateVisuals()
    {
        double w = _root.ActualWidth;
        double h = _root.ActualHeight;
        if (w <= 0 || h <= 0)
        {
            return;
        }
        if (_current.IsEmpty)
        {
            SetRect(_shadeTop, 0, 0, w, h);
            SetRect(_shadeBottom, 0, 0, 0, 0);
            SetRect(_shadeLeft, 0, 0, 0, 0);
            SetRect(_shadeRight, 0, 0, 0, 0);
            _selectionBorder.Visibility = Visibility.Collapsed;
            _selectionInnerBorder.Visibility = Visibility.Collapsed;
            _sizeBadge.Visibility = Visibility.Collapsed;
            return;
        }
        double sx = w / _frame.Width;
        double sy = h / _frame.Height;
        double left = _current.X * sx;
        double top = _current.Y * sy;
        double width = _current.Width * sx;
        double height = _current.Height * sy;
        SetRect(_shadeTop, 0, 0, w, top);
        SetRect(_shadeBottom, 0, top + height, w, Math.Max(0, h - top - height));
        SetRect(_shadeLeft, 0, top, left, height);
        SetRect(_shadeRight, left + width, top, Math.Max(0, w - left - width), height);

        PositionRectangle(_selectionBorder, left, top, width, height, 1.25);
        PositionRectangle(_selectionInnerBorder, left + 2, top + 2, Math.Max(0, width - 4), Math.Max(0, height - 4), 1);
        _selectionBorder.Visibility = Visibility.Visible;
        _selectionInnerBorder.Visibility = Visibility.Visible;

        _sizeText.Text = $"{_current.Width} × {_current.Height}";
        _sizeBadge.Visibility = Visibility.Visible;
        _sizeBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double badgeWidth = _sizeBadge.DesiredSize.Width;
        double badgeHeight = _sizeBadge.DesiredSize.Height;
        double badgeLeft = left;
        double badgeTop = top - badgeHeight - 8;
        if (badgeTop < 64)
        {
            badgeTop = top + 8;
        }
        if (badgeLeft + badgeWidth > w - 4)
        {
            badgeLeft = Math.Max(4, w - badgeWidth - 4);
        }
        Canvas.SetLeft(_sizeBadge, badgeLeft);
        Canvas.SetTop(_sizeBadge, badgeTop);
    }

    private static void SetRect(Rectangle rectangle, double left, double top, double width, double height)
    {
        Canvas.SetLeft(rectangle, left);
        Canvas.SetTop(rectangle, top);
        rectangle.Width = Math.Max(0, width);
        rectangle.Height = Math.Max(0, height);
    }

    private static void PositionRectangle(Rectangle rectangle, double left, double top, double width, double height, double thickness)
    {
        Canvas.SetLeft(rectangle, left);
        Canvas.SetTop(rectangle, top);
        rectangle.Width = Math.Max(0, width);
        rectangle.Height = Math.Max(0, height);
        rectangle.StrokeThickness = thickness;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
}
