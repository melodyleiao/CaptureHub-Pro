using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace CaptureHub.App.Services;

public static class Mp4Inspector
{
	private sealed class TrackInfo
	{
		public List<string> VideoCodecs { get; } = new List<string>();

		public List<string> AudioCodecs { get; } = new List<string>();

		public int Width { get; set; }

		public int Height { get; set; }
	}

	private const int MaxMoovBytes = 67108864;

	private static readonly HashSet<string> ContainerBoxes = new HashSet<string>(StringComparer.Ordinal) { "moov", "trak", "mdia", "minf", "stbl" };

	private static readonly HashSet<string> H264Codes = new HashSet<string>(StringComparer.Ordinal) { "avc1", "avc3" };

	private static readonly HashSet<string> AacCodes = new HashSet<string>(StringComparer.Ordinal) { "mp4a" };

	public static Mp4Inspection Inspect(string path, bool requireAudio = true)
	{
		try
		{
			using FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
			long length = fileStream.Length;
			if (length < 1024)
			{
				return Invalid($"文件过小（{length} 字节）。");
			}
			long num = 0L;
			long num2 = 0L;
			bool flag = false;
			byte[] array = null;
			Span<byte> span = stackalloc byte[16];
			long num7;
			for (; num < length; num += num7)
			{
				long num3 = length - num;
				if (num3 < 8)
				{
					return Invalid("末尾存在不完整的 MP4 数据块。");
				}
				fileStream.Position = num;
				fileStream.ReadExactly(span.Slice(0, 8));
				uint num4 = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(0, 4));
				string text = Encoding.ASCII.GetString(span.Slice(4, 4));
				long num5 = 8L;
				if (num4 == 1)
				{
					if (num3 < 16)
					{
						return Invalid("扩展 MP4 数据块头不完整。");
					}
					fileStream.ReadExactly(span.Slice(8, 8));
					ulong num6 = BinaryPrimitives.ReadUInt64BigEndian(span.Slice(8, 8));
					if (num6 > long.MaxValue)
					{
						return Invalid("MP4 数据块长度超出可处理范围。");
					}
					num7 = (long)num6;
					num5 = 16L;
				}
				else
				{
					num7 = ((num4 == 0) ? num3 : num4);
				}
				if (num7 < num5 || num7 > num3)
				{
					return Invalid("MP4 数据块 " + text + " 长度无效或文件被截断。");
				}
				switch (text)
				{
				case "ftyp":
					flag = true;
					break;
				case "mdat":
					num2 += num7 - num5;
					break;
				case "moov":
					if (num7 - num5 > 67108864)
					{
						return Invalid("MP4 索引数据异常大，未通过结构检查。");
					}
					array = new byte[num7 - num5];
					fileStream.ReadExactly(array);
					break;
				}
			}
			if (!flag)
			{
				return Invalid("缺少 MP4 文件类型头（ftyp）。");
			}
			if (array == null)
			{
				return Invalid("缺少索引与编码信息（moov），文件未完成封装。");
			}
			if (num2 <= 0)
			{
				return Invalid("文件中没有媒体数据（mdat）。");
			}
			TrackInfo trackInfo = new TrackInfo();
			Walk(array, 0, array.Length, trackInfo, 0);
			if (!trackInfo.VideoCodecs.Any((string code) => code.StartsWith("H.264", StringComparison.Ordinal)))
			{
				return Invalid("未发现 H.264 视频轨（avc1）。", trackInfo);
			}
			if (requireAudio && !trackInfo.AudioCodecs.Contains<string>("AAC", StringComparer.Ordinal))
			{
				return Invalid("未发现 AAC 音频轨（mp4a），系统声音可能没有写入。", trackInfo);
			}
			if (trackInfo.Width <= 0 || trackInfo.Height <= 0)
			{
				return Invalid("未读到有效的视频画面尺寸。", trackInfo);
			}
			return new Mp4Inspection(IsValid: true, null, trackInfo.VideoCodecs, trackInfo.AudioCodecs, trackInfo.Width, trackInfo.Height);
		}
		catch (Exception ex) when (((ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException) ? 1 : 0) != 0)
		{
			return Invalid("读取视频进行完整性检查失败：" + ex.Message);
		}
	}

	private static Mp4Inspection Invalid(string error, TrackInfo? info = null)
	{
		return new Mp4Inspection(IsValid: false, error, info?.VideoCodecs ?? new List<string>(), info?.AudioCodecs ?? new List<string>(), info?.Width ?? 0, info?.Height ?? 0);
	}

	private static void Walk(byte[] data, int start, int end, TrackInfo info, int depth)
	{
		if (depth > 10)
		{
			return;
		}
		int num = start;
		while (num + 8 <= end)
		{
			long num2 = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(num, 4));
			string text = Encoding.ASCII.GetString(data, num + 4, 4);
			int num3 = 8;
			switch (num2)
			{
			case 1L:
			{
				if (num + 16 > end)
				{
					return;
				}
				ulong num4 = BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(num + 8, 8));
				if (num4 > int.MaxValue)
				{
					return;
				}
				num2 = (long)num4;
				num3 = 16;
				break;
			}
			case 0L:
				num2 = end - num;
				break;
			}
			if (num2 < num3 || num + num2 > end)
			{
				break;
			}
			int num5 = num + (int)num2;
			if (ContainerBoxes.Contains(text))
			{
				Walk(data, num + num3, num5, info, depth + 1);
			}
			else if (text == "stsd")
			{
				ParseSampleDescriptions(data, num + num3, num5, info);
			}
			num = num5;
		}
	}

	private static void ParseSampleDescriptions(byte[] data, int start, int end, TrackInfo info)
	{
		if (start + 8 > end)
		{
			return;
		}
		uint num = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start + 4, 4));
		int num2 = start + 8;
		for (uint num3 = 0u; num3 < num; num3++)
		{
			if (num2 + 8 > end)
			{
				break;
			}
			uint num4 = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(num2, 4));
			if (num4 < 8 || num2 + num4 > end)
			{
				break;
			}
			string text = Encoding.ASCII.GetString(data, num2 + 4, 4);
			if (H264Codes.Contains(text))
			{
				info.VideoCodecs.Add((text == "avc1") ? "H.264" : "H.264 (avc3)");
				if (num2 + 36 <= end)
				{
					ushort num5 = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(num2 + 32, 2));
					ushort num6 = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(num2 + 34, 2));
					if (num5 > 0 && num6 > 0)
					{
						info.Width = num5;
						info.Height = num6;
					}
				}
			}
			else if (AacCodes.Contains(text))
			{
				info.AudioCodecs.Add("AAC");
			}
			num2 += (int)num4;
		}
	}
}
