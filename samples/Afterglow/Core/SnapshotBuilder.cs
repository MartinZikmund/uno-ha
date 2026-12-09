using System.Text.Json;
using MZikmund.HomeAssistant.Uno;

namespace Afterglow.Core;

/// <summary>
/// Turns a room's entity states into a <see cref="RoomSnapshot"/>. The state lookup is either live
/// or a point in history, so the same code renders both "now" and rewind.
/// </summary>
public static class SnapshotBuilder
{
	public static RoomSnapshot Build(Room room, Func<string, EntityState?> lookup)
	{
		double weightSum = 0, r = 0, g = 0, b = 0, maxLevel = 0, levelSum = 0;
		int lightsOn = 0, lightsTotal = 0, openCount = 0, alertCount = 0;
		double? temperature = null, climateTemperature = null, humidity = null;
		string? unit = null, firstOpen = null, mediaTitle = null, hvacAction = null;
		bool motion = false, playing = false;

		foreach (var member in room.Members)
		{
			if (lookup(member.EntityId) is not { } state || state.IsUnavailable)
			{
				continue;
			}

			switch (member.Role)
			{
				case EntityRole.Light:
					lightsTotal++;
					if (state.IsOn)
					{
						lightsOn++;
						var level = LightLevel(state);
						var color = LightColor(state);
						var weight = Math.Max(level, 0.05);
						r += color.R * weight;
						g += color.G * weight;
						b += color.B * weight;
						weightSum += weight;
						maxLevel = Math.Max(maxLevel, level);
						levelSum += level;
					}

					break;
				case EntityRole.Presence:
					motion |= state.IsOn;
					break;
				case EntityRole.Opening:
					if (EntityClassifier.IsOpen(state))
					{
						openCount++;
						firstOpen ??= state.FriendlyName ?? state.EntityId;
					}

					break;
				case EntityRole.Alert:
					alertCount += state.IsOn ? 1 : 0;
					break;
				case EntityRole.Temperature when temperature is null && TryNumber(state.State, out var t):
					temperature = t;
					unit = state.GetAttribute<string>("unit_of_measurement");
					break;
				case EntityRole.Humidity when humidity is null && TryNumber(state.State, out var h):
					humidity = h;
					break;
				case EntityRole.Climate:
					climateTemperature ??= state.GetAttribute<double?>("current_temperature");
					hvacAction ??= state.GetAttribute<string>("hvac_action");
					unit ??= state.GetAttribute<string>("temperature_unit");
					break;
				case EntityRole.Media when EntityClassifier.IsPlaying(state):
					playing = true;
					mediaTitle ??= state.GetAttribute<string>("media_title");
					break;
			}
		}

		var glow = weightSum > 0
			? new Rgb((byte)Math.Round(r / weightSum), (byte)Math.Round(g / weightSum), (byte)Math.Round(b / weightSum))
			: Rgb.Black;
		var intensity = lightsOn == 0 ? 0 : Math.Round(0.6 * maxLevel + 0.4 * levelSum / lightsTotal, 2);

		return new RoomSnapshot(
			room.Id,
			glow,
			intensity,
			lightsOn,
			lightsTotal,
			temperature ?? climateTemperature,
			unit,
			humidity,
			openCount,
			firstOpen,
			motion,
			playing,
			mediaTitle,
			alertCount,
			hvacAction);
	}

	/// <summary>0-1; lights that report no brightness count as full.</summary>
	public static double LightLevel(EntityState light) =>
		light.GetAttribute<double?>("brightness") is { } brightness ? Math.Clamp(brightness / 255.0, 0, 1) : 1;

	public static Rgb LightColor(EntityState light)
	{
		if (light.GetAttribute<JsonElement>("rgb_color") is { ValueKind: JsonValueKind.Array } rgb && rgb.GetArrayLength() >= 3)
		{
			return new Rgb(Channel(rgb[0]), Channel(rgb[1]), Channel(rgb[2]));
		}

		if (light.GetAttribute<double?>("color_temp_kelvin") is { } kelvin and > 0)
		{
			return Rgb.FromKelvin(kelvin);
		}

		return Rgb.Warm;
	}

	private static byte Channel(JsonElement value) =>
		value.ValueKind == JsonValueKind.Number ? (byte)Math.Clamp(Math.Round(value.GetDouble()), 0, 255) : (byte)0;

	private static bool TryNumber(string text, out double value) =>
		double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
}
