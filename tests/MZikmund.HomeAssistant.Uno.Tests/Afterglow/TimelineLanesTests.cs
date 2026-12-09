using System.Text.Json;
using Afterglow.Core;
using static MZikmund.HomeAssistant.Uno.Tests.Afterglow.TestHouse;

namespace MZikmund.HomeAssistant.Uno.Tests.Afterglow;

[TestClass]
public sealed class TimelineLanesTests
{
	private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

	private static HistorySample Sample(int hour, string state, object? attributes = null) =>
		new(T0.AddHours(hour), state, JsonSerializer.SerializeToElement(attributes ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()));

	private static readonly Room Den = new("den", "Den",
	[
		new("light.a", EntityRole.Light),
		new("light.b", EntityRole.Light),
		new("binary_sensor.motion", EntityRole.Presence),
		new("cover.window", EntityRole.Opening),
		new("sensor.t", EntityRole.Temperature),
	]);

	[TestMethod]
	public void Glow_segments_follow_the_lights_and_merge_when_unchanged()
	{
		HistoryStore store = new();
		store.Add("light.a", [Sample(0, "off"), Sample(2, "on", new { brightness = 255, rgb_color = new[] { 255, 0, 0 } }), Sample(6, "off")]);
		store.Add("light.b", [Sample(0, "off"), Sample(4, "on", new { brightness = 255, rgb_color = new[] { 0, 0, 255 } }), Sample(8, "off")]);
		store.Add("sensor.t", [Sample(0, "20"), Sample(3, "21.5"), Sample(5, "bad")]);
		store.Add("binary_sensor.motion", [Sample(0, "on"), Sample(1, "off"), Sample(5, "on"), Sample(6, "on")]);
		store.Add("cover.window", [Sample(0, "closed"), Sample(7, "open")]);

		var lane = TimelineLanes.Build(Den, store, t => TimelineLanes.LookupAt(store, _ => null, t), T0, T0.AddHours(12));

		CollectionAssert.AreEqual(
			new[] { (2, 4, "#FF0000"), (4, 6, "#800080"), (6, 8, "#0000FF") },
			lane.Glow.Select(g => ((int)(g.Start - T0).TotalHours, (int)(g.End - T0).TotalHours, g.Color.ToString())).ToArray());
		CollectionAssert.AreEqual(new[] { T0.AddHours(5) }, lane.MotionTicks.ToArray(), "rising edges inside the window only");
		CollectionAssert.AreEqual(new[] { T0.AddHours(7) }, lane.OpenTicks.ToArray());
		CollectionAssert.AreEqual(new[] { 20.0, 21.5 }, lane.Temperature.Select(p => p.Value).ToArray());
	}

	[TestMethod]
	public void Lookup_fills_attributes_history_did_not_keep()
	{
		HistoryStore store = new();
		store.Add("light.a", [Sample(0, "on", new { friendly_name = "A" })]);
		var live = State("light.a", "off", new { friendly_name = "A now", rgb_color = new[] { 1, 2, 3 } });

		var past = TimelineLanes.LookupAt(store, id => id == "light.a" ? live : null, T0.AddHours(1))("light.a")!;

		Assert.AreEqual("on", past.State);
		Assert.AreEqual("A", past.FriendlyName);
		Assert.AreEqual(new Rgb(1, 2, 3), SnapshotBuilder.LightColor(past));
		Assert.IsNull(TimelineLanes.LookupAt(store, _ => live, T0.AddHours(-1))("light.a"), "nothing before history starts");
	}
}
