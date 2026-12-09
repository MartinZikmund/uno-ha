namespace Afterglow.ViewModels;

/// <summary>
/// One room tile. Only changes when the room's snapshot does, so only that tile redraws.
/// </summary>
public partial class RoomViewModel : ObservableObject
{
	public RoomViewModel(Room room, RoomSnapshot snapshot)
	{
		Room = room;
		Snapshot = snapshot;
	}

	public Room Room { get; }

	public string Name => Room.Name;

	public string AutomationId => $"Room_{Room.Name}";

	[ObservableProperty]
	[NotifyPropertyChangedFor(
		nameof(Description), nameof(Subtitle), nameof(TemperatureText), nameof(HasTemperature), nameof(LightsOnText), nameof(HasLightsOn),
		nameof(OpenText), nameof(HasOpen), nameof(Motion), nameof(Playing), nameof(HasAlert))]
	public partial RoomSnapshot Snapshot { get; set; }

	public string Description => Snapshot.Describe(Room.Name);

	public string Subtitle => Snapshot.LightsOn switch
	{
		0 when Snapshot.LightsTotal == 0 => Snapshot.Playing && Snapshot.MediaTitle is { } title ? title : "No lights",
		0 => "Lights off",
		_ when Snapshot.LightsOn == Snapshot.LightsTotal => Snapshot.LightsOn == 1 ? "Light on" : $"All {Snapshot.LightsOn} lights on",
		_ => $"{Snapshot.LightsOn} of {Snapshot.LightsTotal} lights on",
	};

	public string TemperatureText => Snapshot.TemperatureText ?? "–";

	public bool HasTemperature => Snapshot.Temperature is not null;

	public string LightsOnText => Snapshot.LightsOn.ToString(System.Globalization.CultureInfo.CurrentCulture);

	public bool HasLightsOn => Snapshot.LightsOn > 0;

	public string OpenText => Snapshot.OpenCount.ToString(System.Globalization.CultureInfo.CurrentCulture);

	public bool HasOpen => Snapshot.OpenCount > 0;

	public bool Motion => Snapshot.Motion;

	public bool Playing => Snapshot.Playing;

	public bool HasAlert => Snapshot.AlertCount > 0;
}
