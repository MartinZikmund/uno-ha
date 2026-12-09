namespace Afterglow.ViewModels;

/// <summary>
/// The open room. Exists only while a room is open; shows live or rewound states.
/// </summary>
public partial class RoomDetailViewModel : ObservableObject
{
	private readonly RoomActions _actions;
	private readonly Dictionary<string, EntityItemViewModel> _items = new(StringComparer.Ordinal);

	public RoomDetailViewModel(Room room, RoomActions actions)
	{
		Room = room;
		_actions = actions;
		foreach (var member in room.Members)
		{
			EntityItemViewModel item = member.Role switch
			{
				EntityRole.Light => Add(Lights, new LightItemViewModel(member.EntityId, actions)),
				EntityRole.Opening => Add(Openings, new CoverItemViewModel(member.EntityId, actions)),
				EntityRole.Climate => Add(Climates, new ClimateItemViewModel(member.EntityId, actions)),
				EntityRole.Media => Add(Media, new MediaItemViewModel(member.EntityId, actions)),
				EntityRole.Switch => Add(Switches, new SwitchItemViewModel(member.EntityId, actions)),
				_ => Add(Sensors, new SensorItemViewModel(member.EntityId, member.Role, actions)),
			};
			_items[member.EntityId] = item;
		}
	}

	public Room Room { get; }

	public string Name => Room.Name;

	public ObservableCollection<LightItemViewModel> Lights { get; } = new();

	public ObservableCollection<CoverItemViewModel> Openings { get; } = new();

	public ObservableCollection<ClimateItemViewModel> Climates { get; } = new();

	public ObservableCollection<MediaItemViewModel> Media { get; } = new();

	public ObservableCollection<SwitchItemViewModel> Switches { get; } = new();

	public ObservableCollection<SensorItemViewModel> Sensors { get; } = new();

	public bool HasLights => Lights.Count > 0;

	public bool HasOpenings => Openings.Count > 0;

	public bool HasClimates => Climates.Count > 0;

	public bool HasMedia => Media.Count > 0;

	public bool HasSwitches => Switches.Count > 0;

	public bool HasSensors => Sensors.Count > 0;

	[ObservableProperty]
	public partial string Summary { get; set; } = "–";

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(RoomOffLabel), nameof(CanTurnOff))]
	public partial int LightsOn { get; set; }

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(CanTurnOff))]
	public partial bool IsInteractive { get; set; }

	public bool IsReadOnly => _actions.IsReadOnly;

	public string RoomOffLabel => LightsOn switch
	{
		0 => $"No lights on in {Name}",
		1 => $"Turn off 1 light in {Name}",
		_ => $"Turn off {LightsOn} lights in {Name}",
	};

	public bool CanTurnOff => IsInteractive && LightsOn > 0;

	/// <summary>Applies one moment (live or past) to every row.</summary>
	public void Refresh(Func<string, EntityState?> lookup, RoomSnapshot snapshot, bool interactive)
	{
		IsInteractive = interactive && !_actions.IsReadOnly;
		foreach (var item in _items.Values)
		{
			item.Update(lookup(item.EntityId), IsInteractive);
		}

		ApplySnapshot(snapshot);
	}

	public void ApplySnapshot(RoomSnapshot snapshot)
	{
		LightsOn = snapshot.LightsOn;
		Summary = SummaryLine(snapshot);
	}

	public bool Contains(string entityId) => _items.ContainsKey(entityId);

	public void UpdateEntity(string entityId, EntityState? state)
	{
		if (_items.TryGetValue(entityId, out var item))
		{
			item.Update(state, IsInteractive);
		}
	}

	public void SetHistory(HistoryStore store, DateTimeOffset start, DateTimeOffset end)
	{
		foreach (var sensor in Sensors.Where(s => s.IsNumeric))
		{
			sensor.SetHistory(store.Samples(sensor.EntityId), start, end);
		}
	}

	[RelayCommand]
	private Task TurnOffLightsAsync() => CanTurnOff ? _actions.TurnOffRoomLightsAsync(Room) : Task.CompletedTask;

	private static string SummaryLine(RoomSnapshot snapshot)
	{
		List<string> parts = new() { char.ToUpperInvariant(snapshot.LightsText[0]) + snapshot.LightsText[1..] };
		if (snapshot.TemperatureText is { } temperature)
		{
			parts.Add(temperature);
		}

		if (snapshot.Humidity is { } humidity)
		{
			parts.Add($"{humidity:0}% humidity");
		}

		if (snapshot.OpenCount > 0)
		{
			parts.Add(snapshot.OpenCount == 1 && snapshot.FirstOpenName is { } name ? $"{name} open" : $"{snapshot.OpenCount} open");
		}

		if (snapshot.Motion)
		{
			parts.Add("Motion");
		}

		return string.Join(" · ", parts);
	}

	private static T Add<T>(ObservableCollection<T> list, T item)
	{
		list.Add(item);
		return item;
	}
}
