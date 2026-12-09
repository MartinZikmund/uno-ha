using System.Text.Json;
using Windows.UI;

namespace MZikmund.HomeAssistant.Uno;

public enum HostKind
{
	/// <summary>Running outside Home Assistant (dev mode or mock).</summary>
	Standalone,

	/// <summary>Full-screen sidebar panel.</summary>
	Panel,

	/// <summary>Lovelace card (<c>custom:uno-app-card</c>).</summary>
	Card,
}

public sealed record HostUser(string Id, string Name, bool IsAdmin);

/// <summary>
/// The Home Assistant theme the app is shown in. Colors are null when the host did not provide them.
/// </summary>
public sealed record HostTheme(
	bool DarkMode,
	string? Name,
	Color? PrimaryColor,
	Color? AccentColor,
	Color? PrimaryBackgroundColor,
	Color? CardBackgroundColor,
	Color? PrimaryTextColor)
{
	public static HostTheme Default { get; } = new(false, null, null, null, null, null, null);
}

/// <summary>
/// Where and for whom the app is shown.
/// </summary>
public sealed record HostContext(HostKind Kind, JsonElement Config, HostUser? User, string Language, HostTheme Theme)
{
	public static HostContext Standalone { get; } = new(HostKind.Standalone, default, null, "en", HostTheme.Default);

	/// <summary>
	/// Reads a string from the card or panel configuration (e.g. a custom key in the card YAML).
	/// </summary>
	public string? GetConfigValue(string key) =>
		Config.ValueKind == JsonValueKind.Object && Config.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: null;
}
