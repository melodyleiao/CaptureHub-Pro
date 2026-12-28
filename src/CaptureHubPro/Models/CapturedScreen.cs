namespace CaptureHub.App.Models;

public sealed record CapturedScreen(int Width, int Height, int Stride, byte[] BgraPixels);
