using System.Text.Json;
using System.Text.Json.Nodes;

namespace MZikmund.HomeAssistant.Uno.Transport;

/// <summary>
/// In-memory Home Assistant for tests and offline design. Lights, switches, input_booleans,
/// scripts and automations react to the usual actions; every call is recorded in <see cref="Calls"/>.
/// </summary>
public sealed class MockHassTransport : IHassTransport
{
	private readonly object _gate = new();
	private readonly Dictionary<string, JsonObject> _entities = new(StringComparer.Ordinal);
	private readonly Dictionary<int, (JsonObject Message, Action<JsonElement> OnEvent)> _subscriptions = new();
	private readonly List<JsonObject> _calls = new();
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
		return mock;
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
