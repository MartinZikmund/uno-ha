using MZikmund.HomeAssistant.Uno;

namespace Afterglow.Core;

/// <summary>
/// Every action Afterglow performs. Always explicit entity ids (never <c>all</c> or <c>area_id</c>),
/// and nothing at all in read-only mode.
/// </summary>
public sealed class RoomActions
{
	private readonly IHomeAssistant _ha;
	private readonly bool _readOnly;

	public RoomActions(IHomeAssistant ha, bool readOnly)
	{
		_ha = ha;
		_readOnly = readOnly;
	}

	public bool IsReadOnly => _readOnly;

	/// <summary>The room's lights that are on right now.</summary>
	public IReadOnlyList<string> LightsOn(Room room) =>
		room.EntitiesWith(EntityRole.Light).Where(id => _ha.GetState(id) is { IsOn: true }).ToList();

	/// <summary>Turns off exactly the room's lights that are on; returns how many.</summary>
	public async Task<int> TurnOffRoomLightsAsync(Room room)
	{
		var ids = LightsOn(room);
		if (_readOnly || ids.Count == 0)
		{
			return 0;
		}

		await _ha.CallActionAsync("light", "turn_off", new { entity_id = ids.ToArray() });
		return ids.Count;
	}

	public Task SetLightAsync(string entityId, bool on) =>
		Run(() => _ha.CallActionAsync("light", on ? "turn_on" : "turn_off", new { entity_id = entityId }));

	public Task SetBrightnessAsync(string entityId, int percent) =>
		Run(() => _ha.CallActionAsync("light", "turn_on", new { entity_id = entityId, brightness_pct = Math.Clamp(percent, 1, 100) }));

	/// <summary>Single-entity off (used by insights); picks the entity's own domain.</summary>
	public Task TurnOffAsync(string entityId) =>
		Run(() => _ha.CallActionAsync(Domain(entityId), "turn_off", new { entity_id = entityId }));

	public Task OpenCoverAsync(string entityId) => Run(() => _ha.CallActionAsync("cover", "open_cover", new { entity_id = entityId }));

	public Task CloseCoverAsync(string entityId) => Run(() => _ha.CallActionAsync("cover", "close_cover", new { entity_id = entityId }));

	public Task SetCoverPositionAsync(string entityId, int position) =>
		Run(() => _ha.CallActionAsync("cover", "set_cover_position", new { entity_id = entityId, position = Math.Clamp(position, 0, 100) }));

	public Task SetTemperatureAsync(string entityId, double temperature) =>
		Run(() => _ha.CallActionAsync("climate", "set_temperature", new { entity_id = entityId, temperature }));

	public Task MediaPlayPauseAsync(string entityId) => Run(() => _ha.CallActionAsync("media_player", "media_play_pause", new { entity_id = entityId }));

	/// <summary>switch.* or fan.*.</summary>
	public Task SetSwitchAsync(string entityId, bool on) =>
		Run(() => _ha.CallActionAsync(Domain(entityId), on ? "turn_on" : "turn_off", new { entity_id = entityId }));

	private static string Domain(string entityId) => entityId[..Math.Max(0, entityId.IndexOf('.'))];

	private Task Run(Func<Task> action) => _readOnly ? Task.CompletedTask : action();
}
