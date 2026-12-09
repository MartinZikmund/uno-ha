using System.Text.Json;
using System.Text.Json.Nodes;
using MZikmund.HomeAssistant.Uno.Transport;

namespace MZikmund.HomeAssistant.Uno.Tests;

/// <summary>
/// Runs against the throwaway Docker HA (node dev/scripts/onboard.mjs). Skipped when it is not set up.
/// </summary>
[TestClass]
[TestCategory("e2e")]
public sealed class DockerHomeAssistantTests
{
	private HomeAssistantClient _ha = null!;

	[TestInitialize]
	public async Task Initialize()
	{
		var secrets = FindSecrets();
		if (secrets is null)
		{
			Assert.Inconclusive("dev/.secrets/ha.json not found - run node dev/scripts/onboard.mjs");
		}

		using var document = JsonDocument.Parse(File.ReadAllText(secrets));
		var root = document.RootElement;
		var url = new Uri(root.GetProperty("url").GetString()!);
		var token = root.GetProperty("admin").GetProperty("token").GetString()!;

		_ha = new HomeAssistantClient(new WebSocketHassTransport(url, token));
		await _ha.StartAsync(new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token);
	}

	[TestCleanup]
	public async Task Cleanup()
	{
		if (_ha is not null)
		{
			await _ha.DisposeAsync();
		}
	}

	[TestMethod]
	public void Reads_demo_states()
	{
		Assert.IsNotNull(_ha.GetState("light.bed_light"));
		Assert.IsNotNull(_ha.GetState("light.ceiling_lights")?.FriendlyName);
		Assert.IsGreaterThan(20, _ha.States.Count);
	}

	[TestMethod]
	public async Task Calls_actions_and_receives_live_updates()
	{
		await _ha.CallActionAsync("light", "turn_off", new { entity_id = "light.bed_light" });
		await WaitFor(() => _ha.GetState("light.bed_light")!.State == "off");

		var turnedOn = WaitForChange("light.bed_light", s => s?.State == "on");
		await _ha.CallActionAsync("light", "turn_on", new { entity_id = "light.bed_light", brightness_pct = 50 });

		var state = await turnedOn;
		Assert.AreEqual(128, state!.GetAttribute<int>("brightness"));
	}

	[TestMethod]
	public async Task Triggers_automation()
	{
		var before = _ha.GetState("light.ceiling_lights")!.State;
		var toggled = WaitForChange("light.ceiling_lights", s => s?.State != before);

		await _ha.TriggerAutomationAsync("automation.test_toggle_ceiling_lights");

		await toggled;
		await WaitFor(() => _ha.GetState("automation.test_toggle_ceiling_lights")!.GetAttribute<string>("last_triggered") is not null);
	}

	[TestMethod]
	public async Task Runs_script()
	{
		await _ha.CallActionAsync("light", "turn_off", new { entity_id = "light.bed_light" });
		await WaitFor(() => _ha.GetState("light.bed_light")!.State == "off");
		var blue = WaitForChange("light.bed_light", s => s?.State == "on");

		await _ha.RunScriptAsync("script.test_bed_light_blue");

		var state = await blue;
		var rgb = state!.GetAttribute<JsonElement>("rgb_color");
		Assert.AreEqual(255, rgb[2].GetInt32());
	}

	[TestMethod]
	public async Task Subscribes_to_events_and_sends_raw_messages()
	{
		TaskCompletionSource<HassEvent> received = new();
		await using var subscription = await _ha.SubscribeEventsAsync("uno_ha_test", e => received.TrySetResult(e));

		await _ha.SendMessageAsync(new JsonObject { ["type"] = "fire_event", ["event_type"] = "uno_ha_test", ["event_data"] = new JsonObject { ["n"] = 7 } });

		var e = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
		Assert.AreEqual(7, e.Data.GetProperty("n").GetInt32());

		var areas = await _ha.SendMessageAsync(new { type = "config/area_registry/list" });
		Assert.AreEqual(JsonValueKind.Array, areas.ValueKind);
	}

	[TestMethod]
	public async Task Rejected_commands_throw()
	{
		var ex = await Assert.ThrowsExactlyAsync<HomeAssistantException>(() => _ha.SendMessageAsync(new { type = "no_such_command" }));
		Assert.AreEqual("unknown_command", ex.Code);
	}

	private Task<EntityState?> WaitForChange(string entityId, Func<EntityState?, bool> predicate)
	{
		TaskCompletionSource<EntityState?> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
		IDisposable? subscription = null;
		subscription = _ha.SubscribeEntity(entityId, s =>
		{
			if (predicate(s))
			{
				subscription?.Dispose();
				tcs.TrySetResult(s);
			}
		});
		return tcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
	}

	private static async Task WaitFor(Func<bool> condition)
	{
		for (var i = 0; i < 100 && !condition(); i++)
		{
			await Task.Delay(100);
		}

		Assert.IsTrue(condition());
	}

	private static string? FindSecrets()
	{
		for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
		{
			var candidate = Path.Combine(dir.FullName, "dev", ".secrets", "ha.json");
			if (File.Exists(candidate))
			{
				return candidate;
			}
		}

		return null;
	}
}
