using System.Text.Json;
using MZikmund.HomeAssistant.Uno;

namespace Afterglow.Core;

public sealed record AreaInfo(string Id, string Name);

/// <param name="Excluded">Disabled, hidden or a config/diagnostic entity.</param>
public sealed record RegistryEntity(string EntityId, string? AreaId, string? DeviceId, bool Excluded);

/// <summary>
/// The parts of the area, device and entity registries Afterglow needs.
/// </summary>
public sealed class RegistrySnapshot
{
	public RegistrySnapshot(IReadOnlyList<AreaInfo> areas, IReadOnlyDictionary<string, string?> deviceAreas, IReadOnlyDictionary<string, RegistryEntity> entities)
	{
		Areas = areas;
		DeviceAreas = deviceAreas;
		Entities = entities;
	}

	public IReadOnlyList<AreaInfo> Areas { get; }

	public IReadOnlyDictionary<string, string?> DeviceAreas { get; }

	public IReadOnlyDictionary<string, RegistryEntity> Entities { get; }

	/// <summary>Entity area wins over the device's.</summary>
	public string? ResolveArea(string entityId)
	{
		if (!Entities.TryGetValue(entityId, out var entity))
		{
			return null;
		}

		return entity.AreaId ?? (entity.DeviceId is { } device ? DeviceAreas.GetValueOrDefault(device) : null);
	}

	public bool IsExcluded(string entityId) => Entities.TryGetValue(entityId, out var entity) && entity.Excluded;

	public static RegistrySnapshot Parse(JsonElement areas, JsonElement devices, JsonElement entities)
	{
		List<AreaInfo> areaList = areas.EnumerateArray()
			.Select(a => new AreaInfo(a.GetProperty("area_id").GetString()!, String(a, "name") ?? a.GetProperty("area_id").GetString()!))
			.ToList();

		Dictionary<string, string?> deviceAreas = new(StringComparer.Ordinal);
		foreach (var device in devices.EnumerateArray())
		{
			if (String(device, "id") is { } id)
			{
				deviceAreas[id] = String(device, "area_id");
			}
		}

		Dictionary<string, RegistryEntity> entityMap = new(StringComparer.Ordinal);
		foreach (var entity in entities.EnumerateArray())
		{
			if (String(entity, "entity_id") is not { } id)
			{
				continue;
			}

			var excluded = String(entity, "disabled_by") is not null
				|| String(entity, "hidden_by") is not null
				|| String(entity, "entity_category") is not null;
			entityMap[id] = new RegistryEntity(id, String(entity, "area_id"), String(entity, "device_id"), excluded);
		}

		return new RegistrySnapshot(areaList, deviceAreas, entityMap);
	}

	private static string? String(JsonElement element, string name) =>
		element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>
/// Loads the registries and reloads them (debounced) when Home Assistant reports a change.
/// </summary>
public sealed class RegistryService : IAsyncDisposable
{
	public static readonly TimeSpan Debounce = TimeSpan.FromSeconds(2);
	private static readonly string[] UpdateEvents = ["area_registry_updated", "device_registry_updated", "entity_registry_updated"];

	private readonly IHomeAssistant _ha;
	private readonly Func<TimeSpan, CancellationToken, Task> _delay;
	private readonly List<IAsyncDisposable> _subscriptions = new();
	private CancellationTokenSource? _pending;

	/// <param name="delay">Waits out the debounce; replaceable in tests.</param>
	public RegistryService(IHomeAssistant ha, Func<TimeSpan, CancellationToken, Task>? delay = null)
	{
		_ha = ha;
		_delay = delay ?? Task.Delay;
	}

	/// <summary>Null when the registries could not be read (non-admin users, mock, errors).</summary>
	public RegistrySnapshot? Current { get; private set; }

	/// <summary>Raised after a debounced reload.</summary>
	public event EventHandler? Changed;

	public async Task<RegistrySnapshot?> LoadAsync(CancellationToken cancellationToken = default)
	{
		try
		{
			var areas = _ha.SendMessageAsync(new { type = "config/area_registry/list" }, cancellationToken);
			var devices = _ha.SendMessageAsync(new { type = "config/device_registry/list" }, cancellationToken);
			var entities = _ha.SendMessageAsync(new { type = "config/entity_registry/list" }, cancellationToken);
			await Task.WhenAll(areas, devices, entities);
			Current = RegistrySnapshot.Parse(areas.Result, devices.Result, entities.Result);
		}
		catch (Exception) when (!cancellationToken.IsCancellationRequested)
		{
			Current = null;
		}

		return Current;
	}

	public async Task WatchAsync(CancellationToken cancellationToken = default)
	{
		foreach (var eventType in UpdateEvents)
		{
			try
			{
				_subscriptions.Add(await _ha.SubscribeEventsAsync(eventType, _ => ScheduleReload(), cancellationToken));
			}
			catch (HomeAssistantException)
			{
				// Non-admin users may not subscribe to registry events; the index just stays as loaded.
			}
		}
	}

	private void ScheduleReload()
	{
		_pending?.Cancel();
		CancellationTokenSource pending = new();
		_pending = pending;
		_ = ReloadAfterDebounceAsync(pending.Token);
	}

	private async Task ReloadAfterDebounceAsync(CancellationToken cancellationToken)
	{
		try
		{
			await _delay(Debounce, cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
			await LoadAsync(cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
			Changed?.Invoke(this, EventArgs.Empty);
		}
		catch (OperationCanceledException)
		{
			// A newer change restarted the debounce.
		}
	}

	public async ValueTask DisposeAsync()
	{
		_pending?.Cancel();
		foreach (var subscription in _subscriptions)
		{
			await subscription.DisposeAsync();
		}

		_subscriptions.Clear();
	}
}
