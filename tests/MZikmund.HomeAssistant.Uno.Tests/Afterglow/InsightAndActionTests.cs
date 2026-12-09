using System.Text.Json;
using System.Text.Json.Nodes;
using Afterglow.Core;
using static MZikmund.HomeAssistant.Uno.Tests.Afterglow.TestHouse;

namespace MZikmund.HomeAssistant.Uno.Tests.Afterglow;

[TestClass]
public sealed class InsightAndActionTests
{
	private static readonly DateTimeOffset Now = new(2026, 12, 1, 22, 0, 0, TimeSpan.Zero);

	private static readonly HomeModel Model = BuildModel();

	private static HomeModel BuildModel()
	{
		Dictionary<string, EntityState> states = new()
		{
			["light.den"] = State("light.den", "off"),
			["binary_sensor.den_motion"] = State("binary_sensor.den_motion", "on", new { device_class = "motion" }),
			["binary_sensor.den_window"] = State("binary_sensor.den_window", "off", new { device_class = "window" }),
			["climate.den"] = State("climate.den", "heat"),
			["binary_sensor.den_leak"] = State("binary_sensor.den_leak", "off", new { device_class = "moisture" }),
		};
		return HomeModel.Build(null, states, AppConfig.Default);
	}

	private static IReadOnlyList<Insight> Evaluate(params EntityState[] states)
	{
		Dictionary<string, EntityState> map = states.ToDictionary(s => s.EntityId);
		return InsightEngine.Evaluate(Model, map.GetValueOrDefault, Now);
	}

	private static EntityState[] Quiet() =>
	[
		State("light.den", "off"),
		State("binary_sensor.den_motion", "on"),
		State("binary_sensor.den_window", "off", new { friendly_name = "Den window" }),
		State("climate.den", "heat", new { hvac_action = "idle" }),
		State("binary_sensor.den_leak", "off", new { friendly_name = "Den leak" }),
	];

	private static EntityState[] With(params EntityState[] overrides) =>
		Quiet().Select(s => overrides.FirstOrDefault(o => o.EntityId == s.EntityId) ?? s).ToArray();

	[TestMethod]
	public void Quiet_house_has_no_insights() => Assert.IsEmpty(Evaluate(Quiet()));

	[TestMethod]
	public void Open_window_while_heating_fires_and_clears()
	{
		var heating = State("climate.den", "heat", new { hvac_action = "heating" });
		var open = State("binary_sensor.den_window", "on", new { friendly_name = "Den window" });

		var insight = Evaluate(With(heating, open)).Single();
		Assert.AreEqual(InsightKind.OpenWhileConditioning, insight.Kind);
		Assert.AreEqual("Den window open while heating", insight.Text);
		Assert.IsFalse(insight.CanTurnOff);

		Assert.IsEmpty(Evaluate(With(heating)), "window closed");
		Assert.IsEmpty(Evaluate(With(open)), "not heating");
	}

	[TestMethod]
	public void Light_on_for_long_fires_and_clears()
	{
		var insight = Evaluate(With(State("light.den", "on", new { friendly_name = "Den lamp" }, Now.AddHours(-5)))).Single();
		Assert.AreEqual(InsightKind.LightLeftOn, insight.Kind);
		Assert.AreEqual("light.den", insight.EntityId);
		Assert.AreEqual("Den lamp on for 5 h", insight.Text);
		Assert.IsTrue(insight.CanTurnOff);

		Assert.IsEmpty(Evaluate(With(State("light.den", "on", null, Now.AddHours(-1)))), "motion, only an hour");
	}

	[TestMethod]
	public void Light_on_in_an_empty_room_fires_after_half_an_hour()
	{
		var clear = State("binary_sensor.den_motion", "off");

		Assert.AreEqual(InsightKind.LightLeftOn, Evaluate(With(clear, State("light.den", "on", null, Now.AddMinutes(-31)))).Single().Kind);
		Assert.IsEmpty(Evaluate(With(clear, State("light.den", "on", null, Now.AddMinutes(-10)))));
	}

	[TestMethod]
	public void Safety_sensor_fires_and_clears()
	{
		var insight = Evaluate(With(State("binary_sensor.den_leak", "on", new { friendly_name = "Den leak" }))).Single();
		Assert.AreEqual(InsightKind.Safety, insight.Kind);
		Assert.AreEqual("Den leak in Home", insight.Text);

		Assert.IsEmpty(Evaluate(With(State("binary_sensor.den_leak", "unavailable"))));
	}

