using System.Text.Json;
using System.Text.Json.Nodes;

namespace MZikmund.HomeAssistant.Uno.Transport;

/// <summary>
/// In-memory Home Assistant for tests and offline design. Lights, switches, input_booleans,
/// scripts and automations react to the usual actions; every call is recorded in <see cref="Calls"/>.
/// State changes are kept for <c>history/history_during_period</c>; once an area is added
/// (<see cref="AddArea"/>) the area, device and entity registry commands answer too.
/// </summary>
public sealed class MockHassTransport : IHassTransport
{
	private readonly object _gate = new();
	private readonly Dictionary<string, JsonObject> _entities = new(StringComparer.Ordinal);
	private readonly Dictionary<int, (JsonObject Message, Action<JsonElement> OnEvent)> _subscriptions = new();
	private readonly List<JsonObject> _calls = new();
	private readonly List<(string Id, string Name)> _areas = new();
	private readonly Dictionary<string, string?> _entityAreas = new(StringComparer.Ordinal);
	private readonly Dictionary<string, List<(DateTimeOffset Time, string State, JsonObject Attributes)>> _history = new(StringComparer.Ordinal);
	private int _nextSubscription;
	private HostContext _host;

	public MockHassTransport(HostContext? host = null)
	{
		_host = host ?? HostContext.Standalone;
	}

	public HostContext Host => _host;

	public bool IsVisible { get; private set; } = true;

	public event EventHandler<bool>? VisibilityChanged;

	/// <summary>Number of open subscriptions (any type).</summary>
	public int ActiveSubscriptionCount
	{
		get
		{
			lock (_gate)
			{
				return _subscriptions.Count;
			}
		}
	}

	public event EventHandler<HostContext>? HostChanged;

	/// <summary>Commands received, in order (call_service, raw messages, ...).</summary>
	public IReadOnlyList<JsonObject> Calls
	{
		get
		{
			lock (_gate)
			{
				return _calls.ToList();
			}
		}
	}

	/// <summary>Custom handler for raw commands; return null to fall back to the defaults.</summary>
	public Func<JsonObject, JsonNode?>? CommandHandler { get; set; }

	/// <summary>
	/// A small demo house, handy for design-time and offline runs.
	/// </summary>
	public static MockHassTransport CreateDemo(HostContext? host = null)
	{
		MockHassTransport mock = new(host);
		mock.SetState("light.living_room", "on", new() { ["friendly_name"] = "Living room", ["brightness"] = 180 });
		mock.SetState("light.kitchen", "off", new() { ["friendly_name"] = "Kitchen" });
		mock.SetState("switch.coffee_maker", "off", new() { ["friendly_name"] = "Coffee maker" });
		mock.SetState("sensor.outside_temperature", "7.5", new() { ["friendly_name"] = "Outside", ["unit_of_measurement"] = "°C" });
		mock.SetState("automation.evening_lights", "on", new() { ["friendly_name"] = "Evening lights" });
		mock.SetState("script.movie_time", "off", new() { ["friendly_name"] = "Movie time" });
		mock.SetState("light.living_room_strip", "on", new() { ["friendly_name"] = "Living room strip", ["brightness"] = 140, ["rgb_color"] = new JsonArray(120, 90, 255) });
		mock.SetState("light.bedroom_lamp", "off", new() { ["friendly_name"] = "Bedroom lamp", ["color_temp_kelvin"] = 2400 });
		mock.SetState("sensor.living_room_temperature", "21.4", new() { ["friendly_name"] = "Living room temperature", ["device_class"] = "temperature", ["unit_of_measurement"] = "°C" });
		mock.SetState("binary_sensor.kitchen_motion", "off", new() { ["friendly_name"] = "Kitchen motion", ["device_class"] = "motion" });
		mock.SetState("binary_sensor.bedroom_window", "off", new() { ["friendly_name"] = "Bedroom window", ["device_class"] = "window" });
		mock.SetState("climate.bedroom", "heat", new() { ["friendly_name"] = "Bedroom", ["current_temperature"] = 19.5, ["temperature"] = 20.0, ["hvac_action"] = "heating" });
		mock.SetState("media_player.living_room", "playing", new() { ["friendly_name"] = "Living room speaker", ["media_title"] = "Evening jazz" });

		mock.AddArea("living_room", "Living room");
		mock.AddArea("kitchen", "Kitchen");
		mock.AddArea("bedroom", "Bedroom");
		foreach (var (entityId, areaId) in new[]
		{
			("light.living_room", "living_room"), ("light.living_room_strip", "living_room"), ("sensor.living_room_temperature", "living_room"),
			("media_player.living_room", "living_room"), ("light.kitchen", "kitchen"), ("switch.coffee_maker", "kitchen"),
			("binary_sensor.kitchen_motion", "kitchen"), ("light.bedroom_lamp", "bedroom"), ("binary_sensor.bedroom_window", "bedroom"),
			("climate.bedroom", "bedroom"),
		})
		{
			mock.SetArea(entityId, areaId);
		}

		mock.SeedDemoDay();
		return mock;
	}

