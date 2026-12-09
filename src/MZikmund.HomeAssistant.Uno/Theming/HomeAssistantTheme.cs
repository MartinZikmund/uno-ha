using Microsoft.UI.Xaml;
using Windows.UI;

namespace MZikmund.HomeAssistant.Uno.Theming;

public enum AccentSource
{
	/// <summary>HA <c>--primary-color</c> (buttons, toggles; closest to the WinUI accent role).</summary>
	PrimaryColor,

	/// <summary>HA <c>--accent-color</c>.</summary>
	AccentColor,

	/// <summary>Leave the Uno accent alone.</summary>
	None,
}

/// <summary>
/// Applies the Home Assistant theme to the app and keeps following it.
/// </summary>
public static class HomeAssistantTheme
{
	/// <summary>
	/// Maps HA dark mode to <see cref="FrameworkElement.RequestedTheme"/> of the window content and the HA
	/// color to the Uno accent color. Re-applies on theme changes until the returned handle is disposed.
	/// </summary>
	public static IDisposable Follow(IHomeAssistant homeAssistant, Window window, AccentSource accent = AccentSource.PrimaryColor)
	{
		void Apply(HostContext host)
		{
			if (host.Kind == HostKind.Standalone)
			{
				return;
			}

			if (window.Content is FrameworkElement root)
			{
				root.RequestedTheme = ToElementTheme(host.Theme);
			}

			if (GetAccent(host.Theme, accent) is { } color)
			{
				global::Uno.UI.FeatureConfiguration.AccentColor.OverrideAccentColor = color;
			}
		}

		void OnHostChanged(object? sender, HostContext host) => Apply(host);

		Apply(homeAssistant.Host);
		homeAssistant.HostChanged += OnHostChanged;
		return new Unsubscriber(() => homeAssistant.HostChanged -= OnHostChanged);
	}

	public static ElementTheme ToElementTheme(HostTheme theme) => theme.DarkMode ? ElementTheme.Dark : ElementTheme.Light;

	public static Color? GetAccent(HostTheme theme, AccentSource source) => source switch
	{
		AccentSource.PrimaryColor => theme.PrimaryColor ?? theme.AccentColor,
		AccentSource.AccentColor => theme.AccentColor ?? theme.PrimaryColor,
		_ => null,
	};

	private sealed class Unsubscriber(Action action) : IDisposable
	{
		private Action? _action = action;

		public void Dispose() => Interlocked.Exchange(ref _action, null)?.Invoke();
	}
}
