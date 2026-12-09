using System.Text.Json;
using System.Text.Json.Nodes;
using MZikmund.HomeAssistant.Uno.Transport;

namespace MZikmund.HomeAssistant.Uno.Tests;

[TestClass]
public sealed class MockHassTransportTests
{
	[TestMethod]
	public async Task Registries_answer_once_an_area_exists()
	{
		MockHassTransport mock = new();
		mock.SetState("light.a", "on");
		mock.SetState("light.b", "off");
		Assert.AreEqual(JsonValueKind.Null, (await Send(mock, "config/area_registry/list")).ValueKind, "no areas, no registry");

		mock.AddArea("den", "Den");
		mock.SetArea("light.a", "den");

		var areas = await Send(mock, "config/area_registry/list");
		Assert.AreEqual("Den", areas[0].GetProperty("name").GetString());
		Assert.AreEqual(0, (await Send(mock, "config/device_registry/list")).GetArrayLength());
		var entities = (await Send(mock, "config/entity_registry/list")).EnumerateArray().ToDictionary(e => e.GetProperty("entity_id").GetString()!);
		Assert.AreEqual("den", entities["light.a"].GetProperty("area_id").GetString());
		Assert.AreEqual(JsonValueKind.Null, entities["light.b"].GetProperty("area_id").ValueKind);
	}

	[TestMethod]
	public async Task History_includes_the_state_at_the_start_and_later_changes()
	{
		MockHassTransport mock = new();
		var t0 = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
		mock.AddHistory("light.a", t0, "off");
		mock.AddHistory("light.a", t0.AddHours(2), "on", new() { ["brightness"] = 100 });
		mock.AddHistory("light.a", t0.AddHours(3), "off");
		mock.AddHistory("light.a", t0.AddHours(9), "on");

		var result = await mock.SendCommandAsync(new JsonObject
		{
			["type"] = "history/history_during_period",
			["start_time"] = t0.AddHours(1).ToString("O"),
			["end_time"] = t0.AddHours(4).ToString("O"),
			["entity_ids"] = new JsonArray("light.a", "light.none"),
		});

		var samples = result.GetProperty("light.a").EnumerateArray().ToList();
		CollectionAssert.AreEqual(new[] { "off", "on", "off" }, samples.Select(s => s.GetProperty("s").GetString()).ToArray());
		Assert.AreEqual(t0.AddHours(1).ToUnixTimeSeconds(), samples[0].GetProperty("lu").GetDouble(), 0.001);
		Assert.AreEqual(100, samples[1].GetProperty("a").GetProperty("brightness").GetInt32());
		Assert.IsFalse(result.TryGetProperty("light.none", out _));
	}

	[TestMethod]
	public async Task History_respects_no_attributes_and_records_live_changes()
	{
		MockHassTransport mock = new();
		mock.SetState("light.a", "on", new() { ["brightness"] = 50 });
		mock.SetState("light.a", "off");

		var result = await mock.SendCommandAsync(new JsonObject
		{
			["type"] = "history/history_during_period",
			["start_time"] = DateTimeOffset.UtcNow.AddMinutes(-5).ToString("O"),
			["end_time"] = DateTimeOffset.UtcNow.AddMinutes(1).ToString("O"),
			["entity_ids"] = new JsonArray("light.a"),
			["no_attributes"] = true,
		});

		var samples = result.GetProperty("light.a").EnumerateArray().ToList();
		CollectionAssert.AreEqual(new[] { "on", "off" }, samples.Select(s => s.GetProperty("s").GetString()).ToArray());
		Assert.IsTrue(samples.All(s => !s.TryGetProperty("a", out _)));
	}

	[TestMethod]
	public async Task Demo_house_has_rooms_and_a_day_of_history()
	{
		var mock = MockHassTransport.CreateDemo();

		Assert.IsGreaterThanOrEqualTo(3, (await Send(mock, "config/area_registry/list")).GetArrayLength());
		var history = await mock.SendCommandAsync(new JsonObject
		{
			["type"] = "history/history_during_period",
			["start_time"] = DateTimeOffset.UtcNow.AddHours(-24).ToString("O"),
			["end_time"] = DateTimeOffset.UtcNow.AddMinutes(1).ToString("O"),
			["entity_ids"] = new JsonArray("light.kitchen"),
		});
		Assert.IsGreaterThan(4, history.GetProperty("light.kitchen").GetArrayLength());
	}

	private static Task<JsonElement> Send(MockHassTransport mock, string type) => mock.SendCommandAsync(new JsonObject { ["type"] = type });
}