	/// <summary>A plausible last 24 hours, so history views have something to show.</summary>
	private void SeedDemoDay()
	{
		var now = DateTimeOffset.UtcNow;
		void Interval(string entityId, double fromHours, double toHours, Dictionary<string, JsonNode?>? on = null)
		{
			AddHistory(entityId, now.AddHours(fromHours), "on", on);
			AddHistory(entityId, now.AddHours(toHours), "off");
		}

		foreach (var id in new[] { "light.living_room", "light.living_room_strip", "light.kitchen", "light.bedroom_lamp", "binary_sensor.kitchen_motion", "binary_sensor.bedroom_window" })
		{
			AddHistory(id, now.AddHours(-24), "off");
		}

		Dictionary<string, JsonNode?> warm = new() { ["brightness"] = 200, ["color_temp_kelvin"] = 2700 };
		Interval("light.living_room", -23, -19.5, warm);
		AddHistory("light.living_room", now.AddHours(-3.5), "on", new() { ["brightness"] = 180 });
		Interval("light.living_room_strip", -22, -20, new() { ["brightness"] = 140, ["rgb_color"] = new JsonArray(120, 90, 255) });
		AddHistory("light.living_room_strip", now.AddHours(-2), "on", new() { ["brightness"] = 140, ["rgb_color"] = new JsonArray(120, 90, 255) });
		foreach (var (from, to) in new[] { (-21.5, -21.0), (-14.5, -13.8), (-9.0, -8.4), (-1.6, -1.1) })
		{
			Interval("light.kitchen", from, to, new() { ["brightness"] = 255, ["color_temp_kelvin"] = 4000 });
			Interval("binary_sensor.kitchen_motion", from, from + 0.1);
		}

		Interval("light.bedroom_lamp", -19.5, -18.2, new() { ["brightness"] = 90, ["color_temp_kelvin"] = 2200 });
		Interval("light.bedroom_lamp", -15.2, -15.0, new() { ["brightness"] = 40, ["color_temp_kelvin"] = 2200 });
		Interval("binary_sensor.bedroom_window", -12, -11.2);

		for (var hour = -24; hour <= 0; hour++)
		{
			var value = 20.5 + 1.2 * Math.Sin((hour + 6) / 24.0 * 2 * Math.PI);
			AddHistory("sensor.living_room_temperature", now.AddHours(hour), value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
		}
	}

	/// <summary>Adds an area; from then on the registry list commands answer.</summary>
	public void AddArea(string areaId, string name)
	{
		lock (_gate)
		{
			_areas.Add((areaId, name));
		}
	}

	/// <summary>Assigns an entity to an area (or none) in the mock entity registry.</summary>
	public void SetArea(string entityId, string? areaId)
	{
		lock (_gate)
		{
			_entityAreas[entityId] = areaId;
		}
	}

	/// <summary>Records a past state for <c>history/history_during_period</c> without changing the current one.</summary>
	public void AddHistory(string entityId, DateTimeOffset time, string state, Dictionary<string, JsonNode?>? attributes = null)
	{
		JsonObject attrs = attributes is null ? new JsonObject() : new JsonObject(attributes.Select(kv => KeyValuePair.Create(kv.Key, kv.Value?.DeepClone())));
		lock (_gate)
		{
			if (!_history.TryGetValue(entityId, out var list))
			{
				_history[entityId] = list = new();
			}

			list.Add((time, state, attrs));
		}
	}

	public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

	/// <summary>Adds or updates an entity and notifies subscribers.</summary>
	public void SetState(string entityId, string state, Dictionary<string, JsonNode?>? attributes = null)
	{
		JsonObject diff;
		bool added;
		lock (_gate)
		{
			var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
			added = !_entities.TryGetValue(entityId, out var existing);
			var attrs = attributes is null
				? existing?["a"]?.DeepClone() as JsonObject ?? new JsonObject()
				: new JsonObject(attributes.Select(kv => KeyValuePair.Create(kv.Key, kv.Value?.DeepClone())));
			var stateChanged = added || existing!["s"]!.GetValue<string>() != state;
			JsonObject entity = new()
			{
				["s"] = state,
				["a"] = attrs,
				["c"] = Guid.NewGuid().ToString("N"),
				["lc"] = stateChanged ? now : existing!["lc"]!.GetValue<double>(),
				["lu"] = now,
			};
			_entities[entityId] = entity;
			if (!_history.TryGetValue(entityId, out var history))
			{
				_history[entityId] = history = new();
			}

			history.Add((DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(now * 1000)), state, (JsonObject)attrs.DeepClone()));
			diff = added
				? new JsonObject { ["a"] = new JsonObject { [entityId] = entity.DeepClone() } }
				: new JsonObject { ["c"] = new JsonObject { [entityId] = new JsonObject { ["+"] = entity.DeepClone() } } };
		}

		PublishEntities(diff);
	}

