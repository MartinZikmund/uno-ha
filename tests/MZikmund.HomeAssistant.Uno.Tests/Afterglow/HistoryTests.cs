using System.Text.Json;
using System.Text.Json.Nodes;
using Afterglow.Core;
using MZikmund.HomeAssistant.Uno.Transport;
using static MZikmund.HomeAssistant.Uno.Tests.Afterglow.TestHouse;

namespace MZikmund.HomeAssistant.Uno.Tests.Afterglow;

[TestClass]
public sealed class HistoryTests
{
	private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

	private static HistorySample Sample(int minutes, string state, object? attributes = null) =>
		new(T0.AddMinutes(minutes), state, JsonSerializer.SerializeToElement(attributes ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()));

	[TestMethod]
	public void At_finds_the_state_in_effect()
	{
		HistoryStore store = new();
		store.Add("light.a", [Sample(10, "on"), Sample(0, "off"), Sample(20, "off")]);

		Assert.IsNull(store.At("light.a", T0.AddMinutes(-1)), "before the first sample");
		Assert.AreEqual("off", store.At("light.a", T0)!.State);
		Assert.AreEqual("on", store.At("light.a", T0.AddMinutes(10))!.State);
		Assert.AreEqual("on", store.At("light.a", T0.AddMinutes(19))!.State);
		Assert.AreEqual("off", store.At("light.a", T0.AddDays(1))!.State, "after the last sample");
		Assert.IsNull(store.At("light.unknown", T0));
	}

	[TestMethod]
	public void Samples_without_attributes_inherit_the_previous_ones()
	{
		HistoryStore store = new();
		store.Add("light.a", [Sample(0, "on", new { brightness = 100 }), Sample(5, "off"), Sample(9, "on", new { brightness = 20 })]);

		Assert.AreEqual(100, store.At("light.a", T0.AddMinutes(6))!.GetAttribute<int>("brightness"));
		Assert.AreEqual(20, store.At("light.a", T0.AddMinutes(9))!.GetAttribute<int>("brightness"));
	}

	[TestMethod]
	public void Live_states_append_and_older_ones_are_ignored()
	{
		HistoryStore store = new();
		store.Add("light.a", [Sample(0, "off")]);
		var version = store.Version;

		store.Append(State("light.a", "on", new { brightness = 50 }, T0.AddMinutes(30)));
		store.Append(State("light.a", "off", null, T0.AddMinutes(10)));

		Assert.HasCount(2, store.Samples("light.a"));
		Assert.AreEqual("on", store.At("light.a", T0.AddHours(1))!.State);
		Assert.AreEqual(T0.AddMinutes(30), store.CoveredUntil);
		Assert.AreEqual(version + 1, store.Version);
	}

	[TestMethod]
	public void Trim_keeps_the_sample_in_effect_at_the_window_start()
	{
		HistoryStore store = new();
		store.Add("light.a", [Sample(0, "on"), Sample(10, "off"), Sample(20, "on"), Sample(30, "off")]);

		store.Trim(T0.AddMinutes(25));

		Assert.HasCount(2, store.Samples("light.a"));
		Assert.AreEqual("on", store.At("light.a", T0.AddMinutes(25))!.State);
		Assert.AreEqual(T0.AddMinutes(20), store.Earliest);
	}

	[TestMethod]
	public void Parses_the_compressed_history_format()
	{
		var json = JsonDocument.Parse("""
			{ "light.a": [ { "s": "off", "a": { "friendly_name": "A" }, "lu": 1796833725.6 }, { "s": "on", "lu": 1796833850.0, "lc": 1796833850.0 } ],
			  "sensor.t": [ { "s": "21.5", "lc": 1796833725.0 } ] }
			""").RootElement;

		var parsed = HistoryStore.ParseCompressed(json).ToDictionary(x => x.EntityId, x => x.Samples);

		Assert.HasCount(2, parsed["light.a"]);
		Assert.AreEqual("A", parsed["light.a"][0].Attributes["friendly_name"].GetString());
		Assert.AreEqual(DateTimeOffset.FromUnixTimeMilliseconds(1796833850000), parsed["light.a"][1].Time);
		Assert.AreEqual("21.5", parsed["sensor.t"].Single().State);
	}

	[TestMethod]
	public void Requests_are_split_by_attributes_and_chunked()
	{
		var ids = Enumerable.Range(0, 150).Select(i => $"light.l{i}").Concat(Enumerable.Range(0, 30).Select(i => $"binary_sensor.b{i}")).ToList();

		var requests = HistoryLoader.BuildRequests(ids, T0, T0.AddHours(24));

		Assert.HasCount(3, requests);
		Assert.IsTrue(requests.All(r => ((JsonArray)r["entity_ids"]!).Count <= HistoryLoader.ChunkSize));
		Assert.AreEqual(150, requests.Where(r => !(bool)r["no_attributes"]!).Sum(r => ((JsonArray)r["entity_ids"]!).Count));
		var others = requests.Single(r => (bool)r["no_attributes"]!);
		Assert.AreEqual(30, ((JsonArray)others["entity_ids"]!).Count);
		Assert.IsTrue((bool)others["minimal_response"]!);
		Assert.AreEqual("history/history_during_period", (string?)others["type"]);
		Assert.AreEqual(T0.ToString("O"), (string?)others["start_time"]);
	}

	[TestMethod]
	public async Task Loads_history_and_then_fetches_only_the_gap()
	{
		List<JsonObject> historyCalls = new();
		var mock = CreateMock(m =>
		{
			if ((string?)m["type"] != "history/history_during_period")
			{
				return null;
			}

			historyCalls.Add(m);
			var ids = ((JsonArray)m["entity_ids"]!).Select(n => (string)n!).ToList();
			var start = DateTimeOffset.Parse((string)m["start_time"]!);
			return new JsonObject(ids.Select(id => KeyValuePair.Create<string, JsonNode?>(id, new JsonArray(new JsonObject { ["s"] = "on", ["lu"] = start.ToUnixTimeMilliseconds() / 1000.0 }))));
		});
		var (ha, model) = await BuildAsync(mock);
		await using var cleanup = ha;
		HistoryStore store = new();
		HistoryLoader loader = new(ha, store);
		var tracked = HistoryLoader.SelectTracked(model);
		var window = TimeSpan.FromHours(24);

		await loader.FetchGapAsync(tracked, T0, window);
		Assert.AreEqual((T0 - window).ToString("O"), (string?)historyCalls[0]["start_time"]);
		Assert.AreEqual(T0, store.CoveredUntil);
		Assert.AreEqual("on", store.At("light.kitchen", T0)!.State);

		historyCalls.Clear();
		var later = T0.AddMinutes(45);
		await loader.FetchGapAsync(tracked, later, window);

		Assert.IsNotEmpty(historyCalls);
		Assert.IsTrue(historyCalls.All(c => (string?)c["start_time"] == T0.ToString("O") && (string?)c["end_time"] == later.ToString("O")));
		Assert.AreEqual(later, store.CoveredUntil);
	}

	[TestMethod]
	public async Task Tracked_entities_put_lights_first_and_one_temperature_per_room()
	{
		var (ha, model) = await BuildAsync(CreateMock());
		await using var cleanup = ha;

		var tracked = HistoryLoader.SelectTracked(model);

		Assert.StartsWith("light.", tracked[0]);
		Assert.AreEqual(tracked.Count, tracked.Distinct().Count());
		Assert.Contains("sensor.kitchen_temperature", tracked);
		Assert.IsLessThanOrEqualTo(HistoryLoader.MaxTrackedEntities, tracked.Count);
	}
}
