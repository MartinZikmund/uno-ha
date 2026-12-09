using System.Text.Json;
using MZikmund.HomeAssistant.Uno.Theming;

namespace MZikmund.HomeAssistant.Uno;

/// <summary>
/// Reads the context JSON produced by the host element (uno-ha.js).
/// </summary>
internal static class HostContextParser
{
	public static HostContext Parse(string? json)
	{
		if (string.IsNullOrEmpty(json))
		{
			return HostContext.Standalone;
		}

		using var document = JsonDocument.Parse(json);
		var root = document.RootElement;

		var kind = String(root, "kind") switch
		{
			"panel" => HostKind.Panel,
			"card" => HostKind.Card,
			_ => HostKind.Standalone,
		};

		HostUser? user = null;
		if (root.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object)
		{
			user = new HostUser(String(u, "id") ?? "", String(u, "name") ?? "", u.TryGetProperty("isAdmin", out var admin) && admin.ValueKind == JsonValueKind.True);
		}

		var theme = HostTheme.Default;
		if (root.TryGetProperty("theme", out var t) && t.ValueKind == JsonValueKind.Object)
		{
			theme = new HostTheme(
				t.TryGetProperty("darkMode", out var dark) && dark.ValueKind == JsonValueKind.True,
				String(t, "name"),
				CssColor.Parse(String(t, "primaryColor")),
				CssColor.Parse(String(t, "accentColor")),
				CssColor.Parse(String(t, "primaryBackgroundColor")),
				CssColor.Parse(String(t, "cardBackgroundColor")),
				CssColor.Parse(String(t, "primaryTextColor")));
		}

		var config = root.TryGetProperty("config", out var c) ? c.Clone() : default;
		return new HostContext(kind, config, user, String(root, "language") ?? "en", theme);
	}

	private static string? String(JsonElement element, string name) =>
		element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
