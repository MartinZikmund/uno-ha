using System.Text.Json;
using MZikmund.HomeAssistant.Uno;

namespace Afterglow.Core;

public sealed record HistorySample(DateTimeOffset Time, string State, IReadOnlyDictionary<string, JsonElement> Attributes);

/// <summary>
/// Per-entity samples sorted by time. Fed by the history API and by live state changes, read by
/// <see cref="At"/> when rewinding. Samples without attributes inherit the previous sample's.
/// </summary>
public sealed class HistoryStore
{
	private static readonly IReadOnlyDictionary<string, JsonElement> NoAttributes = new Dictionary<string, JsonElement>();
	private readonly Dictionary<string, List<HistorySample>> _samples = new(StringComparer.Ordinal);

	public IReadOnlyCollection<string> EntityIds => _samples.Keys;

	/// <summary>Bumped on every change, so views can cache what they draw.</summary>
	public int Version { get; private set; }

	/// <summary>Up to when the store is complete (last fetch end or live sample).</summary>
	public DateTimeOffset? CoveredUntil { get; private set; }

	/// <summary>The oldest sample: where recorded history starts.</summary>
	public DateTimeOffset? Earliest
	{
		get
		{
			DateTimeOffset? earliest = null;
			foreach (var list in _samples.Values)
			{
				if (list.Count > 0 && (earliest is null || list[0].Time < earliest))
				{
					earliest = list[0].Time;
				}
			}

			return earliest;
		}
	}

	public IReadOnlyList<HistorySample> Samples(string entityId) => _samples.TryGetValue(entityId, out var list) ? list : [];

	public void Add(string entityId, IEnumerable<HistorySample> samples)
	{
		if (!_samples.TryGetValue(entityId, out var list))
		{
			_samples[entityId] = list = new();
		}

		list.AddRange(samples);
		list.Sort((a, b) => a.Time.CompareTo(b.Time));
		for (var i = list.Count - 1; i > 0; i--)
		{
			if (list[i].Time == list[i - 1].Time)
			{
				list.RemoveAt(i - 1);
			}
		}

		for (var i = 1; i < list.Count; i++)
		{
			if (list[i].Attributes.Count == 0 && list[i - 1].Attributes.Count > 0)
			{
				list[i] = list[i] with { Attributes = list[i - 1].Attributes };
			}
		}

		Version++;
	}

	/// <summary>Marks history as fetched up to <paramref name="time"/>.</summary>
	public void MarkCovered(DateTimeOffset time)
	{
		if (CoveredUntil is null || time > CoveredUntil)
		{
			CoveredUntil = time;
		}
	}

	/// <summary>Live update: appends the new state (if it is newer than what we have).</summary>
	public void Append(EntityState state)
	{
		if (!_samples.TryGetValue(state.EntityId, out var list))
		{
			_samples[state.EntityId] = list = new();
		}

		var time = state.LastUpdated;
		if (list.Count > 0 && list[^1].Time >= time)
		{
			return;
		}

		list.Add(new HistorySample(time, state.State, state.Attributes));
		MarkCovered(time);
		Version++;
	}

	/// <summary>The entity as it was at <paramref name="time"/>; null before its first sample.</summary>
	public EntityState? At(string entityId, DateTimeOffset time)
	{
		if (!_samples.TryGetValue(entityId, out var list) || IndexAt(list, time) is not (>= 0 and var index))
		{
			return null;
		}

		var sample = list[index];
		return new EntityState(entityId, sample.State, sample.Attributes, sample.Time, sample.Time);
	}

	/// <summary>Drops samples older than <paramref name="windowStart"/>, keeping the one in effect at that moment.</summary>
	public void Trim(DateTimeOffset windowStart)
	{
		var changed = false;
		foreach (var list in _samples.Values)
		{
			var index = IndexAt(list, windowStart);
			if (index > 0)
			{
				list.RemoveRange(0, index);
				changed = true;
			}
		}

		if (changed)
		{
			Version++;
		}
	}

	public void Clear()
	{
		_samples.Clear();
		CoveredUntil = null;
		Version++;
	}

	/// <summary>
	/// Parses a <c>history/history_during_period</c> result: <c>{ entity_id: [{ s, a?, lu, lc? }] }</c>,
	/// times in epoch seconds.
	/// </summary>
	public static IEnumerable<(string EntityId, List<HistorySample> Samples)> ParseCompressed(JsonElement result)
	{
		if (result.ValueKind != JsonValueKind.Object)
		{
			yield break;
		}

		foreach (var entity in result.EnumerateObject())
		{
			if (entity.Value.ValueKind != JsonValueKind.Array)
			{
				continue;
			}

			List<HistorySample> samples = new();
			foreach (var item in entity.Value.EnumerateArray())
			{
				if (!item.TryGetProperty("s", out var s) || (Seconds(item, "lu") ?? Seconds(item, "lc")) is not { } seconds)
				{
					continue;
				}

				var attributes = item.TryGetProperty("a", out var a) && a.ValueKind == JsonValueKind.Object
					? a.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
					: NoAttributes;
				samples.Add(new HistorySample(DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000)), s.GetString() ?? "", attributes));
			}

			yield return (entity.Name, samples);
		}
	}

	private static double? Seconds(JsonElement item, string name) =>
		item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

	/// <summary>Index of the last sample at or before <paramref name="time"/>, or -1.</summary>
	private static int IndexAt(List<HistorySample> list, DateTimeOffset time)
	{
		int low = 0, high = list.Count - 1, found = -1;
		while (low <= high)
		{
			var mid = (low + high) / 2;
			if (list[mid].Time <= time)
			{
				found = mid;
				low = mid + 1;
			}
			else
			{
				high = mid - 1;
			}
		}

		return found;
	}
}
