using System.Text.Json.Nodes;
using Afterglow.Core;
using static MZikmund.HomeAssistant.Uno.Tests.Afterglow.TestHouse;

namespace MZikmund.HomeAssistant.Uno.Tests.Afterglow;

[TestClass]
public sealed class SnapshotTests
{
	[TestMethod]
	[DataRow("light.x", null, EntityRole.Light)]
	[DataRow("binary_sensor.x", "motion", EntityRole.Presence)]
	[DataRow("binary_sensor.x", "occupancy", EntityRole.Presence)]
	[DataRow("binary_sensor.x", "presence", EntityRole.Presence)]
	[DataRow("binary_sensor.x", "door", EntityRole.Opening)]
	[DataRow("binary_sensor.x", "window", EntityRole.Opening)]
	[DataRow("binary_sensor.x", "garage_door", EntityRole.Opening)]
	[DataRow("binary_sensor.x", "opening", EntityRole.Opening)]
	[DataRow("cover.x", "blind", EntityRole.Opening)]
	[DataRow("lock.x", null, EntityRole.Opening)]
	[DataRow("climate.x", null, EntityRole.Climate)]
	[DataRow("sensor.x", "temperature", EntityRole.Temperature)]
	[DataRow("sensor.x", "humidity", EntityRole.Humidity)]
	[DataRow("media_player.x", null, EntityRole.Media)]
	[DataRow("switch.x", null, EntityRole.Switch)]
	[DataRow("fan.x", null, EntityRole.Switch)]
	[DataRow("binary_sensor.x", "smoke", EntityRole.Alert)]
	[DataRow("binary_sensor.x", "gas", EntityRole.Alert)]
	[DataRow("binary_sensor.x", "moisture", EntityRole.Alert)]
	[DataRow("binary_sensor.x", "problem", EntityRole.Alert)]
	public void Classifies_by_domain_and_device_class(string entityId, string? deviceClass, EntityRole expected) =>
		Assert.AreEqual(expected, EntityClassifier.Classify(State(entityId, "on", deviceClass is null ? null : new { device_class = deviceClass })));

	[TestMethod]
	[DataRow("sensor.x", "battery")]
	[DataRow("sensor.x", null)]
	[DataRow("binary_sensor.x", "battery_charging")]
	[DataRow("weather.x", null)]
	[DataRow("automation.x", null)]
	public void Ignores_everything_else(string entityId, string? deviceClass) =>
		Assert.IsNull(EntityClassifier.Classify(State(entityId, "on", deviceClass is null ? null : new { device_class = deviceClass })));

	[TestMethod]
	[DataRow("cover.x", "open", true)]
	[DataRow("cover.x", "closed", false)]
	[DataRow("lock.x", "unlocked", true)]
	[DataRow("lock.x", "locked", false)]
	[DataRow("binary_sensor.x", "on", true)]
	[DataRow("binary_sensor.x", "unavailable", false)]
	public void Knows_what_is_open(string entityId, string state, bool open) =>
		Assert.AreEqual(open, EntityClassifier.IsOpen(State(entityId, state)));

	[TestMethod]
	public void Glow_blends_colors_weighted_by_brightness()
	{
		Room room = new("r", "Room", [new("light.a", EntityRole.Light), new("light.b", EntityRole.Light), new("light.c", EntityRole.Light)]);
		Dictionary<string, EntityState> states = new()
		{
			["light.a"] = State("light.a", "on", new { brightness = 255, rgb_color = new[] { 255, 0, 0 } }),
			["light.b"] = State("light.b", "on", new { brightness = 85, rgb_color = new[] { 0, 0, 255 } }),
			["light.c"] = State("light.c", "off"),
		};

		var snapshot = SnapshotBuilder.Build(room, states.GetValueOrDefault);

		// weights 1 and 1/3 -> 3/4 red, 1/4 blue
		Assert.AreEqual(new Rgb(191, 0, 64), snapshot.GlowColor);
		Assert.AreEqual(2, snapshot.LightsOn);
		Assert.AreEqual(3, snapshot.LightsTotal);
		// 0.6 * max(1) + 0.4 * (1 + 1/3) / 3
		Assert.AreEqual(0.78, snapshot.Intensity, 0.001);
	}

	[TestMethod]
	public void Color_temperature_and_default_warm_are_used_without_rgb()
	{
		Assert.AreEqual(Rgb.Warm, SnapshotBuilder.LightColor(State("light.a", "on")));
		var warm = SnapshotBuilder.LightColor(State("light.a", "on", new { color_temp_kelvin = 2200 }));
		var cool = SnapshotBuilder.LightColor(State("light.a", "on", new { color_temp_kelvin = 6500 }));
		Assert.AreEqual(255, warm.R);
		Assert.IsLessThan(warm.G, (int)warm.B);
		Assert.IsGreaterThan(warm.B + 100, (int)cool.B);
		Assert.AreEqual(1.0, SnapshotBuilder.LightLevel(State("light.a", "on")));
	}

