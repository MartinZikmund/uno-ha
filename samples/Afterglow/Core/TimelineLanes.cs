using MZikmund.HomeAssistant.Uno;

namespace Afterglow.Core;

/// <param name="Color">Blended light color while the segment lasts.</param>
/// <param name="Intensity">0-1, as on the room tile.</param>
public readonly record struct GlowSegment(DateTimeOffset Start, DateTimeOffset End, Rgb Color, double Intensity);

public sealed record TimelineLane(
	Room Room,
	IReadOnlyList<GlowSegment> Glow,
	IReadOnlyList<DateTimeOffset> MotionTicks,
	IReadOnlyList<DateTimeOffset> OpenTicks,
	IReadOnlyList<(DateTimeOffset Time, double Value)> Temperature);

/// <summary>
/// Turns history into what the timeline ribbon draws: per room, when it glowed and in what color,
/// when motion started or something opened, and the temperature curve.
/// </summary>
public static class TimelineLanes
{
	public static TimelineLane Build(Room room, HistoryStore store, Func<DateTimeOffset, Func<string, EntityState?>> lookupAt, DateTimeOffset start, DateTimeOffset end)
	{
		var lights = room.EntitiesWith(EntityRole.Light).ToList();
		var changes = lights
			.SelectMany(id => store.Samples(id).Select(s => s.Time))
			.Where(t => t > start && t < end)
			.Append(start)
			.Distinct()
			.Order()
			.ToList();

		List<GlowSegment> glow = new();
		for (var i = 0; i < changes.Count; i++)
		{
			var snapshot = SnapshotBuilder.Build(room, lookupAt(changes[i]));
			if (snapshot.LightsOn == 0)
			{
				continue;
			}

			var segmentEnd = i + 1 < changes.Count ? changes[i + 1] : end;
			if (glow.Count > 0 && glow[^1].End == changes[i] && glow[^1].Color == snapshot.GlowColor && glow[^1].Intensity == snapshot.Intensity)
			{
				glow[^1] = glow[^1] with { End = segmentEnd };
			}
			else
			{
				glow.Add(new GlowSegment(changes[i], segmentEnd, snapshot.GlowColor, snapshot.Intensity));
			}
		}

		return new TimelineLane(
			room,
			glow,
			RisingEdges(store, room.EntitiesWith(EntityRole.Presence), start, end, s => s.State == "on"),
			RisingEdges(store, room.EntitiesWith(EntityRole.Opening), start, end, IsOpenState),
			Temperatures(store, room, start, end));
	}

	private static bool IsOpenState(HistorySample sample) => sample.State is "on" or "open" or "opening" or "unlocked";

	private static List<DateTimeOffset> RisingEdges(HistoryStore store, IEnumerable<string> ids, DateTimeOffset start, DateTimeOffset end, Func<HistorySample, bool> isActive)
	{
		List<DateTimeOffset> ticks = new();
		foreach (var id in ids)
		{
			var wasActive = false;
			foreach (var sample in store.Samples(id))
			{
				var active = isActive(sample);
				if (active && !wasActive && sample.Time > start && sample.Time <= end)
				{
					ticks.Add(sample.Time);
				}

				wasActive = active;
			}
		}

		ticks.Sort();
		return ticks;
	}

	private static List<(DateTimeOffset, double)> Temperatures(HistoryStore store, Room room, DateTimeOffset start, DateTimeOffset end)
	{
		List<(DateTimeOffset, double)> points = new();
		if (room.EntitiesWith(EntityRole.Temperature).FirstOrDefault() is not { } sensor)
		{
			return points;
		}

		foreach (var sample in store.Samples(sensor))
		{
			if (double.TryParse(sample.State, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value))
			{
				points.Add((sample.Time < start ? start : sample.Time, value));
			}
		}

		return points.Where(p => p.Item1 <= end).ToList();
	}

	/// <summary>
	/// History at a moment, filling attributes history does not keep (colors, units) from the live state.
	/// </summary>
	public static Func<string, EntityState?> LookupAt(HistoryStore store, Func<string, EntityState?> live, DateTimeOffset time) => id =>
	{
		if (store.At(id, time) is not { } past)
		{
			return null;
		}

		if (live(id) is not { } current || current.Attributes.Count == 0)
		{
			return past;
		}

		Dictionary<string, System.Text.Json.JsonElement> merged = new(current.Attributes);
		foreach (var (key, value) in past.Attributes)
		{
			merged[key] = value;
		}

		return past with { Attributes = merged };
	};
}
