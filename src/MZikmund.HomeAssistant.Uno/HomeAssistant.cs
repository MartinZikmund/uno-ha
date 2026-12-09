using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MZikmund.HomeAssistant.Uno.Transport;

namespace MZikmund.HomeAssistant.Uno;

public sealed class HomeAssistantOptions
{
	/// <summary>Use this transport instead of auto-detecting one.</summary>
	public IHassTransport? Transport { get; set; }

	/// <summary>Dev mode: Home Assistant base URL. Falls back to <c>UNO_HA_URL</c> or the generated <c>uno-ha.dev.json</c>.</summary>
	public Uri? Url { get; set; }

	/// <summary>Dev mode: long-lived access token. Falls back to <c>UNO_HA_TOKEN</c> or the generated <c>uno-ha.dev.json</c>.</summary>
	public string? AccessToken { get; set; }

	/// <summary>Stop entity updates while the host keeps the app alive off screen (default true).</summary>
	public bool PauseWhenHidden { get; set; } = true;

	/// <summary>When no Home Assistant is reachable, run against <see cref="MockHassTransport.CreateDemo"/> instead of failing.</summary>
	public bool FallBackToMock { get; set; }
}

/// <summary>
/// Entry point: <c>await HomeAssistant.InitializeAsync()</c> once at startup, then use <see cref="Current"/> or DI.
/// </summary>
public static class HomeAssistant
{
	private static IHomeAssistant? _current;

	public static IHomeAssistant Current =>
		_current ?? throw new InvalidOperationException("Call HomeAssistant.InitializeAsync() first.");

	public static bool IsInitialized => _current is not null;

	/// <summary>
	/// Picks a transport: the hosting panel/card when inside Home Assistant, otherwise a direct
	/// websocket (dev mode), otherwise the mock (when allowed). Waits for the initial states.
	/// </summary>
	public static async Task<IHomeAssistant> InitializeAsync(HomeAssistantOptions? options = null, CancellationToken cancellationToken = default)
	{
		options ??= new();
		var transport = options.Transport ?? await SelectTransportAsync(options);
		HomeAssistantClient client = new(transport, options.PauseWhenHidden);
		await client.StartAsync(cancellationToken);

		if (_current is { } previous)
		{
			await previous.DisposeAsync();
		}

		_current = client;
		return client;
	}

	/// <summary>
	/// Registers <see cref="Current"/> as <see cref="IHomeAssistant"/>. Call after <see cref="InitializeAsync"/>.
	/// </summary>
	public static IServiceCollection AddHomeAssistant(this IServiceCollection services) =>
		services.AddSingleton(_ => Current);

	private static async Task<IHassTransport> SelectTransportAsync(HomeAssistantOptions options)
	{
		if (OperatingSystem.IsBrowser() && JsHassTransport.IsAvailable)
		{
			return new JsHassTransport();
		}

		var (url, token) = await ResolveDevConnectionAsync(options);
		if (url is not null && !string.IsNullOrEmpty(token))
		{
			return new WebSocketHassTransport(url, token);
		}

		if (options.FallBackToMock)
		{
			return MockHassTransport.CreateDemo();
		}

		throw new InvalidOperationException(
			"Not running inside Home Assistant and no dev connection configured. Set HomeAssistant:Url/HomeAssistant:Token user-secrets " +
			"(or UNO_HA_URL/UNO_HA_TOKEN), or enable FallBackToMock.");
	}

	private static async Task<(Uri? Url, string? Token)> ResolveDevConnectionAsync(HomeAssistantOptions options)
	{
		var url = options.Url;
		var token = options.AccessToken;

		if (!OperatingSystem.IsBrowser())
		{
			url ??= Uri.TryCreate(Environment.GetEnvironmentVariable("UNO_HA_URL"), UriKind.Absolute, out var envUrl) ? envUrl : null;
			token ??= Environment.GetEnvironmentVariable("UNO_HA_TOKEN");
		}
		else if (url is null || token is null)
		{
			var json = await JsHassTransport.GetDevConfigAsync();
			if (!string.IsNullOrEmpty(json))
			{
				using var document = JsonDocument.Parse(json);
				var root = document.RootElement;
				if (url is null && root.TryGetProperty("url", out var u) && Uri.TryCreate(u.GetString(), UriKind.Absolute, out var parsed))
				{
					url = parsed;
				}

				if (token is null && root.TryGetProperty("token", out var t))
				{
					token = t.GetString();
				}
			}
		}

		return (url, token);
	}
}
