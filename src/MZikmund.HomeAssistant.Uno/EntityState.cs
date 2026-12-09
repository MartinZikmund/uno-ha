using System.Text.Json;

namespace MZikmund.HomeAssistant.Uno;

/// <summary>
/// Snapshot of one Home Assistant entity.
/// </summary>
public sealed record EntityState(
	string EntityId,
	string State,
	IReadOnlyDictionary<string, JsonElement> Attributes,
	DateTimeOffset LastChanged,
	DateTimeOffset LastUpdated)
{
	public string Domain => EntityId[..Math.Max(0, EntityId.IndexOf('.'))];

	public string? FriendlyName => GetAttribute<string>("friendly_name");

	public bool IsOn => State == "on";

	public bool IsUnavailable => State is "unavailable" or "unknown";

	/// <summary>
	/// Reads an attribute as a primitive (string, bool, int, long, double) or returns default.
	/// </summary>
	public T? GetAttribute<T>(string name)
	{
		if (!Attributes.TryGetValue(name, out var value))
		{
			return default;
		}

		object? result = (typeof(T), value.ValueKind) switch
		{
			(var t, JsonValueKind.String) when t == typeof(string) => value.GetString(),
			(var t, JsonValueKind.True or JsonValueKind.False) when t == typeof(bool) || t == typeof(bool?) => value.GetBoolean(),
			(var t, JsonValueKind.Number) when t == typeof(int) || t == typeof(int?) => value.TryGetInt32(out var i) ? i : (int)value.GetDouble(),
			(var t, JsonValueKind.Number) when t == typeof(long) || t == typeof(long?) => value.TryGetInt64(out var l) ? l : (long)value.GetDouble(),
			(var t, JsonValueKind.Number) when t == typeof(double) || t == typeof(double?) => value.GetDouble(),
			(var t, _) when t == typeof(JsonElement) => value,
			_ => null,
		};

		return result is T typed ? typed : default;
	}
}

/// <summary>
/// Raised when an entity is added, changes, or is removed (<see cref="NewState"/> is null).
/// </summary>
public sealed class StateChangedEventArgs(string entityId, EntityState? oldState, EntityState? newState) : EventArgs
{
	public string EntityId { get; } = entityId;

	public EntityState? OldState { get; } = oldState;

	public EntityState? NewState { get; } = newState;
}

/// <summary>
/// A Home Assistant bus event received through <see cref="IHomeAssistant.SubscribeEventsAsync"/>.
/// </summary>
public sealed record HassEvent(string EventType, JsonElement Data, DateTimeOffset TimeFired, JsonElement Raw);

/// <summary>
/// A command was rejected by Home Assistant.
/// </summary>
public sealed class HomeAssistantException(string code, string message) : Exception($"{code}: {message}")
{
	public string Code { get; } = code;
}
