using System.Text.Json;
using System.Text.Json.Nodes;
using Afterglow.Core;
using MZikmund.HomeAssistant.Uno.Transport;

namespace MZikmund.HomeAssistant.Uno.Tests.Afterglow;

/// <summary>
/// A small house with registries: kitchen and bedroom (via devices), living room (via entities).
/// </summary>
internal static class TestHouse
{
	public static MockHassTransport CreateMock(Func<JsonObject, JsonNode?>? extra = null)
	{
		MockHassTransport mock = new();
		mock.SetState("light.kitchen", "on", new() { ["friendly_name"] = "Kitchen", ["brightness"] = 255, ["rgb_color"] = new JsonArray(255, 0, 0) });
		mock.SetState("light.kitchen_strip", "off", new() { ["friendly_name"] = "Kitchen strip" });
		mock.SetState("light.bedroom", "off", new() { ["friendly_name"] = "Bedroom" });
		mock.SetState("light.living", "on", new() { ["friendly_name"] = "Living", ["brightness"] = 128, ["color_temp_kelvin"] = 2700 });
		mock.SetState("binary_sensor.kitchen_motion", "off", new() { ["device_class"] = "motion", ["friendly_name"] = "Kitchen motion" });
		mock.SetState("binary_sensor.bedroom_window", "off", new() { ["device_class"] = "window", ["friendly_name"] = "Bedroom window" });
		mock.SetState("climate.bedroom", "heat", new() { ["current_temperature"] = 20.5, ["hvac_action"] = "idle", ["friendly_name"] = "Bedroom heat" });
		mock.SetState("sensor.kitchen_temperature", "22.4", new() { ["device_class"] = "temperature", ["unit_of_measurement"] = "°C" });
		mock.SetState("sensor.kitchen_battery", "80", new() { ["device_class"] = "battery" });
		mock.SetState("binary_sensor.kitchen_smoke", "off", new() { ["device_class"] = "smoke", ["friendly_name"] = "Kitchen smoke" });
		mock.SetState("switch.kettle", "off", new() { ["friendly_name"] = "Kettle" });
		mock.SetState("light.hidden", "on", new() { ["friendly_name"] = "Hidden" });
		mock.SetState("light.diagnostic", "on", new() { ["friendly_name"] = "Diagnostic" });
		mock.SetState("light.porch", "off", new() { ["friendly_name"] = "Porch" });
		mock.SetState("sensor.outside_humidity", "60", new() { ["device_class"] = "humidity" });
		mock.SetState("weather.home", "sunny");

		mock.CommandHandler = message => extra?.Invoke(message) ?? (string?)message["type"] switch
		{
			"config/area_registry/list" => Areas(),
			"config/device_registry/list" => Devices(),
			"config/entity_registry/list" => Entities(),
			_ => null,
		};
		return mock;
	}

	public static async Task<HomeAssistantClient> StartAsync(MockHassTransport mock)
	{
		HomeAssistantClient ha = new(mock);
		await ha.StartAsync();
		return ha;
	}

	public static async Task<(HomeAssistantClient Ha, HomeModel Model)> BuildAsync(MockHassTransport mock, AppConfig? config = null)
	{
		var ha = await StartAsync(mock);
		RegistryService registry = new(ha);
		var snapshot = await registry.LoadAsync();
		return (ha, HomeModel.Build(snapshot, ha.States, config ?? AppConfig.Default));
	}

	public static JsonArray Areas() => new(
		new JsonObject { ["area_id"] = "kitchen", ["name"] = "Kitchen" },
		new JsonObject { ["area_id"] = "bedroom", ["name"] = "Bedroom" },
		new JsonObject { ["area_id"] = "living_room", ["name"] = "Living Room" },
		new JsonObject { ["area_id"] = "attic", ["name"] = "Attic" });

	public static JsonArray Devices() => new(
		new JsonObject { ["id"] = "dev_kitchen", ["area_id"] = "kitchen" },
		new JsonObject { ["id"] = "dev_bedroom", ["area_id"] = "bedroom" },
		new JsonObject { ["id"] = "dev_nowhere", ["area_id"] = null });

	public static JsonArray Entities() => new(
		Entity("light.kitchen", device: "dev_kitchen"),
		Entity("light.kitchen_strip", device: "dev_kitchen"),
		Entity("binary_sensor.kitchen_motion", device: "dev_kitchen"),
		Entity("sensor.kitchen_temperature", device: "dev_kitchen"),
		Entity("sensor.kitchen_battery", device: "dev_kitchen"),
		Entity("binary_sensor.kitchen_smoke", device: "dev_kitchen"),
		// Entity area beats the device area.
		Entity("light.bedroom", area: "bedroom", device: "dev_kitchen"),
		Entity("binary_sensor.bedroom_window", device: "dev_bedroom"),
		Entity("climate.bedroom", device: "dev_bedroom"),
		Entity("light.living", area: "living_room"),
		Entity("light.hidden", area: "living_room", hidden: "user"),
		Entity("light.diagnostic", area: "living_room", category: "diagnostic"),
		Entity("switch.kettle", device: "dev_nowhere"),
		Entity("light.porch"));

	private static JsonObject Entity(string id, string? area = null, string? device = null, string? hidden = null, string? category = null) => new()
	{
		["entity_id"] = id,
		["area_id"] = area,
		["device_id"] = device,
		["disabled_by"] = null,
		["hidden_by"] = hidden,
		["entity_category"] = category,
	};

	public static EntityState State(string entityId, string state, object? attributes = null, DateTimeOffset? changed = null)
	{
		var json = JsonSerializer.SerializeToElement(attributes ?? new { });
		var attrs = json.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
		var time = changed ?? DateTimeOffset.UtcNow;
		return new EntityState(entityId, state, attrs, time, time);
	}
}
