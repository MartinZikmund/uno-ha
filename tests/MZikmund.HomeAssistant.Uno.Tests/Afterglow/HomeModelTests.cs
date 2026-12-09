using System.Text.Json.Nodes;
using Afterglow.Core;
using MZikmund.HomeAssistant.Uno.Transport;

namespace MZikmund.HomeAssistant.Uno.Tests.Afterglow;

[TestClass]
public sealed class HomeModelTests
{
	[TestMethod]
	public async Task Entity_area_beats_device_area_and_the_rest_goes_to_Other()
	{
		var (ha, model) = await TestHouse.BuildAsync(TestHouse.CreateMock());
		await using var cleanup = ha;

		CollectionAssert.AreEqual(new[] { "Bedroom", "Kitchen", "Living Room", "Other" }, model.Rooms.Select(r => r.Name).ToArray());
		Assert.IsTrue(model.TryGet("light.bedroom", out var room, out var role));
		Assert.AreEqual("bedroom", room.Id);
		Assert.AreEqual(EntityRole.Light, role);
		Assert.IsTrue(model.TryGet("light.kitchen", out room, out _));
		Assert.AreEqual("kitchen", room.Id);
		Assert.IsTrue(model.TryGet("switch.kettle", out room, out _));
		Assert.AreEqual(HomeModel.OtherId, room.Id);
		Assert.IsTrue(model.TryGet("light.porch", out room, out _));
		Assert.AreEqual(HomeModel.OtherId, room.Id);
	}

	[TestMethod]
	public async Task Hidden_diagnostic_and_unclassified_entities_are_left_out()
	{
		var (ha, model) = await TestHouse.BuildAsync(TestHouse.CreateMock());
		await using var cleanup = ha;

		Assert.IsFalse(model.TryGet("light.hidden", out _, out _));
		Assert.IsFalse(model.TryGet("light.diagnostic", out _, out _));
		Assert.IsFalse(model.TryGet("sensor.kitchen_battery", out _, out _));
		Assert.IsFalse(model.TryGet("weather.home", out _, out _));
		Assert.IsNull(model.FindRoom("attic"), "an area without entities gets no tile");
	}

	[TestMethod]
	public async Task Other_needs_something_controllable()
	{
		var mock = TestHouse.CreateMock();
		mock.RemoveEntity("switch.kettle");
		mock.RemoveEntity("light.porch");
		var (ha, model) = await TestHouse.BuildAsync(mock);
		await using var cleanup = ha;

		// Only the unassigned humidity sensor is left over.
		Assert.IsNull(model.FindRoom(HomeModel.OtherId));
	}

	[TestMethod]
	public async Task Failing_registries_put_everything_into_one_Home_room()
	{
		var mock = TestHouse.CreateMock(m => (string?)m["type"] == "config/device_registry/list" ? throw new HomeAssistantException("unauthorized", "no") : null);
		var (ha, model) = await TestHouse.BuildAsync(mock);
		await using var cleanup = ha;

		Assert.IsTrue(model.IsFallback);
		Assert.AreEqual("Home", model.Rooms.Single().Name);
		Assert.IsTrue(model.TryGet("light.hidden", out _, out _));
		Assert.IsTrue(model.TryGet("switch.kettle", out _, out _));
	}

	[TestMethod]
	public async Task Null_registry_results_fall_back_too()
	{
		// A mock without areas answers registry commands with null.
		MockHassTransport mock = new();
		mock.SetState("light.a", "on");
		var (ha, model) = await TestHouse.BuildAsync(mock);
		await using var cleanup = ha;

		Assert.IsTrue(model.IsFallback);
		Assert.AreEqual(HomeModel.HomeId, model.Rooms.Single().Id);
	}

	[TestMethod]
	public async Task Area_filters_match_names_and_ids_case_insensitively()
	{
		var mock = TestHouse.CreateMock();
		var (ha, model) = await TestHouse.BuildAsync(mock, new AppConfig { Areas = ["KITCHEN", "living_room"] });
		await using var cleanup = ha;
		CollectionAssert.AreEqual(new[] { "Kitchen", "Living Room" }, model.Rooms.Select(r => r.Name).ToArray());

		var registry = await new RegistryService(ha).LoadAsync();
		var excluded = HomeModel.Build(registry, ha.States, new AppConfig { ExcludeAreas = ["bedroom", "other"] });
		CollectionAssert.AreEqual(new[] { "Kitchen", "Living Room" }, excluded.Rooms.Select(x => x.Name).ToArray());

		var single = HomeModel.Build(registry, ha.States, new AppConfig { Area = "kitchen" });
		Assert.AreEqual("Kitchen", single.Rooms.Single().Name);

		var unknown = HomeModel.Build(registry, ha.States, new AppConfig { Area = "Garage" });
		Assert.IsEmpty(unknown.Rooms);
	}

	[TestMethod]
	public async Task Registry_change_reloads_once_after_the_debounce()
	{
		var mock = TestHouse.CreateMock();
		await using var ha = await TestHouse.StartAsync(mock);
		TaskCompletionSource release = new();
		List<TimeSpan> waits = new();
		await using RegistryService registry = new(ha, async (delay, token) =>
		{
			waits.Add(delay);
			await release.Task.WaitAsync(token);
		});
		await registry.LoadAsync();
		await registry.WatchAsync();
		var changed = 0;
		registry.Changed += (_, _) => changed++;
		var loadsBefore = mock.Calls.Count(c => (string?)c["type"] == "config/area_registry/list");

		mock.FireEvent("area_registry_updated");
		mock.FireEvent("entity_registry_updated", new JsonObject { ["action"] = "update" });
		mock.FireEvent("device_registry_updated");
		Assert.AreEqual(0, changed, "nothing happens before the debounce elapses");

		release.SetResult();
		await WaitFor(() => changed > 0);
		await Task.Delay(50);

		Assert.AreEqual(1, changed);
		Assert.IsTrue(waits.All(w => w == RegistryService.Debounce));
		Assert.AreEqual(loadsBefore + 1, mock.Calls.Count(c => (string?)c["type"] == "config/area_registry/list"));
	}

	private static async Task WaitFor(Func<bool> condition)
	{
		for (var i = 0; i < 100 && !condition(); i++)
		{
			await Task.Delay(20);
		}

		Assert.IsTrue(condition());
	}
}
