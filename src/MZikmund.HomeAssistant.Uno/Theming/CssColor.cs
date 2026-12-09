using System.Globalization;
using Windows.UI;

namespace MZikmund.HomeAssistant.Uno.Theming;

/// <summary>
/// Parses the CSS color formats Home Assistant themes use: #rgb, #rgba, #rrggbb, #rrggbbaa, rgb() and rgba().
/// </summary>
public static class CssColor
{
	public static Color? Parse(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return null;
		}

		var text = value.Trim();
		if (text.StartsWith('#'))
		{
			return ParseHex(text[1..]);
		}

		if (text.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
		{
			return ParseRgb(text);
		}

		return null;
	}

	private static Color? ParseHex(string hex)
	{
		if (hex.Length is 3 or 4)
		{
			hex = string.Concat(hex.Select(c => new string(c, 2)));
		}

		if (hex.Length is not (6 or 8) || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
		{
			return null;
		}

		return hex.Length == 6
			? Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v)
			: Color.FromArgb((byte)v, (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8));
	}

	private static Color? ParseRgb(string text)
	{
		var open = text.IndexOf('(');
		var close = text.LastIndexOf(')');
		if (open < 0 || close <= open)
		{
			return null;
		}

		var parts = text[(open + 1)..close]
			.Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		if (parts.Length is not (3 or 4))
		{
			return null;
		}

		var channels = new byte[3];
		for (var i = 0; i < 3; i++)
		{
			if (!TryChannel(parts[i], 255, out channels[i]))
			{
				return null;
			}
		}

		byte alpha = 255;
		if (parts.Length == 4 && !TryChannel(parts[3], 1, out alpha))
		{
			return null;
		}

		return Color.FromArgb(alpha, channels[0], channels[1], channels[2]);
	}

	private static bool TryChannel(string part, double max, out byte value)
	{
		value = 0;
		var percent = part.EndsWith('%');
		if (!double.TryParse(percent ? part[..^1] : part, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
		{
			return false;
		}

		var fraction = percent ? number / 100 : number / max;
		value = (byte)Math.Round(Math.Clamp(fraction, 0, 1) * 255);
		return true;
	}
}
