using MZikmund.HomeAssistant.Uno.Transport;

namespace MZikmund.HomeAssistant.Uno.Tests;

[TestClass]
public sealed class VisibilityTests
{
	[TestMethod]
	public async Task Hidden_app_drops_its_entity_subscription_and_raises_nothing()
	{
		var mock = MockHassTransport.CreateDemo();
		await using HomeAssistantClient ha = new(mock);
		await ha.StartAsync();
		List<StateChangedEventArgs> changes = new();
		ha.StateChanged += (_, e) => changes.Add(e);
		Assert.AreEqual(1, mock.ActiveSubscriptionCount);

		mock.SetVisible(false);
		mock.SetState("light.kitchen", "on");

		Assert.IsFalse(ha.IsVisible);
		Assert.AreEqual(0, mock.ActiveSubscriptionCount);
		Assert.IsEmpty(changes);
		Assert.AreEqual("off", ha.GetState("light.kitchen")!.State);
	}

	[TestMethod]
	public async Task Shown_again_resyncs_and_raises_only_real_differences()
	{
		var mock = MockHassTransport.CreateDemo();
		await using HomeAssistantClient ha = new(mock);
		await ha.StartAsync();
		List<StateChangedEventArgs> changes = new();
		List<bool> visibility = new();
		ha.StateChanged += (_, e) => changes.Add(e);
		ha.VisibilityChanged += (_, v) => visibility.Add(v);

		mock.SetVisible(false);
		mock.SetState("light.kitchen", "on");
		mock.RemoveEntity("switch.coffee_maker");
		mock.SetState("sensor.new_one", "1");
		mock.SetVisible(true);
		await WaitFor(() => mock.ActiveSubscriptionCount == 1);

		Assert.AreEqual("on", ha.GetState("light.kitchen")!.State);
		Assert.IsNull(ha.GetState("switch.coffee_maker"));
		Assert.IsNotNull(ha.GetState("sensor.new_one"));
		CollectionAssert.AreEquivalent(
			new[] { "light.kitchen", "switch.coffee_maker", "sensor.new_one" },
			changes.Select(c => c.EntityId).ToArray());
		Assert.IsNull(changes.Single(c => c.EntityId == "switch.coffee_maker").NewState);
		CollectionAssert.AreEqual(new[] { false, true }, visibility);
	}

	[TestMethod]
	public async Task Pausing_can_be_turned_off()
	{
		var mock = MockHassTransport.CreateDemo();
		await using HomeAssistantClient ha = new(mock, pauseWhenHidden: false);
		await ha.StartAsync();

		mock.SetVisible(false);
		mock.SetState("light.kitchen", "on");

		Assert.AreEqual(1, mock.ActiveSubscriptionCount);
		Assert.AreEqual("on", ha.GetState("light.kitchen")!.State);
	}

	private static async Task WaitFor(Func<bool> condition)
	{
		for (var i = 0; i < 50 && !condition(); i++)
		{
			await Task.Delay(20);
		}

		Assert.IsTrue(condition());
	}
}
