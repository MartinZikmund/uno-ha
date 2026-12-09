using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MZikmund.HomeAssistant.Uno;

/// <summary>
/// Typed access to the Home Assistant instance the app runs in (or connects to in dev mode).
/// Events are raised on the synchronization context that was current when the client was created.
/// </summary>
public interface IHomeAssistant : IAsyncDisposable
{
	/// <summary>Where the app is shown: panel, card or standalone, plus user, language and theme.</summary>
	HostContext Host { get; }

	event EventHandler<HostContext>? HostChanged;

	/// <summary>
	/// False while the app is kept alive off screen. With pausing on (the default) entity updates stop
	/// meanwhile and the states are resynchronized when the app is shown again.
	/// </summary>
	bool IsVisible { get; }

	event EventHandler<bool>? VisibilityChanged;

	/// <summary>All entity states, kept live.</summary>
	IReadOnlyDictionary<string, EntityState> States { get; }

	event EventHandler<StateChangedEventArgs>? StateChanged;

	EntityState? GetState(string entityId);

	/// <summary>
	/// Calls <paramref name="callback"/> whenever the entity changes (null when removed). Dispose to stop.
	/// </summary>
	IDisposable SubscribeEntity(string entityId, Action<EntityState?> callback);

	/// <summary>
	/// Performs an action (formerly "service"), e.g. <c>CallActionAsync("light", "turn_on", new { entity_id = "light.kitchen" })</c>.
	/// </summary>
	Task<JsonElement> CallActionAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TData>(
		string domain, string action, TData data, CancellationToken cancellationToken = default);

	Task<JsonElement> CallActionAsync(string domain, string action, CancellationToken cancellationToken = default);

	Task TriggerAutomationAsync(string automationEntityId, bool skipCondition = true, CancellationToken cancellationToken = default);

	Task RunScriptAsync(string scriptEntityId, IReadOnlyDictionary<string, object?>? variables = null, CancellationToken cancellationToken = default);

	/// <summary>
	/// Raw websocket escape hatch: sends any command (without <c>id</c>) and returns its result,
	/// e.g. <c>SendMessageAsync(new { type = "config/area_registry/list" })</c>.
	/// </summary>
	Task<JsonElement> SendMessageAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TMessage>(
		TMessage message, CancellationToken cancellationToken = default);

	Task<JsonElement> SendMessageAsync(JsonObject message, CancellationToken cancellationToken = default);

	/// <summary>
	/// Subscribes to bus events of one type (or all, when null). Dispose the result to unsubscribe.
	/// </summary>
	Task<IAsyncDisposable> SubscribeEventsAsync(string? eventType, Action<HassEvent> callback, CancellationToken cancellationToken = default);
}
