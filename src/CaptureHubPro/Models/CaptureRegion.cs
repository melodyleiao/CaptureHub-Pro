using System;

namespace CaptureHub.App.Models;

/// <summary>以物理像素表示的矩形区域（X/Y 通常为虚拟桌面或所在显示器的相对坐标）。</summary>
public readonly record struct CaptureRegion(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public int Right => X + Width;

    public int Bottom => Y + Height;

    /// <summary>由拖拽的两点构造规范化矩形，自动处理向左/向上拖动。</summary>
    public static CaptureRegion FromPoints(int x1, int y1, int x2, int y2)
    {
        int left = Math.Min(x1, x2);
        int top = Math.Min(y1, y2);
        int right = Math.Max(x1, x2);
        int bottom = Math.Max(y1, y2);
        return new CaptureRegion(left, top, right - left, bottom - top);
    }

    /// <summary>把相对坐标 clamp 到 [0,max]，结果包含端点 max。</summary>
    public static int ClampPixel(double value, int max)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return 0;
        }
        int rounded = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return Math.Clamp(rounded, 0, max);
    }

    /// <summary>将矩形裁剪到给定边界内；完全不相交时返回空区域。</summary>
    public CaptureRegion IntersectWith(int boundX, int boundY, int boundWidth, int boundHeight)
    {
        int left = Math.Max(X, boundX);
        int top = Math.Max(Y, boundY);
        int right = Math.Min(Right, boundX + boundWidth);
        int bottom = Math.Min(Bottom, boundY + boundHeight);
        return right <= left || bottom <= top ? default : new CaptureRegion(left, top, right - left, bottom - top);
    }

    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;

    public bool IsInside(int boundX, int boundY, int boundWidth, int boundHeight)
        => X >= boundX && Y >= boundY && Right <= boundX + boundWidth && Bottom <= boundY + boundHeight;
}

/// <summary>框选结果：Frame 为冻结的整屏画面，VirtualRegion 为帧内像素矩形，PhysicalRegion 为虚拟桌面物理屏幕坐标。</summary>
public sealed record RegionSelection(CapturedScreen Frame, CaptureRegion VirtualRegion, CaptureRegion PhysicalRegion);
