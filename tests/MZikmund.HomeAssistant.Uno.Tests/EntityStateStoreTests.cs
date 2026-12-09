using System.Text.Json;

namespace MZikmund.HomeAssistant.Uno.Tests;

[TestClass]
public sealed class EntityStateStoreTests
{
	private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

	[TestMethod]
	public void Added_entities_are_parsed()
	{
		EntityStateStore store = new();

		var changes = store.Apply(Json("""{"a":{"light.bed":{"s":"on","a":{"friendly_name":"Bed","brightness":120},"c":"x","lc":1700000000.5}}}"""));

		Assert.HasCount(1, changes);
		var state = store.States["light.bed"];
		Assert.AreEqual("on", state.State);
		Assert.AreEqual("Bed", state.FriendlyName);
		Assert.AreEqual(120, state.GetAttribute<int>("brightness"));
		Assert.AreEqual(DateTimeOffset.FromUnixTimeMilliseconds(1700000000500), state.LastChanged);
		Assert.AreEqual(state.LastChanged, state.LastUpdated);
		Assert.AreEqual("light", state.Domain);
	}

	[TestMethod]
	public void Changes_merge_into_previous_state()
	{
		EntityStateStore store = new();
		store.Apply(Json("""{"a":{"light.bed":{"s":"on","a":{"friendly_name":"Bed","brightness":120,"effect":"x"},"c":"x","lc":100}}}"""));

		var changes = store.Apply(Json("""{"c":{"light.bed":{"+":{"a":{"brightness":200},"lu":150},"-":{"a":["effect"]}}}}"""));

		var change = changes.Single();
		Assert.AreEqual(120, change.OldState!.GetAttribute<int>("brightness"));
		var state = store.States["light.bed"];
		Assert.AreEqual("on", state.State);
		Assert.AreEqual(200, state.GetAttribute<int>("brightness"));
		Assert.AreEqual("Bed", state.FriendlyName);
		Assert.IsFalse(state.Attributes.ContainsKey("effect"));
		Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(100), state.LastChanged);
		Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(150), state.LastUpdated);
	}

	[TestMethod]
	public void State_change_updates_last_changed()
	{
		EntityStateStore store = new();
		store.Apply(Json("""{"a":{"light.bed":{"s":"on","a":{},"c":"x","lc":100}}}"""));

		store.Apply(Json("""{"c":{"light.bed":{"+":{"s":"off","lc":200,"c":"y"}}}}"""));

		Assert.AreEqual("off", store.States["light.bed"].State);
		Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(200), store.States["light.bed"].LastChanged);
	}

	[TestMethod]
	public void Removed_entities_report_null_new_state()
	{
		EntityStateStore store = new();
		store.Apply(Json("""{"a":{"light.bed":{"s":"on","a":{},"c":"x","lc":100}}}"""));

		var changes = store.Apply(Json("""{"r":["light.bed","light.unknown"]}"""));

		Assert.HasCount(1, changes);
		Assert.IsNull(changes[0].NewState);
		Assert.IsFalse(store.States.ContainsKey("light.bed"));
	}

	[TestMethod]
	public void Changes_for_unknown_entities_are_ignored()
	{
		EntityStateStore store = new();

		var changes = store.Apply(Json("""{"c":{"light.ghost":{"+":{"s":"on"}}}}"""));

		Assert.IsEmpty(changes);
	}
}