	[TestMethod]
	public async Task Room_off_sends_only_that_rooms_lights_that_are_on()
	{
		var mock = CreateMock();
		mock.SetState("light.kitchen_strip", "on");
		mock.SetState("light.bedroom", "on");
		var (ha, model) = await BuildAsync(mock);
		await using var cleanup = ha;
		RoomActions actions = new(ha, readOnly: false);
		var before = mock.Calls.Count;

		var count = await actions.TurnOffRoomLightsAsync(model.FindRoom("kitchen")!);

		Assert.AreEqual(2, count);
		var call = mock.Calls.Skip(before).Single();
		Assert.AreEqual("light", (string?)call["domain"]);
		Assert.AreEqual("turn_off", (string?)call["service"]);
		var data = (JsonObject)call["service_data"]!;
		CollectionAssert.AreEquivalent(new[] { "light.kitchen", "light.kitchen_strip" }, ((JsonArray)data["entity_id"]!).Select(n => (string)n!).ToArray());
		Assert.HasCount(1, data, "no area_id or other targets");
		Assert.AreEqual("on", ha.GetState("light.bedroom")!.State);

		before = mock.Calls.Count;
		Assert.AreEqual(0, await actions.TurnOffRoomLightsAsync(model.FindRoom("kitchen")!));
		Assert.AreEqual(before, mock.Calls.Count, "nothing on, nothing sent");
	}

	[TestMethod]
	public async Task Read_only_sends_nothing()
	{
		var mock = CreateMock();
		var (ha, model) = await BuildAsync(mock);
		await using var cleanup = ha;
		RoomActions actions = new(ha, readOnly: true);
		var before = mock.Calls.Count;

		await actions.TurnOffRoomLightsAsync(model.FindRoom("kitchen")!);
		await actions.SetLightAsync("light.kitchen", false);
		await actions.SetBrightnessAsync("light.kitchen", 10);
		await actions.TurnOffAsync("light.kitchen");
		await actions.OpenCoverAsync("cover.x");
		await actions.SetTemperatureAsync("climate.bedroom", 21);
		await actions.MediaPlayPauseAsync("media_player.x");
		await actions.SetSwitchAsync("switch.kettle", true);

		Assert.AreEqual(before, mock.Calls.Count);
	}

	[TestMethod]
	public async Task Single_entity_actions_use_the_entity_domain()
	{
		var mock = CreateMock();
		var (ha, _) = await BuildAsync(mock);
		await using var cleanup = ha;
		RoomActions actions = new(ha, readOnly: false);

		await actions.SetSwitchAsync("fan.ceiling", true);
		await actions.SetCoverPositionAsync("cover.blind", 140);

		var calls = mock.Calls.TakeLast(2).ToList();
		Assert.AreEqual("fan", (string?)calls[0]["domain"]);
		Assert.AreEqual("turn_on", (string?)calls[0]["service"]);
		Assert.AreEqual(100, (int?)calls[1]["service_data"]!["position"]);
	}

	[TestMethod]
	public void Config_parses_options_and_survives_bad_values()
	{
		var config = AppConfig.Parse(JsonDocument.Parse("""
			{ "area": " Kitchen ", "areas": ["Kitchen", "Bedroom"], "exclude_areas": "Garage, Attic", "hours": 48,
			  "timeline": false, "readonly": "true", "columns": 3 }
			""").RootElement);
		Assert.AreEqual("Kitchen", config.Area);
		CollectionAssert.AreEqual(new[] { "Kitchen", "Bedroom" }, config.Areas!.ToArray());
		CollectionAssert.AreEqual(new[] { "Garage", "Attic" }, config.ExcludeAreas.ToArray());
		Assert.AreEqual(48, config.Hours);
		Assert.IsFalse(config.ShowTimeline);
		Assert.IsTrue(config.ReadOnly);
		Assert.AreEqual(3, config.Columns);

		var bad = AppConfig.Parse(JsonDocument.Parse("""
			{ "area": 5, "areas": 7, "hours": 500, "timeline": "maybe", "readonly": 1, "columns": 0 }
			""").RootElement);
		Assert.IsNull(bad.Area);
		Assert.IsNull(bad.Areas);
		Assert.AreEqual(24, bad.Hours);
		Assert.IsTrue(bad.ShowTimeline);
		Assert.IsFalse(bad.ReadOnly);
		Assert.IsNull(bad.Columns);

		Assert.AreEqual(AppConfig.Default, AppConfig.Parse(default));
		Assert.AreEqual(12, AppConfig.Parse(JsonDocument.Parse("""{ "hours": "12" }""").RootElement).Hours);
		Assert.AreEqual(24, AppConfig.Parse(JsonDocument.Parse("""{ "hours": 1.5 }""").RootElement).Hours);
	}

	[TestMethod]
	public void Config_area_filters()
	{
		Assert.IsTrue(AppConfig.Default.Includes("kitchen", "Kitchen"));
		Assert.IsFalse(new AppConfig { ExcludeAreas = ["kitchen"] }.Includes("kitchen", "Kitchen"));
		Assert.IsTrue(new AppConfig { Areas = ["KITCHEN"] }.Includes("kitchen", "Kitchen"));
		Assert.IsFalse(new AppConfig { Areas = ["Bedroom"] }.Includes("kitchen", "Kitchen"));
		Assert.IsTrue(new AppConfig { Area = "kitchen", Areas = ["Bedroom"] }.Includes("kitchen", "Kitchen"));
	}
}
