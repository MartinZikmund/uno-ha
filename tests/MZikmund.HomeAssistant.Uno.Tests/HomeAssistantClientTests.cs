using System.Text.Json;
using System.Text.Json.Nodes;
using MZikmund.HomeAssistant.Uno.Transport;

namespace MZikmund.HomeAssistant.Uno.Tests;

[TestClass]
public sealed class HomeAssistantClientTests
{
	private MockHassTransport _mock = null!;
	private HomeAssistantClient _ha = null!;

	[TestInitialize]
	public async Task Initialize()
	{
		_mock = MockHassTransport.CreateDemo();
		_ha = new HomeAssistantClient(_mock);
		await _ha.StartAsync();
	}

	[TestCleanup]
	public async Task Cleanup() => await _ha.DisposeAsync();

	[TestMethod]
	public void Start_loads_initial_states()
	{
		Assert.AreEqual("on", _ha.GetState("light.living_room")!.State);
		Assert.IsGreaterThanOrEqualTo(5, _ha.States.Count);
		Assert.IsNull(_ha.GetState("light.nope"));
	}

	[TestMethod]
	public async Task CallAction_sends_call_service_with_anonymous_data()
	{
		await _ha.CallActionAsync("light", "turn_on", new { entity_id = "light.kitchen", brightness_pct = 50 });

		var call = _mock.Calls.Single();
		Assert.AreEqual("call_service", (string?)call["type"]);
		Assert.AreEqual("light", (string?)call["domain"]);
		Assert.AreEqual("turn_on", (string?)call["service"]);
		Assert.AreEqual("light.kitchen", (string?)call["service_data"]!["entity_id"]);
		Assert.AreEqual(50, (int?)call["service_data"]!["brightness_pct"]);
		Assert.AreEqual("on", _ha.GetState("light.kitchen")!.State);
		Assert.AreEqual(128, _ha.GetState("light.kitchen")!.GetAttribute<int>("brightness"));
	}

	[TestMethod]
	public async Task State_changes_raise_StateChanged_and_entity_subscriptions()
	{
		List<StateChangedEventArgs> changes = new();
		List<EntityState?> kitchen = new();
		_ha.StateChanged += (_, e) => changes.Add(e);
		using var subscription = _ha.SubscribeEntity("light.kitchen", kitchen.Add);

		await _ha.CallActionAsync("light", "toggle", new { entity_id = new[] { "light.kitchen", "light.living_room" } });

		Assert.HasCount(2, changes);
		Assert.AreEqual("off", changes[0].OldState!.State);
		Assert.AreEqual("on", kitchen.Single()!.State);

		subscription.Dispose();
		_mock.SetState("light.kitchen", "off");
		Assert.HasCount(1, kitchen);
	}

	[TestMethod]
	public void Removed_entity_notifies_with_null()
	{
		EntityState? last = new("x", "", new Dictionary<string, JsonElement>(), default, default);
		using var subscription = _ha.SubscribeEntity("switch.coffee_maker", s => last = s);

		_mock.RemoveEntity("switch.coffee_maker");

		Assert.IsNull(last);
		Assert.IsNull(_ha.GetState("switch.coffee_maker"));
	}

	[TestMethod]
	public async Task TriggerAutomation_calls_automation_trigger()
	{
		await _ha.TriggerAutomationAsync("automation.evening_lights");

		var call = _mock.Calls.Single();
		Assert.AreEqual("automation", (string?)call["domain"]);
		Assert.AreEqual("trigger", (string?)call["service"]);
		Assert.AreEqual("automation.evening_lights", (string?)call["service_data"]!["entity_id"]);
		Assert.IsTrue((bool?)call["service_data"]!["skip_condition"]);
		Assert.IsNotNull(_ha.GetState("automation.evening_lights")!.GetAttribute<string>("last_triggered"));
	}

	[TestMethod]
	public async Task RunScript_passes_variables()
	{
		await _ha.RunScriptAsync("script.movie_time", new Dictionary<string, object?> { ["volume"] = 30, ["room"] = "den" });

		var call = _mock.Calls.Single();
		Assert.AreEqual("script", (string?)call["domain"]);
		Assert.AreEqual("turn_on", (string?)call["service"]);
		Assert.AreEqual(30, (int?)call["service_data"]!["variables"]!["volume"]);
		Assert.AreEqual("den", (string?)call["service_data"]!["variables"]!["room"]);
	}

	[TestMethod]
	public async Task SendMessage_passes_raw_message_and_returns_result()
	{
		_mock.CommandHandler = msg => (string?)msg["type"] == "config/area_registry/list"
			? new JsonArray(new JsonObject { ["area_id"] = "den", ["name"] = "Den" })
			: null;

		var result = await _ha.SendMessageAsync(new { type = "config/area_registry/list" });

		Assert.AreEqual(JsonValueKind.Array, result.ValueKind);
		Assert.AreEqual("Den", result[0].GetProperty("name").GetString());
	}

	[TestMethod]
	public async Task SubscribeEvents_filters_by_type_and_unsubscribes()
	{
		List<HassEvent> received = new();
		var subscription = await _ha.SubscribeEventsAsync("my_event", received.Add);

		_mock.FireEvent("my_event", new JsonObject { ["value"] = 1 });
		_mock.FireEvent("other_event");
		await subscription.DisposeAsync();
		_mock.FireEvent("my_event");

		var single = received.Single();
		Assert.AreEqual("my_event", single.EventType);
		Assert.AreEqual(1, single.Data.GetProperty("value").GetInt32());
		Assert.AreNotEqual(default, single.TimeFired);
	}

	[TestMethod]
	public void Host_changes_are_forwarded()
	{
		HostContext? received = null;
		_ha.HostChanged += (_, host) => received = host;
		var panel = HostContext.Standalone with { Kind = HostKind.Panel };

		_mock.SetHost(panel);

		Assert.AreEqual(HostKind.Panel, received!.Kind);
		Assert.AreEqual(HostKind.Panel, _ha.Host.Kind);
	}

	[TestMethod]
	public async Task Initialize_uses_given_transport_and_sets_current()
	{
		var ha = await HomeAssistant.InitializeAsync(new HomeAssistantOptions { Transport = MockHassTransport.CreateDemo() });

		Assert.AreSame(ha, HomeAssistant.Current);
		Assert.IsNotNull(ha.GetState("light.kitchen"));
	}

	[TestMethod]
	public async Task Initialize_falls_back_to_mock_when_allowed()
	{
		Environment.SetEnvironmentVariable("UNO_HA_URL", null);

		var ha = await HomeAssistant.InitializeAsync(new HomeAssistantOptions { FallBackToMock = true });

		Assert.IsNotNull(ha.GetState("light.living_room"));
	}
}