	[TestMethod]
	public void Unavailable_entities_are_ignored()
	{
		Room room = new("r", "Room",
		[
			new("light.a", EntityRole.Light),
			new("light.gone", EntityRole.Light),
			new("sensor.t", EntityRole.Temperature),
			new("sensor.t2", EntityRole.Temperature),
			new("cover.c", EntityRole.Opening),
		]);
		Dictionary<string, EntityState> states = new()
		{
			["light.a"] = State("light.a", "off"),
			["light.gone"] = State("light.gone", "unavailable", new { brightness = 255 }),
			["sensor.t"] = State("sensor.t", "unknown"),
			["sensor.t2"] = State("sensor.t2", "21.5", new { unit_of_measurement = "°C" }),
			["cover.c"] = State("cover.c", "unavailable"),
		};

		var snapshot = SnapshotBuilder.Build(room, states.GetValueOrDefault);

		Assert.AreEqual(0, snapshot.LightsOn);
		Assert.AreEqual(1, snapshot.LightsTotal);
		Assert.AreEqual(0, snapshot.Intensity);
		Assert.AreEqual(Rgb.Black, snapshot.GlowColor);
		Assert.AreEqual(21.5, snapshot.Temperature);
		Assert.AreEqual(0, snapshot.OpenCount);
	}

	[TestMethod]
	public void Room_temperature_falls_back_to_climate_and_flags_are_collected()
	{
		Room room = new("r", "Den",
		[
			new("climate.c", EntityRole.Climate),
			new("binary_sensor.m", EntityRole.Presence),
			new("media_player.tv", EntityRole.Media),
			new("binary_sensor.smoke", EntityRole.Alert),
			new("lock.door", EntityRole.Opening),
		]);
		Dictionary<string, EntityState> states = new()
		{
			["climate.c"] = State("climate.c", "heat", new { current_temperature = 19.5, hvac_action = "heating" }),
			["binary_sensor.m"] = State("binary_sensor.m", "on"),
			["media_player.tv"] = State("media_player.tv", "playing", new { media_title = "News" }),
			["binary_sensor.smoke"] = State("binary_sensor.smoke", "on"),
			["lock.door"] = State("lock.door", "unlocked", new { friendly_name = "Back door" }),
		};

		var snapshot = SnapshotBuilder.Build(room, states.GetValueOrDefault);

		Assert.AreEqual(19.5, snapshot.Temperature);
		Assert.AreEqual("heating", snapshot.HvacAction);
		Assert.IsTrue(snapshot.Motion);
		Assert.IsTrue(snapshot.Playing);
		Assert.AreEqual("News", snapshot.MediaTitle);
		Assert.AreEqual(1, snapshot.AlertCount);
		Assert.AreEqual("Back door", snapshot.FirstOpenName);
		StringAssert.StartsWith(snapshot.Describe("Den"), "Den, no lights on, 19.5°, 1 open, motion, playing, 1 alert");
	}

	[TestMethod]
	public async Task Hundred_updates_to_one_light_make_one_snapshot_change()
	{
		var mock = CreateMock();
		var (ha, model) = await BuildAsync(mock);
		await using var cleanup = ha;
		RoomTracker tracker = new(model, ha.GetState);
		var relevant = 0;
		ha.StateChanged += (_, e) => relevant += tracker.MarkDirty(e.EntityId) ? 1 : 0;

		for (var i = 1; i <= 100; i++)
		{
			mock.SetState("light.kitchen", "on", new() { ["brightness"] = i, ["rgb_color"] = new JsonArray(255, 0, 0) });
		}

		Assert.AreEqual(100, relevant);
		var changed = tracker.Flush();
		Assert.AreEqual("kitchen", changed.Single().RoomId);
		Assert.IsEmpty(tracker.Flush());

		mock.SetState("weather.home", "rainy");
		mock.SetState("sensor.kitchen_battery", "10");
		Assert.IsFalse(tracker.HasDirtyRooms);
		Assert.IsEmpty(tracker.Flush());
	}

	[TestMethod]
	public async Task A_change_that_renders_the_same_produces_nothing()
	{
		var mock = CreateMock();
		var (ha, model) = await BuildAsync(mock);
		await using var cleanup = ha;
		RoomTracker tracker = new(model, ha.GetState);
		ha.StateChanged += (_, e) => tracker.MarkDirty(e.EntityId);

		// friendly_name is not part of the snapshot
		mock.SetState("light.kitchen", "on", new() { ["friendly_name"] = "Renamed", ["brightness"] = 255, ["rgb_color"] = new JsonArray(255, 0, 0) });

		Assert.IsTrue(tracker.HasDirtyRooms);
		Assert.IsEmpty(tracker.Flush());
	}

	[TestMethod]
	public void Summary_reads_naturally()
	{
		Room kitchen = new("k", "Kitchen", []);
		Room living = new("l", "Living Room", []);
		var lit = RoomSnapshot.Empty("k") with { LightsOn = 3, OpenCount = 1, FirstOpenName = "Kitchen window" };
		var playing = RoomSnapshot.Empty("l") with { LightsOn = 1, Playing = true };

		Assert.AreEqual("4 lights on in 2 rooms · Kitchen window open · Living Room playing", SummaryBuilder.Build([(kitchen, lit), (living, playing)]));
		Assert.AreEqual("1 light on in Living Room · Living Room playing", SummaryBuilder.Build([(kitchen, RoomSnapshot.Empty("k")), (living, playing)]));
		Assert.AreEqual("0 lights on", SummaryBuilder.Build([(kitchen, RoomSnapshot.Empty("k"))]));
	}
}
