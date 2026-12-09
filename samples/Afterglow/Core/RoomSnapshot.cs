using System.Globalization;
using System.Text;

namespace Afterglow.Core;

public readonly record struct Rgb(byte R, byte G, byte B)
{
	/// <summary>The default for lights that report no color: a warm incandescent white.</summary>
	public static Rgb Warm { get; } = new(255, 176, 102);

	public static Rgb Black { get; } = new(0, 0, 0);

	public Rgb Lerp(Rgb to, double t) => new(Mix(R, to.R, t), Mix(G, to.G, t), Mix(B, to.B, t));

	/// <summary>Approximate color of a black body at <paramref name="kelvin"/> (Tanner Helland's fit).</summary>
	public static Rgb FromKelvin(double kelvin)
	{
		var t = Math.Clamp(kelvin, 1000, 40000) / 100;
		double r, g, b;
		if (t <= 66)
		{
			r = 255;
			g = 99.4708025861 * Math.Log(t) - 161.1195681661;
			b = t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
		}
		else
		{
			r = 329.698727446 * Math.Pow(t - 60, -0.1332047592);
			g = 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
			b = 255;
		}

		return new(Clamp(r), Clamp(g), Clamp(b));
	}

	public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";

	private static byte Mix(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * Math.Clamp(t, 0, 1));

	private static byte Clamp(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
}

/// <summary>
/// What a room looks like at one moment. Value equality lets the live loop skip unchanged rooms.
/// </summary>
public sealed record RoomSnapshot(
	string RoomId,
	Rgb GlowColor,
	double Intensity,
	int LightsOn,
	int LightsTotal,
	double? Temperature,
	string? TemperatureUnit,
	double? Humidity,
	int OpenCount,
	string? FirstOpenName,
	bool Motion,
	bool Playing,
	string? MediaTitle,
	int AlertCount,
	string? HvacAction)
{
	public static RoomSnapshot Empty(string roomId) =>
		new(roomId, Rgb.Black, 0, 0, 0, null, null, null, 0, null, false, false, null, 0, null);

	public bool IsLit => LightsOn > 0;

	public string? TemperatureText => Temperature is { } t ? t.ToString("0.#", CultureInfo.CurrentCulture) + "°" : null;

	/// <summary>Screen reader / test label, e.g. "Kitchen, 1 light on, 21.5°, 1 open, motion".</summary>
	public string Describe(string roomName)
	{
		StringBuilder text = new(roomName);
		text.Append(", ").Append(LightsText);
		if (TemperatureText is { } temperature)
		{
			text.Append(", ").Append(temperature);
		}

		if (OpenCount > 0)
		{
			text.Append(", ").Append(OpenCount).Append(" open");
		}

		if (Motion)
		{
			text.Append(", motion");
		}

		if (Playing)
		{
			text.Append(", playing");
		}

		if (AlertCount > 0)
		{
			text.Append(", ").Append(AlertCount).Append(AlertCount == 1 ? " alert" : " alerts");
		}

		return text.ToString();
	}

	public string LightsText => LightsOn switch
	{
		0 => "no lights on",
		1 => "1 light on",
		_ => $"{LightsOn} lights on",
	};
}
