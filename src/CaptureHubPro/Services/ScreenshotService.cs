using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CaptureHub.App.Models;
using CaptureHub.App.Services.Abstractions;

namespace CaptureHub.App.Services;

public sealed class ScreenshotService : IScreenshotService, IDisposable
{
	private static readonly byte[] PngSignature = new byte[8] { 137, 80, 78, 71, 13, 10, 26, 10 };

	private static readonly uint[] CrcTable = CreateCrcTable();

	private readonly IScreenCaptureSource _captureSource;

	private readonly ISettingsService _settingsService;

	private readonly IDirectoryRuleService _directoryRules;

	private readonly Func<DateTimeOffset> _clock;

	private readonly IRegionCaptureService? _regionService;

	private readonly SemaphoreSlim _captureGate = new SemaphoreSlim(1, 1);

	private bool _disposed;

	public ScreenshotService(IScreenCaptureSource captureSource, ISettingsService settingsService, IDirectoryRuleService directoryRules, Func<DateTimeOffset>? clock = null, IRegionCaptureService? regionService = null)
	{
		_captureSource = captureSource ?? throw new ArgumentNullException("captureSource");
		_settingsService = settingsService ?? throw new ArgumentNullException("settingsService");
		_directoryRules = directoryRules ?? throw new ArgumentNullException("directoryRules");
		_clock = clock ?? ((Func<DateTimeOffset>)(() => DateTimeOffset.Now));
		_regionService = regionService;
	}

