using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MZikmund.HomeAssistant.Uno.Transport;

namespace MZikmund.HomeAssistant.Uno;

/// <summary>
/// <see cref="IHomeAssistant"/> over any <see cref="IHassTransport"/>.
/// </summary>
public sealed class HomeAssistantClient : IHomeAssistant
{
	private readonly IHassTransport _transport;
	private readonly SynchronizationContext? _context;
	private readonly EntityStateStore _store = new();
	private readonly object _gate = new();
	private IAsyncDisposable? _entitiesSubscription;

	public HomeAssistantClient(IHassTransport transport)
	{
		_transport = transport;
		_context = SynchronizationContext.Current;
		_transport.HostChanged += (_, host) => Raise(() => HostChanged?.Invoke(this, host));
	}

	public HostContext Host => _transport.Host;

	public event EventHandler<HostContext>? HostChanged;

	public IReadOnlyDictionary<string, EntityState> States
	{
		get
		{
			lock (_gate)
			{
				return new Dictionary<string, EntityState>(_store.States);
			}
		}
	}

	public event EventHandler<StateChangedEventArgs>? StateChanged;

	/// <summary>
	/// Connects the transport and waits for the initial entity snapshot.
	/// </summary>
	public async Task StartAsync(CancellationToken cancellationToken = default)
	{
		await _transport.ConnectAsync(cancellationToken);

		TaskCompletionSource initial = new(TaskCreationOptions.RunContinuationsAsynchronously);
		_entitiesSubscription = await _transport.SubscribeAsync(
			new JsonObject { ["type"] = "subscribe_entities" },
			message =>
			{
				List<StateChangedEventArgs> changes;
				lock (_gate)
				{
					changes = _store.Apply(message);
				}

				initial.TrySetResult();
				if (changes.Count > 0)
				{
					Raise(() =>
					{
						foreach (var change in changes)
						{
							StateChanged?.Invoke(this, change);
						}
					});
				}
			},
			cancellationToken);

		using (cancellationToken.Register(() => initial.TrySetCanceled(cancellationToken)))
		{
			await initial.Task;
		}
	}

	public EntityState? GetState(string entityId)
	{
		lock (_gate)
		{
			return _store.States.GetValueOrDefault(entityId);
		}
	}

	public IDisposable SubscribeEntity(string entityId, Action<EntityState?> callback)
	{
		void Handler(object? sender, StateChangedEventArgs e)
		{
			if (e.EntityId == entityId)
			{
				callback(e.NewState);
			}
		}

		StateChanged += Handler;
		return new ActionDisposable(() => StateChanged -= Handler);
	}

	public Task<JsonElement> CallActionAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TData>(
		string domain, string action, TData data, CancellationToken cancellationToken = default) =>
		_transport.SendCommandAsync(
			new JsonObject
			{
				["type"] = "call_service",
				["domain"] = domain,
				["service"] = action,
				["service_data"] = JsonHelpers.ToObject(data),
			},
			cancellationToken);

	public Task<JsonElement> CallActionAsync(string domain, string action, CancellationToken cancellationToken = default) =>
		CallActionAsync(domain, action, new JsonObject(), cancellationToken);

	public Task TriggerAutomationAsync(string automationEntityId, bool skipCondition = true, CancellationToken cancellationToken = default) =>
		CallActionAsync(
			"automation",
			"trigger",
			new JsonObject { ["entity_id"] = automationEntityId, ["skip_condition"] = skipCondition },
			cancellationToken);

	public Task RunScriptAsync(string scriptEntityId, IReadOnlyDictionary<string, object?>? variables = null, CancellationToken cancellationToken = default)
	{
		JsonObject data = new() { ["entity_id"] = scriptEntityId };
		if (variables is not null)
		{
			data["variables"] = JsonHelpers.ToNode(variables);
		}

		return CallActionAsync("script", "turn_on", data, cancellationToken);
	}

	public Task<JsonElement> SendMessageAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TMessage>(
		TMessage message, CancellationToken cancellationToken = default) =>
		_transport.SendCommandAsync(JsonHelpers.ToObject(message), cancellationToken);

	public Task<JsonElement> SendMessageAsync(JsonObject message, CancellationToken cancellationToken = default) =>
		_transport.SendCommandAsync((JsonObject)message.DeepClone(), cancellationToken);

	public Task<IAsyncDisposable> SubscribeEventsAsync(string? eventType, Action<HassEvent> callback, CancellationToken cancellationToken = default)
	{
		JsonObject message = new() { ["type"] = "subscribe_events" };
		if (eventType is not null)
		{
			message["event_type"] = eventType;
		}

		return _transport.SubscribeAsync(
			message,
			raw =>
			{
				var hassEvent = new HassEvent(
					raw.TryGetProperty("event_type", out var type) ? type.GetString() ?? "" : "",
					raw.TryGetProperty("data", out var data) ? data.Clone() : default,
					raw.TryGetProperty("time_fired", out var fired) && DateTimeOffset.TryParse(fired.GetString(), CultureInfo.InvariantCulture, out var time) ? time : default,
					raw.Clone());
				Raise(() => callback(hassEvent));
			},
			cancellationToken);
	}

	public async ValueTask DisposeAsync()
	{
		if (_entitiesSubscription is not null)
		{
			try
			{
				await _entitiesSubscription.DisposeAsync();
			}
			catch
			{
				// The connection may already be gone.
			}
		}

		await _transport.DisposeAsync();
	}

	private void Raise(Action action)
	{
		if (_context is null || SynchronizationContext.Current == _context)
		{
			action();
		}
		else
		{
			_context.Post(_ => action(), null);
		}
	}

	private sealed class ActionDisposable(Action action) : IDisposable
	{
		private Action? _action = action;

		public void Dispose() => Interlocked.Exchange(ref _action, null)?.Invoke();
	}
}
