using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MZikmund.HomeAssistant.Uno.Transport;

/// <summary>
/// Uses the already-authenticated <c>hass</c> object of the hosting panel or card (no token needed).
/// </summary>
[SupportedOSPlatform("browser")]
public sealed partial class JsHassTransport : IHassTransport
{
	private HostContext _host = HostContext.Standalone;

	/// <summary>
	/// True when the app runs inside an uno_ha panel or card.
	/// </summary>
	public static bool IsAvailable => OperatingSystem.IsBrowser() && Interop.IsHosted();

	public HostContext Host => _host;

	public event EventHandler<HostContext>? HostChanged;

	public bool IsVisible { get; private set; } = true;

	public event EventHandler<bool>? VisibilityChanged;

	public Task ConnectAsync(CancellationToken cancellationToken = default)
	{
		if (!Interop.IsHosted())
		{
			throw new InvalidOperationException("Not running inside a Home Assistant uno_ha panel or card.");
		}

		_host = HostContextParser.Parse(Interop.GetContext());
		Interop.OnContextChanged(json =>
		{
			_host = HostContextParser.Parse(json);
			HostChanged?.Invoke(this, _host);
		});
		IsVisible = Interop.IsVisible();
		Interop.OnVisibilityChanged(visible =>
		{
			IsVisible = visible;
			VisibilityChanged?.Invoke(this, visible);
		});
		return Task.CompletedTask;
	}

	public async Task<JsonElement> SendCommandAsync(JsonObject message, CancellationToken cancellationToken = default)
	{
		string json;
		try
		{
			json = await Interop.SendCommand(message.ToJsonString()).WaitAsync(cancellationToken);
		}
		catch (JSException ex)
		{
			throw ToHomeAssistantException(ex);
		}

		using var document = JsonDocument.Parse(json);
		return document.RootElement.Clone();
	}

	public async Task<IAsyncDisposable> SubscribeAsync(JsonObject message, Action<JsonElement> onEvent, CancellationToken cancellationToken = default)
	{
		int id;
		try
		{
			id = await Interop.Subscribe(message.ToJsonString(), json =>
			{
				using var document = JsonDocument.Parse(json);
				onEvent(document.RootElement.Clone());
			}).WaitAsync(cancellationToken);
		}
		catch (JSException ex)
		{
			throw ToHomeAssistantException(ex);
		}

		return new Subscription(id);
	}

	public ValueTask DisposeAsync() => ValueTask.CompletedTask;

	internal static async Task<string?> GetDevConfigAsync() =>
		OperatingSystem.IsBrowser() ? await Interop.GetDevConfig() : null;

	private static HomeAssistantException ToHomeAssistantException(JSException ex)
	{
		var text = ex.Message.StartsWith("Error: ", StringComparison.Ordinal) ? ex.Message[7..] : ex.Message;
		var separator = text.IndexOf(": ", StringComparison.Ordinal);
		return separator > 0
			? new HomeAssistantException(text[..separator], text[(separator + 2)..])
			: new HomeAssistantException("js_error", text);
	}

	private sealed class Subscription(int id) : IAsyncDisposable
	{
		private int _disposed;

		public async ValueTask DisposeAsync()
		{
			if (Interlocked.Exchange(ref _disposed, 1) == 0)
			{
				await Interop.Unsubscribe(id);
			}
		}
	}

	private static partial class Interop
	{
		[JSImport("globalThis.UnoHaBridge.isHosted")]
		public static partial bool IsHosted();

		[JSImport("globalThis.UnoHaBridge.getContext")]
		public static partial string? GetContext();

		[JSImport("globalThis.UnoHaBridge.onContextChanged")]
		public static partial void OnContextChanged([JSMarshalAs<JSType.Function<JSType.String>>] Action<string> callback);

		[JSImport("globalThis.UnoHaBridge.isVisible")]
		public static partial bool IsVisible();

		[JSImport("globalThis.UnoHaBridge.onVisibilityChanged")]
		public static partial void OnVisibilityChanged([JSMarshalAs<JSType.Function<JSType.Boolean>>] Action<bool> callback);

		[JSImport("globalThis.UnoHaBridge.sendCommand")]
		[return: JSMarshalAs<JSType.Promise<JSType.String>>]
		public static partial Task<string> SendCommand(string json);

		[JSImport("globalThis.UnoHaBridge.subscribe")]
		[return: JSMarshalAs<JSType.Promise<JSType.Number>>]
		public static partial Task<int> Subscribe(string json, [JSMarshalAs<JSType.Function<JSType.String>>] Action<string> callback);

		[JSImport("globalThis.UnoHaBridge.unsubscribe")]
		[return: JSMarshalAs<JSType.Promise<JSType.Void>>]
		public static partial Task Unsubscribe(int id);

		[JSImport("globalThis.UnoHaBridge.getDevConfig")]
		[return: JSMarshalAs<JSType.Promise<JSType.String>>]
		public static partial Task<string?> GetDevConfig();
	}
}