	public void RemoveEntity(string entityId)
	{
		lock (_gate)
		{
			if (!_entities.Remove(entityId))
			{
				return;
			}
		}

		PublishEntities(new JsonObject { ["r"] = new JsonArray(entityId) });
	}

	/// <summary>Fires a bus event to <c>subscribe_events</c> subscribers.</summary>
	public void FireEvent(string eventType, JsonObject? data = null)
	{
		JsonObject payload = new()
		{
			["event_type"] = eventType,
			["data"] = data?.DeepClone() ?? new JsonObject(),
			["origin"] = "LOCAL",
			["time_fired"] = DateTimeOffset.UtcNow.ToString("O"),
		};

		foreach (var (message, onEvent) in Snapshot())
		{
			var type = message["type"]?.GetValue<string>();
			var filter = message["event_type"]?.GetValue<string>();
			if (type == "subscribe_events" && (filter is null || filter == eventType))
			{
				onEvent(ToElement(payload));
			}
		}
	}

	public void SetVisible(bool visible)
	{
		IsVisible = visible;
		VisibilityChanged?.Invoke(this, visible);
	}

	public void SetHost(HostContext host)
	{
		_host = host;
		HostChanged?.Invoke(this, host);
	}

	public Task<JsonElement> SendCommandAsync(JsonObject message, CancellationToken cancellationToken = default)
	{
		lock (_gate)
		{
			_calls.Add((JsonObject)message.DeepClone());
		}

		if (CommandHandler?.Invoke(message) is { } custom)
		{
			return Task.FromResult(ToElement(custom));
		}

		if (HandleQuery(message) is { } answer)
		{
			return Task.FromResult(ToElement(answer));
		}

		if (message["type"]?.GetValue<string>() == "call_service")
		{
			HandleAction(message);
			return Task.FromResult(ToElement(new JsonObject { ["context"] = new JsonObject { ["id"] = Guid.NewGuid().ToString("N") } }));
		}

		return Task.FromResult(ToElement(null));
	}

	public Task<IAsyncDisposable> SubscribeAsync(JsonObject message, Action<JsonElement> onEvent, CancellationToken cancellationToken = default)
	{
		int id;
		JsonObject? initial = null;
		lock (_gate)
		{
			id = ++_nextSubscription;
			_subscriptions[id] = ((JsonObject)message.DeepClone(), onEvent);
			if (message["type"]?.GetValue<string>() == "subscribe_entities")
			{
				initial = new JsonObject { ["a"] = new JsonObject(_entities.Select(kv => KeyValuePair.Create<string, JsonNode?>(kv.Key, kv.Value.DeepClone()))) };
			}
		}

		if (initial is not null)
		{
			onEvent(ToElement(initial));
		}

		return Task.FromResult<IAsyncDisposable>(new Subscription(this, id));
	}

	public ValueTask DisposeAsync() => ValueTask.CompletedTask;

