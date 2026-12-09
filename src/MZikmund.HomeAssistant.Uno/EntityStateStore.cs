using System.Text.Json;

namespace MZikmund.HomeAssistant.Uno;

/// <summary>
/// Applies the compressed <c>subscribe_entities</c> stream (<c>a</c> added, <c>c</c> changed, <c>r</c> removed).
/// </summary>
internal sealed class EntityStateStore
{
	private readonly Dictionary<string, EntityState> _states = new(StringComparer.Ordinal);

	public IReadOnlyDictionary<string, EntityState> States => _states;

	/// <summary>
	/// Replaces everything with a full snapshot (the first message of a new subscription) and returns
	/// only the entities that actually differ, including removals.
	/// </summary>
	public List<StateChangedEventArgs> Resync(JsonElement snapshot)
	{
		var old = new Dictionary<string, EntityState>(_states);
		_states.Clear();
		Apply(snapshot);

		List<StateChangedEventArgs> changes = new();
		foreach (var (id, state) in _states)
		{
			if (!old.TryGetValue(id, out var previous) || previous.State != state.State || previous.LastUpdated != state.LastUpdated)
			{
				changes.Add(new(id, previous, state));
			}
		}

		foreach (var (id, previous) in old)
		{
			if (!_states.ContainsKey(id))
			{
				changes.Add(new(id, previous, null));
			}
		}

		return changes;
	}

	/// <summary>
	/// Applies one event and returns the resulting changes.
	/// </summary>
	public List<StateChangedEventArgs> Apply(JsonElement message)
	{
		List<StateChangedEventArgs> changes = new();

		if (message.TryGetProperty("a", out var added))
		{
			foreach (var entity in added.EnumerateObject())
			{
				_states.TryGetValue(entity.Name, out var old);
				var state = FromCompressed(entity.Name, entity.Value, null);
				_states[entity.Name] = state;
				changes.Add(new(entity.Name, old, state));
			}
		}

		if (message.TryGetProperty("c", out var changed))
		{
			foreach (var entity in changed.EnumerateObject())
			{
				if (!_states.TryGetValue(entity.Name, out var old))
				{
					continue;
				}

				var state = old;
				if (entity.Value.TryGetProperty("+", out var plus))
				{
					state = FromCompressed(entity.Name, plus, old);
				}

				if (entity.Value.TryGetProperty("-", out var minus) && minus.TryGetProperty("a", out var removedAttributes))
				{
					Dictionary<string, JsonElement> attributes = new(state.Attributes);
					foreach (var key in removedAttributes.EnumerateArray())
					{
						attributes.Remove(key.GetString()!);
					}

					state = state with { Attributes = attributes };
				}

				_states[entity.Name] = state;
				changes.Add(new(entity.Name, old, state));
			}
		}

		if (message.TryGetProperty("r", out var removed))
		{
			foreach (var id in removed.EnumerateArray())
			{
				var entityId = id.GetString()!;
				if (_states.Remove(entityId, out var old))
				{
					changes.Add(new(entityId, old, null));
				}
			}
		}

		return changes;
	}

	private static EntityState FromCompressed(string entityId, JsonElement data, EntityState? previous)
	{
		var state = data.TryGetProperty("s", out var s) ? s.GetString() ?? "" : previous?.State ?? "";

		Dictionary<string, JsonElement> attributes = previous is null ? new() : new(previous.Attributes);
		if (data.TryGetProperty("a", out var a))
		{
			foreach (var attribute in a.EnumerateObject())
			{
				attributes[attribute.Name] = attribute.Value.Clone();
			}
		}

		// "lu" is omitted when equal to "lc"; a state change without "lc" keeps the old one.
		var lastChanged = data.TryGetProperty("lc", out var lc) ? FromEpoch(lc) : previous?.LastChanged ?? default;
		var lastUpdated = data.TryGetProperty("lu", out var lu)
			? FromEpoch(lu)
			: data.TryGetProperty("lc", out _) ? lastChanged : previous?.LastUpdated ?? lastChanged;

		return new EntityState(entityId, state, attributes, lastChanged, lastUpdated);
	}

	private static DateTimeOffset FromEpoch(JsonElement seconds) =>
		DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds.GetDouble() * 1000));
}
