using System.Text.Json;

namespace HouseStatus;

public partial class MainViewModel : ObservableObject
{
	private readonly IHomeAssistant _ha;
	private readonly string _domain;

	public MainViewModel(IHomeAssistant ha)
	{
		_ha = ha;

		// Cards can pick what to show: `type: custom:uno-app-card`, `app: house-status`, `domain: binary_sensor`
		_domain = ha.Host.GetConfigValue("domain") ?? "sensor";
		Title = _domain == "sensor" ? "Sensors" : _domain;

		foreach (var state in ha.States.Values.Where(Matches).OrderBy(s => s.FriendlyName ?? s.EntityId))
		{
			Sensors.Add(new SensorViewModel(state));
		}

		ha.StateChanged += OnStateChanged;
	}

	public string Title { get; }

	public ObservableCollection<SensorViewModel> Sensors { get; } = new();

	public ObservableCollection<string> Events { get; } = new();

	[ObservableProperty]
	public partial string Areas { get; set; } = "Loading areas…";

	public async Task InitializeAsync()
	{
		// Bus events (here: every action call) via subscribe_events.
		await _ha.SubscribeEventsAsync("call_service", e =>
		{
			var domain = e.Data.TryGetProperty("domain", out var d) ? d.GetString() : "?";
			var service = e.Data.TryGetProperty("service", out var s) ? s.GetString() : "?";
			Events.Insert(0, $"{e.TimeFired.ToLocalTime():HH:mm:ss}  {domain}.{service}");
			while (Events.Count > 20)
			{
				Events.RemoveAt(Events.Count - 1);
			}
		});

		// Raw websocket escape hatch.
		var areas = await _ha.SendMessageAsync(new { type = "config/area_registry/list" });
		Areas = string.Join(", ", areas.EnumerateArray().Select(a => a.GetProperty("name").GetString()));
	}

	private bool Matches(EntityState state) => state.Domain == _domain;

	private void OnStateChanged(object? sender, StateChangedEventArgs e)
	{
		var existing = Sensors.FirstOrDefault(s => s.EntityId == e.EntityId);
		if (existing is not null && e.NewState is null)
		{
			Sensors.Remove(existing);
		}
		else if (existing is not null)
		{
			existing.Update(e.NewState!);
		}
		else if (e.NewState is not null && Matches(e.NewState))
		{
			Sensors.Add(new SensorViewModel(e.NewState));
		}
	}
}

public partial class SensorViewModel : ObservableObject
{
	public SensorViewModel(EntityState state)
	{
		EntityId = state.EntityId;
		Update(state);
	}

	public string EntityId { get; }

	[ObservableProperty]
	public partial string Name { get; set; } = "";

	[ObservableProperty]
	public partial string Value { get; set; } = "";

	public void Update(EntityState state)
	{
		Name = state.FriendlyName ?? state.EntityId;
		var unit = state.GetAttribute<string>("unit_of_measurement");
		Value = unit is null ? state.State : $"{state.State} {unit}";
	}
}