	private void HandleAction(JsonObject message)
	{
		var domain = message["domain"]?.GetValue<string>();
		var action = message["service"]?.GetValue<string>();
		var data = message["service_data"] as JsonObject ?? new JsonObject();
		var ids = data["entity_id"] switch
		{
			JsonArray array => array.Select(n => n!.GetValue<string>()).ToList(),
			JsonValue value => [value.GetValue<string>()],
			_ => [],
		};

		foreach (var id in ids)
		{
			JsonObject? current;
			lock (_gate)
			{
				current = _entities.GetValueOrDefault(id);
			}

			if (current is null)
			{
				continue;
			}

			var state = current["s"]!.GetValue<string>();
			var attributes = (current["a"] as JsonObject)!.ToDictionary(kv => kv.Key, kv => kv.Value?.DeepClone());
			switch (domain, action)
			{
				case ("script", "turn_on") or ("automation", "trigger"):
					attributes["last_triggered"] = DateTimeOffset.UtcNow.ToString("O");
					SetState(id, state, attributes);
					break;
				case (_, "turn_on"):
					foreach (var (name, value) in data.Where(kv => kv.Key != "entity_id"))
					{
						attributes[name == "brightness_pct" ? "brightness" : name] = name == "brightness_pct"
							? (int)Math.Round(255 * double.Parse(value!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) / 100, MidpointRounding.ToEven)
							: value?.DeepClone();
					}

					SetState(id, "on", attributes);
					break;
				case (_, "turn_off"):
					SetState(id, "off", attributes);
					break;
				case (_, "toggle"):
					SetState(id, state == "on" ? "off" : "on", attributes);
					break;
			}
		}
	}

	private JsonNode? HandleQuery(JsonObject message)
	{
		lock (_gate)
		{
			switch (message["type"]?.GetValue<string>())
			{
				case "config/area_registry/list" when _areas.Count > 0:
					return new JsonArray(_areas.Select(a => (JsonNode)new JsonObject { ["area_id"] = a.Id, ["name"] = a.Name }).ToArray());
				case "config/device_registry/list" when _areas.Count > 0:
					return new JsonArray();
				case "config/entity_registry/list" when _areas.Count > 0:
					return new JsonArray(_entities.Keys.Select(id => (JsonNode)new JsonObject
					{
						["entity_id"] = id,
						["area_id"] = _entityAreas.GetValueOrDefault(id),
						["device_id"] = null,
						["disabled_by"] = null,
						["hidden_by"] = null,
						["entity_category"] = null,
					}).ToArray());
				case "history/history_during_period":
					return History(message);
				default:
					return null;
			}
		}
	}

	/// <summary>Compressed history (<c>{ entity_id: [{ s, a, lu }] }</c>) including the state in effect at the start.</summary>
	private JsonObject History(JsonObject message)
	{
		var ids = (message["entity_ids"] as JsonArray)?.Select(n => n!.GetValue<string>()) ?? _history.Keys;
		var start = DateTimeOffset.Parse(message["start_time"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);
		var end = message["end_time"] is { } e ? DateTimeOffset.Parse(e.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture) : DateTimeOffset.UtcNow;
		var noAttributes = message["no_attributes"]?.GetValue<bool>() == true;
		var minimal = message["minimal_response"]?.GetValue<bool>() == true;

		JsonObject result = new();
		foreach (var id in ids)
		{
			if (!_history.TryGetValue(id, out var samples))
			{
				continue;
			}

			var ordered = samples.OrderBy(x => x.Time).ToList();
			var inEffect = ordered.LastOrDefault(x => x.Time <= start);
			var picked = ordered.Where(x => x.Time > start && x.Time <= end).ToList();
			if (inEffect.State is not null)
			{
				picked.Insert(0, inEffect with { Time = start });
			}

			if (picked.Count == 0)
			{
				continue;
			}

			JsonArray items = new();
			foreach (var (time, state, attributes) in picked)
			{
				JsonObject item = new() { ["s"] = state };
				if (!noAttributes && (!minimal || items.Count == 0))
				{
					item["a"] = attributes.DeepClone();
				}

				item["lu"] = time.ToUnixTimeMilliseconds() / 1000.0;
				items.Add(item);
			}

			result[id] = items;
		}

		return result;
	}

	private void PublishEntities(JsonObject diff)
	{
		foreach (var (message, onEvent) in Snapshot())
		{
			if (message["type"]?.GetValue<string>() == "subscribe_entities")
			{
				onEvent(ToElement(diff));
			}
		}
	}

	private List<(JsonObject Message, Action<JsonElement> OnEvent)> Snapshot()
	{
		lock (_gate)
		{
			return _subscriptions.Values.ToList();
		}
	}

	private static JsonElement ToElement(JsonNode? node)
	{
		using var document = JsonDocument.Parse(node?.ToJsonString() ?? "null");
		return document.RootElement.Clone();
	}

	private sealed class Subscription(MockHassTransport owner, int id) : IAsyncDisposable
	{
		public ValueTask DisposeAsync()
		{
			lock (owner._gate)
			{
				owner._subscriptions.Remove(id);
			}

			return ValueTask.CompletedTask;
		}
	}
}
