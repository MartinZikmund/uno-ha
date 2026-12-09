using MZikmund.HomeAssistant.Uno;

namespace Afterglow.Core;

public enum EntityRole
{
	Light,
	Presence,
	Opening,
	Climate,
	Temperature,
	Humidity,
	Media,
	Switch,
	Alert,
}

/// <summary>
/// Maps an entity to the role it plays in a room, from its domain and <c>device_class</c>.
/// </summary>
public static class EntityClassifier
{
	public static EntityRole? Classify(EntityState state)
	{
		var deviceClass = state.GetAttribute<string>("device_class");
		return state.Domain switch
		{
			"light" => EntityRole.Light,
			"binary_sensor" => deviceClass switch
			{
				"motion" or "occupancy" or "presence" => EntityRole.Presence,
				"door" or "window" or "garage_door" or "opening" => EntityRole.Opening,
				"smoke" or "gas" or "moisture" or "problem" => EntityRole.Alert,
				_ => null,
			},
			"cover" or "lock" => EntityRole.Opening,
			"climate" => EntityRole.Climate,
			"sensor" => deviceClass switch
			{
				"temperature" => EntityRole.Temperature,
				"humidity" => EntityRole.Humidity,
				_ => null,
			},
			"media_player" => EntityRole.Media,
			"switch" or "fan" => EntityRole.Switch,
			_ => null,
		};
	}

	/// <summary>Whether Afterglow offers controls for the role (a room with none of these is not worth a tile).</summary>
	public static bool IsControllable(EntityRole role) =>
		role is EntityRole.Light or EntityRole.Opening or EntityRole.Climate or EntityRole.Media or EntityRole.Switch;

	/// <summary>Open door/window/cover, or an unlocked lock.</summary>
	public static bool IsOpen(EntityState state) => !state.IsUnavailable && state.Domain switch
	{
		"cover" => state.State is "open" or "opening" or "closing",
		"lock" => state.State is "unlocked" or "open" or "opening" or "unlocking",
		_ => state.IsOn,
	};

	public static bool IsPlaying(EntityState state) => state.State == "playing";
}
