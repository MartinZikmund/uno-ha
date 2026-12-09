using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MZikmund.HomeAssistant.Uno.Transport;

/// <summary>
/// Talks to Home Assistant directly over its websocket API with a long-lived access token.
/// Meant for development outside Home Assistant.
/// </summary>
public sealed class WebSocketHassTransport(Uri baseUrl, string accessToken) : IHassTransport
{
	private readonly ClientWebSocket _socket = new();
	private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
	private readonly ConcurrentDictionary<int, Action<JsonElement>> _subscriptions = new();
	private readonly SemaphoreSlim _sendLock = new(1, 1);
	private readonly CancellationTokenSource _lifetime = new();
	private int _nextId;
	private Task? _receiveLoop;

	public HostContext Host => HostContext.Standalone;

	public event EventHandler<HostContext>? HostChanged
	{
		add { }
		remove { }
	}

	public bool IsVisible => true;

	public event EventHandler<bool>? VisibilityChanged
	{
		add { }
		remove { }
	}

	public async Task ConnectAsync(CancellationToken cancellationToken = default)
	{
		var wsUrl = new UriBuilder(baseUrl)
		{
			Scheme = baseUrl.Scheme == "https" ? "wss" : "ws",
			Path = baseUrl.AbsolutePath.TrimEnd('/') + "/api/websocket",
		}.Uri;

		await _socket.ConnectAsync(wsUrl, cancellationToken);

		var required = await ReceiveAsync(cancellationToken);
		if (required.GetProperty("type").GetString() != "auth_required")
		{
			throw new HomeAssistantException("protocol", "Expected auth_required");
		}

		await SendRawAsync(new JsonObject { ["type"] = "auth", ["access_token"] = accessToken }, cancellationToken);
		var auth = await ReceiveAsync(cancellationToken);
		if (auth.GetProperty("type").GetString() != "auth_ok")
		{
			var message = auth.TryGetProperty("message", out var m) ? m.GetString() : null;
			throw new HomeAssistantException("auth_invalid", message ?? "Authentication failed");
		}

		_receiveLoop = Task.Run(ReceiveLoopAsync);
	}

	public async Task<JsonElement> SendCommandAsync(JsonObject message, CancellationToken cancellationToken = default)
	{
		var id = Interlocked.Increment(ref _nextId);
		TaskCompletionSource<JsonElement> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
		_pending[id] = result;
		message["id"] = id;

		try
		{
			await SendRawAsync(message, cancellationToken);
			using (cancellationToken.Register(() => result.TrySetCanceled(cancellationToken)))
			{
				return await result.Task;
			}
		}
		finally
		{
			_pending.TryRemove(id, out _);
		}
	}

	public async Task<IAsyncDisposable> SubscribeAsync(JsonObject message, Action<JsonElement> onEvent, CancellationToken cancellationToken = default)
	{
		// Register the handler before sending so the first event is not lost.
		var id = Interlocked.Increment(ref _nextId);
		_subscriptions[id] = onEvent;
		TaskCompletionSource<JsonElement> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
		_pending[id] = result;
		message["id"] = id;

		try
		{
			await SendRawAsync(message, cancellationToken);
			await result.Task.WaitAsync(cancellationToken);
		}
		catch
		{
			_subscriptions.TryRemove(id, out _);
			throw;
		}
		finally
		{
			_pending.TryRemove(id, out _);
		}

		return new Subscription(this, id);
	}

	public async ValueTask DisposeAsync()
	{
		_lifetime.Cancel();
		try
		{
			if (_socket.State == WebSocketState.Open)
			{
				using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2));
				await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
			}
		}
		catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
		{
			// Closing is best effort.
		}

		if (_receiveLoop is not null)
		{
			await _receiveLoop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
		}

		_socket.Dispose();
	}

	private async Task ReceiveLoopAsync()
	{
		try
		{
			while (!_lifetime.IsCancellationRequested)
			{
				var message = await ReceiveAsync(_lifetime.Token);
				Dispatch(message);
			}
		}
		catch (Exception ex)
		{
			foreach (var pending in _pending.Values)
			{
				pending.TrySetException(ex is OperationCanceledException ? new ObjectDisposedException(nameof(WebSocketHassTransport)) : ex);
			}
		}
	}

	private void Dispatch(JsonElement message)
	{
		// HA may coalesce several messages into one JSON array.
		if (message.ValueKind == JsonValueKind.Array)
		{
			foreach (var item in message.EnumerateArray())
			{
				Dispatch(item);
			}

			return;
		}

		if (!message.TryGetProperty("id", out var idElement))
		{
			return;
		}

		var id = idElement.GetInt32();
		switch (message.GetProperty("type").GetString())
		{
			case "result" when _pending.TryGetValue(id, out var pending):
				if (message.GetProperty("success").GetBoolean())
				{
					pending.TrySetResult(message.TryGetProperty("result", out var result) ? result.Clone() : default);
				}
				else
				{
					var error = message.GetProperty("error");
					pending.TrySetException(new HomeAssistantException(
						error.GetProperty("code").GetString() ?? "unknown",
						error.TryGetProperty("message", out var text) ? text.GetString() ?? "" : ""));
				}

				break;
			case "event" when _subscriptions.TryGetValue(id, out var handler):
				handler(message.GetProperty("event").Clone());
				break;
		}
	}

	private async Task SendRawAsync(JsonObject message, CancellationToken cancellationToken)
	{
		var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
		await _sendLock.WaitAsync(cancellationToken);
		try
		{
			await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
		}
		finally
		{
			_sendLock.Release();
		}
	}

	private async Task<JsonElement> ReceiveAsync(CancellationToken cancellationToken)
	{
		using MemoryStream buffer = new();
		var chunk = new byte[16 * 1024];
		while (true)
		{
			var received = await _socket.ReceiveAsync(chunk, cancellationToken);
			if (received.MessageType == WebSocketMessageType.Close)
			{
				throw new WebSocketException("Home Assistant closed the connection");
			}

			buffer.Write(chunk, 0, received.Count);
			if (received.EndOfMessage)
			{
				break;
			}
		}

		using var document = JsonDocument.Parse(buffer.ToArray());
		return document.RootElement.Clone();
	}

	private sealed class Subscription(WebSocketHassTransport owner, int id) : IAsyncDisposable
	{
		private int _disposed;

		public async ValueTask DisposeAsync()
		{
			if (Interlocked.Exchange(ref _disposed, 1) == 1 || !owner._subscriptions.TryRemove(id, out _))
			{
				return;
			}

			await owner.SendCommandAsync(new JsonObject { ["type"] = "unsubscribe_events", ["subscription"] = id });
		}
	}
}
