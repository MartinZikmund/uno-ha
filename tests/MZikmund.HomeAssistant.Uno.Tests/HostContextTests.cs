using Microsoft.UI.Xaml;
using MZikmund.HomeAssistant.Uno.Theming;
using Windows.UI;

namespace MZikmund.HomeAssistant.Uno.Tests;

[TestClass]
public sealed class HostContextTests
{
	[TestMethod]
	public void Parses_card_context()
	{
		var host = HostContextParser.Parse("""
			{"kind":"card","config":{"type":"custom:uno-app-card","app":"lights","room":"den"},
			 "user":{"id":"u1","name":"Dev","isAdmin":true},"language":"cs",
			 "theme":{"darkMode":true,"name":"default","primaryColor":"#03a9f4","accentColor":"rgb(255, 152, 0)",
			          "primaryBackgroundColor":"#111111","cardBackgroundColor":"#1c1c1c","primaryTextColor":"#e1e1e1"}}
			""");

		Assert.AreEqual(HostKind.Card, host.Kind);
		Assert.AreEqual("lights", host.GetConfigValue("app"));
		Assert.AreEqual("den", host.GetConfigValue("room"));
		Assert.AreEqual(new HostUser("u1", "Dev", true), host.User);
		Assert.AreEqual("cs", host.Language);
		Assert.IsTrue(host.Theme.DarkMode);
		Assert.AreEqual(Color.FromArgb(255, 0x03, 0xa9, 0xf4), host.Theme.PrimaryColor);
		Assert.AreEqual(Color.FromArgb(255, 255, 152, 0), host.Theme.AccentColor);
	}

	[TestMethod]
	public void Missing_context_is_standalone()
	{
		Assert.AreEqual(HostKind.Standalone, HostContextParser.Parse(null).Kind);
		Assert.AreEqual(HostKind.Panel, HostContextParser.Parse("""{"kind":"panel"}""").Kind);
	}

	[TestMethod]
	[DataRow("#fff", 255, 255, 255, 255)]
	[DataRow("#03A9F4", 255, 3, 169, 244)]
	[DataRow("#03a9f480", 128, 3, 169, 244)]
	[DataRow("rgb(3, 169, 244)", 255, 3, 169, 244)]
	[DataRow("rgba(3,169,244,0.5)", 128, 3, 169, 244)]
	[DataRow("rgb(3 169 244 / 50%)", 128, 3, 169, 244)]
	public void Parses_css_colors(string css, int a, int r, int g, int b) =>
		Assert.AreEqual(Color.FromArgb((byte)a, (byte)r, (byte)g, (byte)b), CssColor.Parse(css));

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("var(--x)")]
	[DataRow("#12")]
	[DataRow("rgb(1,2)")]
	public void Rejects_unknown_colors(string? css) => Assert.IsNull(CssColor.Parse(css));

	[TestMethod]
	public void Maps_theme_to_element_theme_and_accent()
	{
		var primary = Color.FromArgb(255, 1, 2, 3);
		var accent = Color.FromArgb(255, 4, 5, 6);
		var theme = HostTheme.Default with { DarkMode = true, PrimaryColor = primary, AccentColor = accent };

		Assert.AreEqual(ElementTheme.Dark, HomeAssistantTheme.ToElementTheme(theme));
		Assert.AreEqual(ElementTheme.Light, HomeAssistantTheme.ToElementTheme(HostTheme.Default));
		Assert.AreEqual(primary, HomeAssistantTheme.GetAccent(theme, AccentSource.PrimaryColor));
		Assert.AreEqual(accent, HomeAssistantTheme.GetAccent(theme, AccentSource.AccentColor));
		Assert.AreEqual(accent, HomeAssistantTheme.GetAccent(theme with { PrimaryColor = null }, AccentSource.PrimaryColor));
		Assert.IsNull(HomeAssistantTheme.GetAccent(theme, AccentSource.None));
	}
}