	public async Task<ScreenshotResult> CaptureAsync(CancellationToken cancellationToken = default(CancellationToken))
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await _captureGate.WaitAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			DirectoryRuleResult paths = RequireValidPaths();
			CapturedScreen screen = await CaptureFullAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			ValidateCapturedFrame(screen);
			return await EncodeAndSaveAsync(screen, paths, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		}
		finally
		{
			_captureGate.Release();
		}
	}

	/// <summary>框选截图：冻结虚拟桌面 → 覆盖层拖拽选区 → 按选区裁剪像素 → 无损 PNG 保存。取消时返回 null。</summary>
	public async Task<ScreenshotResult?> CaptureRegionInteractiveAsync(CancellationToken cancellationToken = default(CancellationToken))
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		IRegionCaptureService regionService = _regionService ?? throw new ScreenshotException(ScreenshotErrorCode.CaptureFailed, "框选服务未初始化，无法框选截图。");
		await _captureGate.WaitAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			DirectoryRuleResult paths = RequireValidPaths();
			RegionSelection? selection;
			try
			{
				selection = await regionService.SelectAsync(RegionSelectionPurpose.Screenshot, _settingsService.Current.Screenshot.CaptureCursor, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (ScreenshotException)
			{
				throw;
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				throw new ScreenshotException(ScreenshotErrorCode.CaptureFailed, "框选截图失败：" + ex.Message, ex);
			}
			if (selection == null)
			{
				return null;
			}
			ValidateCapturedFrame(selection.Frame);
			CapturedScreen cropped = CropFrame(selection.Frame, selection.VirtualRegion);
			return await EncodeAndSaveAsync(cropped, paths, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		}
		finally
		{
			_captureGate.Release();
		}
	}

	/// <summary>把 BGRA 帧按像素矩形裁剪成紧致排列的新帧（4 字节/像素，行跨度 = 宽 × 4）。</summary>
	public static CapturedScreen CropFrame(CapturedScreen frame, CaptureRegion region)
	{
		ValidateCapturedFrame(frame);
		CaptureRegion clamped = region.IntersectWith(0, 0, frame.Width, frame.Height);
		if (clamped.IsEmpty)
		{
			throw new ScreenshotException(ScreenshotErrorCode.CaptureFailed, "选区为空或超出画面范围，无法截图。");
		}
		int rowBytes = checked(clamped.Width * 4);
		byte[] pixels = new byte[checked(rowBytes * clamped.Height)];
		for (int row = 0; row < clamped.Height; row++)
		{
			int sourceOffset = checked((clamped.Y + row) * frame.Stride + clamped.X * 4);
			Buffer.BlockCopy(frame.BgraPixels, sourceOffset, pixels, row * rowBytes, rowBytes);
		}
		return new CapturedScreen(clamped.Width, clamped.Height, rowBytes, pixels);
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			_captureGate.Dispose();
		}
	}

	private DirectoryRuleResult RequireValidPaths()
	{
		DirectoryRuleResult paths = _directoryRules.Evaluate(_settingsService.Current.MediaRootPath);
		if (!paths.IsValid)
		{
			throw new ScreenshotException(ScreenshotErrorCode.InvalidRoot, "保存位置无效：" + paths.ErrorMessage);
		}
		return paths;
	}

	private async Task<CapturedScreen> CaptureFullAsync(CancellationToken cancellationToken)
	{
		try
		{
			return await _captureSource.CaptureAsync(_settingsService.Current.Screenshot, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (ScreenshotException)
		{
			throw;
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			throw new ScreenshotException(ScreenshotErrorCode.CaptureFailed, "屏幕画面采集失败：" + ex.Message, ex);
		}
	}

	private async Task<ScreenshotResult> EncodeAndSaveAsync(CapturedScreen screen, DirectoryRuleResult paths, CancellationToken cancellationToken)
	{
		DateTimeOffset timestamp = _clock();
		byte[] pngBytes;
		try
		{
			pngBytes = await Task.Run(() => EncodePng(screen), CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (ScreenshotException)
		{
			throw;
		}
		catch (OutOfMemoryException innerException)
		{
			throw new ScreenshotException(ScreenshotErrorCode.EncodeFailed, "内存不足，无法编码截图。", innerException);
		}
		catch (OverflowException innerException2)
		{
			throw new ScreenshotException(ScreenshotErrorCode.EncodeFailed, "截图尺寸超出可编码范围，未生成文件。", innerException2);
		}
		catch (Exception ex6)
		{
			throw new ScreenshotException(ScreenshotErrorCode.EncodeFailed, "PNG 无损编码失败：" + ex6.Message, ex6);
		}
		cancellationToken.ThrowIfCancellationRequested();
		return await Task.Run(() => WriteVerifiedNewFile(paths.PhotosPath, timestamp, screen.Width, screen.Height, pngBytes), CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
	}

	private static void ValidateCapturedFrame(CapturedScreen screen)
	{
		if ((object)screen == null || screen.BgraPixels == null)
		{
			throw new ScreenshotException(ScreenshotErrorCode.CaptureFailed, "捕获服务未返回画面像素。");
		}
		if (screen.Width <= 0 || screen.Height <= 0)
		{
			throw new ScreenshotException(ScreenshotErrorCode.CaptureFailed, $"捕获服务返回了无效的屏幕尺寸（{screen.Width}×{screen.Height}）。");
		}
		long num;
		long num2;
		checked
		{
			try
			{
				num = unchecked((long)screen.Width) * 4L;
				num2 = unchecked((long)screen.Stride) * unchecked((long)screen.Height);
			}
			catch (OverflowException innerException)
			{
				throw new ScreenshotException(ScreenshotErrorCode.CaptureFailed, "捕获帧尺寸过大，无法安全处理。", innerException);
			}
		}
		if (screen.Stride < num || screen.Stride % 4 != 0 || screen.BgraPixels.LongLength != num2)
		{
			throw new ScreenshotException(ScreenshotErrorCode.CaptureFailed, $"捕获帧数据不完整（尺寸 {screen.Width}×{screen.Height}，行跨度 {screen.Stride}，实际 {screen.BgraPixels.LongLength} 字节）。");
		}
	}

	private static byte[] EncodePng(CapturedScreen screen)
	{
		int num = checked(screen.Width * 4);
		byte[] array;
		if (screen.Stride == num)
		{
			array = screen.BgraPixels;
		}
		else
		{
			array = new byte[checked(num * screen.Height)];
			for (int i = 0; i < screen.Height; i++)
			{
				Buffer.BlockCopy(screen.BgraPixels, checked(i * screen.Stride), array, i * num, num);
			}
		}
		BitmapSource bitmapSource = BitmapSource.Create(screen.Width, screen.Height, 96.0, 96.0, PixelFormats.Bgr32, null, array, num);
		bitmapSource.Freeze();
		PngBitmapEncoder pngBitmapEncoder = new PngBitmapEncoder();
		pngBitmapEncoder.Frames.Add(BitmapFrame.Create(bitmapSource));
		using MemoryStream memoryStream = new MemoryStream();
		pngBitmapEncoder.Save(memoryStream);
		return memoryStream.ToArray();
	}

	private static ScreenshotResult WriteVerifiedNewFile(string photosDirectory, DateTimeOffset timestamp, int width, int height, byte[] pngBytes)
	{
		try
		{
			Directory.CreateDirectory(photosDirectory);
		}
		catch (Exception ex) when (((ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException) ? 1 : 0) != 0)
		{
			throw MapDirectoryCreationFailure(photosDirectory, ex);
		}
		string text = timestamp.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
		for (int i = 0; i < 10000; i++)
		{
			string text2 = ((i == 0) ? ("Screenshot_" + text + ".png") : $"Screenshot_{text}_{i:D2}.png");
			string text3 = Path.Combine(photosDirectory, text2);
			if (File.Exists(text3))
			{
				continue;
			}
			string text4 = Path.Combine(photosDirectory, $".{text2}.{Guid.NewGuid():N}.tmp");
			bool flag = false;
			try
			{
				using (FileStream fileStream = new FileStream(text4, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough | FileOptions.SequentialScan))
				{
					fileStream.Write(pngBytes, 0, pngBytes.Length);
					fileStream.Flush(flushToDisk: true);
				}
				byte[] array = File.ReadAllBytes(text4);
				if (!((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)pngBytes))
				{
					throw new ScreenshotException(ScreenshotErrorCode.VerificationFailed, "截图写入后的内容校验不一致，已放弃保存。");
				}
				VerifyPngContainer(array, width, height);
				VerifyWpfDecode(array, width, height);
				try
				{
					File.Move(text4, text3, overwrite: false);
				}
				catch (IOException) when (File.Exists(text3))
				{
					goto end_IL_0134;
				}
				flag = true;
				FileInfo fileInfo = new FileInfo(text3);
				if (!fileInfo.Exists || fileInfo.Length != pngBytes.Length)
				{
					TryDeleteOwnNewFile(text3);
					throw new ScreenshotException(ScreenshotErrorCode.VerificationFailed, "最终截图文件的大小与校验结果不一致，已撤回该文件。");
				}
				return new ScreenshotResult(fileInfo.Name, timestamp)
				{
					FilePath = fileInfo.FullName,
					PixelWidth = width,
					PixelHeight = height,
					FileSizeBytes = fileInfo.Length
				};
				end_IL_0134:;
			}
			catch (ScreenshotException)
			{
				throw;
			}
			catch (Exception ex4) when (((ex4 is IOException || ex4 is UnauthorizedAccessException || ex4 is ArgumentException || ex4 is NotSupportedException || ex4 is OverflowException) ? 1 : 0) != 0)
			{
				throw MapWriteFailure(text3, ex4);
			}
			finally
			{
				if (!flag)
				{
					TryDeleteOwnNewFile(text4);
				}
			}
		}
		throw new ScreenshotException(ScreenshotErrorCode.WriteFailed, "同一秒内的截图文件名已用完，未能生成新文件，请稍后重试。");
	}

	private static void VerifyPngContainer(ReadOnlySpan<byte> png, int expectedWidth, int expectedHeight)
	{
		if (!png.StartsWith(PngSignature))
		{
			throw InvalidPng("文件缺少 PNG 签名");
		}
		int num = PngSignature.Length;
		int num2 = 0;
		bool flag = false;
		int num3 = 0;
		while (num < png.Length)
		{
			if (png.Length - num < 12)
			{
				throw InvalidPng("PNG 数据块头不完整");
			}
			uint num4 = ReadBigEndianUInt32(png.Slice(num, 4));
			if (num4 > int.MaxValue || (long)num4 + 12L > png.Length - num)
			{
				throw InvalidPng("PNG 数据块长度超出文件范围");
			}
			ReadOnlySpan<byte> bytes = png.Slice(num + 4, checked((int)num4 + 4));
			uint num5 = ReadBigEndianUInt32(png.Slice(num + 8 + (int)num4, 4));
			if (ComputeCrc32(bytes) != num5)
			{
				throw InvalidPng("PNG 数据块 CRC 校验失败");
			}
			ReadOnlySpan<byte> span = bytes.Slice(0, 4);
			if (num2 == 0)
			{
				if (!span.SequenceEqual("IHDR"u8) || num4 != 13)
				{
					throw InvalidPng("PNG 首个数据块不是有效的 IHDR");
				}
				uint num6 = ReadBigEndianUInt32(bytes.Slice(4, 4));
				uint num7 = ReadBigEndianUInt32(bytes.Slice(8, 4));
				if (num6 != (uint)expectedWidth || num7 != (uint)expectedHeight)
				{
					throw InvalidPng($"PNG 声明尺寸 {num6}×{num7} 与捕获尺寸 {expectedWidth}×{expectedHeight} 不一致");
				}
			}
			else if (span.SequenceEqual("IDAT"u8))
			{
				num3++;
			}
			else if (span.SequenceEqual("IEND"u8))
			{
				if (num4 != 0)
				{
					throw InvalidPng("PNG IEND 数据块长度异常");
				}
				flag = true;
				num += 12;
				break;
			}
			num += checked((int)num4 + 12);
			num2++;
		}
		if (num2 == 0 || num3 == 0 || !flag || num != png.Length)
		{
			throw InvalidPng("PNG 缺少完整的图像数据或结束标记");
		}
	}

	private static void VerifyWpfDecode(byte[] pngBytes, int expectedWidth, int expectedHeight)
	{
		try
		{
			using MemoryStream bitmapStream = new MemoryStream(pngBytes, writable: false);
			PngBitmapDecoder pngBitmapDecoder = new PngBitmapDecoder(bitmapStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
			if (pngBitmapDecoder.Frames.Count != 1)
			{
				throw InvalidPng("解码后的帧数不是 1");
			}
			BitmapFrame bitmapFrame = pngBitmapDecoder.Frames[0];
			if (bitmapFrame.PixelWidth != expectedWidth || bitmapFrame.PixelHeight != expectedHeight)
			{
				throw InvalidPng("解码后的像素尺寸与捕获尺寸不一致");
			}
			int num = checked(bitmapFrame.PixelWidth * bitmapFrame.Format.BitsPerPixel + 7) / 8;
			byte[] pixels = new byte[checked(num * bitmapFrame.PixelHeight)];
			bitmapFrame.CopyPixels(pixels, num, 0);
		}
		catch (ScreenshotException)
		{
			throw;
		}
		catch (Exception ex2) when (((ex2 is NotSupportedException || ex2 is FileFormatException || ex2 is IOException || ex2 is OverflowException || ex2 is OutOfMemoryException || ex2 is ArgumentException || ex2 is InvalidOperationException) ? 1 : 0) != 0)
		{
			throw new ScreenshotException(ScreenshotErrorCode.VerificationFailed, "PNG 完整性检查失败，解码器未能还原图像：" + ex2.Message, ex2);
		}
	}

	private static ScreenshotException InvalidPng(string detail)
	{
		return new ScreenshotException(ScreenshotErrorCode.VerificationFailed, "PNG 完整性检查未通过：" + detail + "。未生成截图文件。");
	}

	private static ScreenshotException MapDirectoryCreationFailure(string path, Exception exception)
	{
		if (exception is UnauthorizedAccessException || (exception.HResult & 0xFFFF) == 5)
		{
			return new ScreenshotException(ScreenshotErrorCode.AccessDenied, "无法创建截图保存目录，系统拒绝写入：" + path, exception);
		}
		if (IsDiskSpaceFailure(exception))
		{
			return new ScreenshotException(ScreenshotErrorCode.DiskFull, "磁盘空间或配额不足，无法创建截图保存目录。请清理空间后重试。", exception);
		}
		return new ScreenshotException(ScreenshotErrorCode.DirectoryCreationFailed, "无法创建截图保存目录：" + path + "。" + exception.Message, exception);
	}

	private static ScreenshotException MapWriteFailure(string finalPath, Exception exception)
	{
		int num = exception.HResult & 0xFFFF;
		if (exception is UnauthorizedAccessException || num == 5)
		{
			return new ScreenshotException(ScreenshotErrorCode.AccessDenied, "无法写入截图：保存位置没有写入权限，或目标文件正被占用。" + finalPath, exception);
		}
		if (IsDiskSpaceFailure(exception))
		{
			return new ScreenshotException(ScreenshotErrorCode.DiskFull, "磁盘空间或配额不足，截图的临时文件已清理，未生成不完整的 PNG。请释放空间后重试。", exception);
		}
		bool flag = exception is PathTooLongException;
		if (!flag)
		{
			bool flag2 = ((num == 111 || num == 206) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			return new ScreenshotException(ScreenshotErrorCode.PathTooLong, "截图保存路径过长，系统未能写入：" + finalPath, exception);
		}
		return new ScreenshotException(ScreenshotErrorCode.WriteFailed, $"截图写入失败（系统错误 0x{exception.HResult:X8}）：{exception.Message}", exception);
	}

	private static bool IsDiskSpaceFailure(Exception exception)
	{
		if (!(exception is IOException))
		{
			return false;
		}
		int num = exception.HResult & 0xFFFF;
		if (num == 39 || num == 112 || num == 534)
		{
			return true;
		}
		return false;
	}

	private static void TryDeleteOwnNewFile(string path)
	{
		try
		{
			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		catch (Exception ex) when (((ex is IOException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
		{
		}
	}

	private static uint ReadBigEndianUInt32(ReadOnlySpan<byte> bytes)
	{
		return (uint)((bytes[0] << 24) | (bytes[1] << 16) | (bytes[2] << 8) | bytes[3]);
	}

	private static uint ComputeCrc32(ReadOnlySpan<byte> bytes)
	{
		uint num = uint.MaxValue;
		ReadOnlySpan<byte> readOnlySpan = bytes;
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			byte b = readOnlySpan[i];
			num = CrcTable[(num ^ b) & 0xFF] ^ (num >> 8);
		}
		return num ^ 0xFFFFFFFFu;
	}

	private static uint[] CreateCrcTable()
	{
		uint[] array = new uint[256];
		for (uint num = 0u; num < array.Length; num++)
		{
			uint num2 = num;
			for (int i = 0; i < 8; i++)
			{
				num2 = (((num2 & 1) != 0) ? (0xEDB88320u ^ (num2 >> 1)) : (num2 >> 1));
			}
			array[num] = num2;
		}
		return array;
	}
}
