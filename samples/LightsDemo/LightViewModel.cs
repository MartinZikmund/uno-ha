namespace LightsDemo;

public partial class LightViewModel : ObservableObject
{
	private readonly IHomeAssistant _ha;
	private bool _updating;

	public LightViewModel(IHomeAssistant ha, EntityState state)
	{
		_ha = ha;
		EntityId = state.EntityId;
		Update(state);
	}

	public string EntityId { get; }

	[ObservableProperty]
	public partial string Name { get; set; } = "";

	[ObservableProperty]
	public partial bool IsOn { get; set; }

	[ObservableProperty]
	public partial double Brightness { get; set; }

	[ObservableProperty]
	public partial bool IsAvailable { get; set; }

	public void Update(EntityState state)
	{
		_updating = true;
		try
		{
			Name = state.FriendlyName ?? state.EntityId;
			IsOn = state.IsOn;
			IsAvailable = !state.IsUnavailable;
			Brightness = state.IsOn ? Math.Round(state.GetAttribute<double>("brightness") / 2.55) : 0;
		}
		finally
		{
			_updating = false;
		}
	}

	partial void OnIsOnChanged(bool value)
	{
		if (!_updating)
		{
			_ = _ha.CallActionAsync("light", value ? "turn_on" : "turn_off", new { entity_id = EntityId });
		}
	}

	partial void OnBrightnessChanged(double value)
	{
		if (!_updating && value > 0)
		{
			_ = _ha.CallActionAsync("light", "turn_on", new { entity_id = EntityId, brightness_pct = (int)value });
		}
	}
}
