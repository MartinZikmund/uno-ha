using System.Text.Json;
using System.Text.Json.Nodes;

namespace MZikmund.HomeAssistant.Uno.Transport;

/// <summary>
/// Moves Home Assistant websocket messages. Message shapes follow the HA websocket API,
/// minus the <c>id</c> field, which the transport owns.
/// </summary>
public interface IHassTransport : IAsyncDisposable
{
	HostContext Host { get; }

	event EventHandler<HostContext>? HostChanged;

	/// <summary>False while the host keeps the app alive but off screen.</summary>
	bool IsVisible { get; }

	event EventHandler<bool>? VisibilityChanged;

	Task ConnectAsync(CancellationToken cancellationToken = default);

	/// <summary>
	/// Sends a command and returns its <c>result</c>. Throws <see cref="HomeAssistantException"/> on failure.
	/// </summary>
	Task<JsonElement> SendCommandAsync(JsonObject message, CancellationToken cancellationToken = default);

	/// <summary>
	/// Starts a subscription (<c>subscribe_events</c>, <c>subscribe_entities</c>, ...) and calls
	/// <paramref name="onEvent"/> with each message's <c>event</c> payload.
	/// </summary>
	Task<IAsyncDisposable> SubscribeAsync(JsonObject message, Action<JsonElement> onEvent, CancellationToken cancellationToken = default);
}
