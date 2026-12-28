using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using CaptureHub.App.Models;

namespace CaptureHub.App.Converters;

public sealed class NoticeKindToBrushConverter : IValueConverter
{
	private static readonly IReadOnlyDictionary<(NoticeKind Kind, string Surface), Brush> Palette = new Dictionary<(NoticeKind, string), Brush>
	{
		[(NoticeKind.Info, "Foreground")] = Make("#1A5EAB"),
		[(NoticeKind.Success, "Foreground")] = Make("#136B50"),
		[(NoticeKind.Warning, "Foreground")] = Make("#805610"),
		[(NoticeKind.Error, "Foreground")] = Make("#AD2434"),
		[(NoticeKind.Info, "Background")] = Make("#EEF6FF"),
		[(NoticeKind.Success, "Background")] = Make("#EEF9F3"),
		[(NoticeKind.Warning, "Background")] = Make("#FFF7E7"),
		[(NoticeKind.Error, "Background")] = Make("#FFF1F2"),
		[(NoticeKind.Info, "Border")] = Make("#C8DEFA"),
		[(NoticeKind.Success, "Border")] = Make("#C1E8D4"),
		[(NoticeKind.Warning, "Border")] = Make("#EFD89F"),
		[(NoticeKind.Error, "Border")] = Make("#F0C1C8")
	};

	public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
	{
		string text;
		if (value is NoticeKind item)
		{
			text = parameter as string;
			if (!string.IsNullOrEmpty(text))
			{
				bool flag;
				switch (text)
				{
				case "Foreground":
					break;
				case "Background":
				case "Border":
					flag = true;
					goto IL_0053;
				default:
					{
						flag = false;
						goto IL_0053;
					}
					IL_0053:
					if (!flag)
					{
						text = "Foreground";
					}
					goto IL_005c;
				}
			}
			text = "Foreground";
			goto IL_005c;
		}
		goto IL_0073;
		IL_0073:
		return Palette[(NoticeKind.Info, "Foreground")];
		IL_005c:
		if (Palette.TryGetValue((item, text), out Brush value2))
		{
			return value2;
		}
		goto IL_0073;
	}

	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
	{
		throw new NotSupportedException("Brush-to-notice conversion is view-only.");
	}

	private static SolidColorBrush Make(string color)
	{
		SolidColorBrush solidColorBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
		solidColorBrush.Freeze();
		return solidColorBrush;
	}
}
