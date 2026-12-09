using System.Globalization;
using Windows.UI;

namespace Afterglow.ViewModels;

/// <summary>
/// One entity row in the room detail. <see cref="Update"/> applies live or past states without
/// echoing them back to Home Assistant.
/// </summary>
public abstract partial class EntityItemViewModel : ObservableObject
{
	protected EntityItemViewModel(string entityId, RoomActions actions)
	{
		EntityId = entityId;
		Actions = actions;
	}

	public string EntityId { get; }

	protected RoomActions Actions { get; }

	protected bool Updating { get; private set; }

	[ObservableProperty]
	public partial string Name { get; set; } = "–";

	[ObservableProperty]
	public partial string StateText { get; set; } = "–";

	[ObservableProperty]
	public partial bool IsAvailable { get; set; }

	/// <summary>Controls are enabled: live, not read-only, and the entity is available.</summary>
	[ObservableProperty]
	public partial bool IsInteractive { get; set; }

	public void Update(EntityState? state, bool interactive)
	{
		Updating = true;
		try
		{
			Name = state?.FriendlyName ?? EntityId;
			IsAvailable = state is { IsUnavailable: false };
			IsInteractive = interactive && IsAvailable;
			if (state is null || state.IsUnavailable)
			{
				StateText = state is null ? "No history" : "Unavailable";
			}
			else
			{
				Apply(state);
			}
		}
		finally
		{
			Updating = false;
		}
	}

	protected abstract void Apply(EntityState state);

	protected static string Number(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);

	/// <summary>Coalesces slider drags into one call after the user pauses.</summary>
	protected sealed class Debouncer(TimeSpan delay)
	{
		private CancellationTokenSource? _pending;

		public void Run(Func<Task> action)
		{
			_pending?.Cancel();
			CancellationTokenSource pending = new();
			_pending = pending;
			_ = RunAsync(action, pending.Token);
		}

		private async Task RunAsync(Func<Task> action, CancellationToken token)
		{
			try
			{
				await Task.Delay(delay, token);
				await action();
			}
			catch (OperationCanceledException)
			{
			}
			catch (Exception)
			{
				// The next state update shows the real value again.
			}
		}
	}
}

public partial class LightItemViewModel(string entityId, RoomActions actions) : EntityItemViewModel(entityId, actions)
{
	private readonly Debouncer _brightness = new(TimeSpan.FromMilliseconds(250));

	[ObservableProperty]
	public partial bool IsOn { get; set; }

	[ObservableProperty]
	public partial double Brightness { get; set; } = 100;

	[ObservableProperty]
	public partial Color Color { get; set; } = Color.FromArgb(255, 120, 120, 120);

	protected override void Apply(EntityState state)
	{
		IsOn = state.IsOn;
		var level = SnapshotBuilder.LightLevel(state);
		if (state.IsOn)
		{
			Brightness = Math.Max(1, Math.Round(level * 100));
		}

		var rgb = state.IsOn ? SnapshotBuilder.LightColor(state) : new Rgb(110, 110, 118);
		Color = Color.FromArgb(255, rgb.R, rgb.G, rgb.B);
		StateText = state.IsOn ? $"{Math.Round(level * 100)}%" : "Off";
	}

	partial void OnIsOnChanged(bool value)
	{
		if (!Updating)
		{
			_ = Actions.SetLightAsync(EntityId, value);
		}
	}

	partial void OnBrightnessChanged(double value)
	{
		if (!Updating && IsOn)
		{
			_brightness.Run(() => Actions.SetBrightnessAsync(EntityId, (int)Math.Round(value)));
		}
	}
}

public partial class CoverItemViewModel(string entityId, RoomActions actions) : EntityItemViewModel(entityId, actions)
{
	private const int SupportsSetPosition = 4;
	private readonly Debouncer _position = new(TimeSpan.FromMilliseconds(400));

	[ObservableProperty]
	public partial double Position { get; set; }

	[ObservableProperty]
	public partial bool HasPosition { get; set; }

	[ObservableProperty]
	public partial bool IsOpen { get; set; }

	/// <summary>Covers can be moved; locks and binary sensors only show their state.</summary>
	public bool IsCover => EntityId.StartsWith("cover.", StringComparison.Ordinal);

	protected override void Apply(EntityState state)
	{
		IsOpen = EntityClassifier.IsOpen(state);
		var position = state.GetAttribute<double?>("current_position");
		HasPosition = IsCover && position is not null && (state.GetAttribute<int>("supported_features") & SupportsSetPosition) != 0;
		Position = position ?? (IsOpen ? 100 : 0);
		var text = state.State switch
		{
			"on" => "Open",
			"off" => "Closed",
			_ => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(state.State.Replace('_', ' ')),
		};
		StateText = position is { } p && IsOpen ? $"{text} · {p:0}%" : text;
	}

	[RelayCommand]
	private Task OpenAsync() => Actions.OpenCoverAsync(EntityId);

	[RelayCommand]
	private Task CloseAsync() => Actions.CloseCoverAsync(EntityId);

	partial void OnPositionChanged(double value)
	{
		if (!Updating)
		{
			_position.Run(() => Actions.SetCoverPositionAsync(EntityId, (int)Math.Round(value)));
		}
	}
}

public partial class ClimateItemViewModel(string entityId, RoomActions actions) : EntityItemViewModel(entityId, actions)
{
	private readonly Debouncer _target = new(TimeSpan.FromMilliseconds(600));
	private double _step = 0.5;

	[ObservableProperty]
	public partial string CurrentText { get; set; } = "–";

	[ObservableProperty]
	public partial string TargetText { get; set; } = "–";

	[ObservableProperty]
	public partial bool HasTarget { get; set; }

	private double Target { get; set; }

	protected override void Apply(EntityState state)
	{
		CurrentText = state.GetAttribute<double?>("current_temperature") is { } current ? Number(current) + "°" : "–";
		HasTarget = state.GetAttribute<double?>("temperature") is not null;
		Target = state.GetAttribute<double?>("temperature") ?? 0;
		_step = state.GetAttribute<double?>("target_temp_step") ?? 0.5;
		TargetText = HasTarget ? Number(Target) + "°" : "–";
		var action = state.GetAttribute<string>("hvac_action");
		StateText = action is null ? Title(state.State) : $"{Title(action)} · {Title(state.State)}";
	}

	[RelayCommand]
	private void Increase() => Nudge(+1);

	[RelayCommand]
	private void Decrease() => Nudge(-1);

	private void Nudge(int direction)
	{
		if (!IsInteractive || !HasTarget)
		{
			return;
		}

		Target = Math.Round((Target + direction * _step) / _step) * _step;
		TargetText = Number(Target) + "°";
		var target = Target;
		_target.Run(() => Actions.SetTemperatureAsync(EntityId, target));
	}

	private static string Title(string value) => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(value.Replace('_', ' '));
}

public partial class MediaItemViewModel(string entityId, RoomActions actions) : EntityItemViewModel(entityId, actions)
{
	[ObservableProperty]
	public partial bool IsPlaying { get; set; }

	[ObservableProperty]
	public partial string Title { get; set; } = "–";

	public string PlayPauseGlyph => IsPlaying ? "" : "";

	partial void OnIsPlayingChanged(bool value) => OnPropertyChanged(nameof(PlayPauseGlyph));

	protected override void Apply(EntityState state)
	{
		IsPlaying = EntityClassifier.IsPlaying(state);
		var artist = state.GetAttribute<string>("media_artist") ?? state.GetAttribute<string>("media_series_title");
		Title = state.GetAttribute<string>("media_title") is { } title ? (artist is null ? title : $"{title} — {artist}") : "Nothing playing";
		StateText = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(state.State);
	}

	[RelayCommand]
	private Task PlayPauseAsync() => Actions.MediaPlayPauseAsync(EntityId);
}

public partial class SwitchItemViewModel(string entityId, RoomActions actions) : EntityItemViewModel(entityId, actions)
{
	[ObservableProperty]
	public partial bool IsOn { get; set; }

	protected override void Apply(EntityState state)
	{
		IsOn = state.IsOn;
		StateText = state.IsOn ? "On" : "Off";
	}

	partial void OnIsOnChanged(bool value)
	{
		if (!Updating)
		{
			_ = Actions.SetSwitchAsync(EntityId, value);
		}
	}
}

/// <summary>Temperature / humidity with a 24 h sparkline, or a presence / safety state.</summary>
public partial class SensorItemViewModel(string entityId, EntityRole role, RoomActions actions) : EntityItemViewModel(entityId, actions)
{
	public EntityRole Role { get; } = role;

	public bool IsNumeric => Role is EntityRole.Temperature or EntityRole.Humidity;

	[ObservableProperty]
	public partial IReadOnlyList<Windows.Foundation.Point> Points { get; set; } = [];

	[ObservableProperty]
	public partial bool IsActive { get; set; }

	protected override void Apply(EntityState state)
	{
		IsActive = state.IsOn && Role is EntityRole.Presence or EntityRole.Alert;
		StateText = Role switch
		{
			EntityRole.Presence => state.IsOn ? "Motion" : "Clear",
			EntityRole.Alert => state.IsOn ? "Detected" : "OK",
			_ when double.TryParse(state.State, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) =>
				Number(value) + (state.GetAttribute<string>("unit_of_measurement") is { } unit ? (unit.StartsWith('°') ? unit : " " + unit) : ""),
			_ => state.State,
		};
	}

	/// <summary>Points with X as the 0-1 position in the window, Y the value.</summary>
	public void SetHistory(IReadOnlyList<HistorySample> samples, DateTimeOffset start, DateTimeOffset end)
	{
		var span = (end - start).TotalSeconds;
		List<Windows.Foundation.Point> points = new();
		foreach (var sample in samples)
		{
			if (double.TryParse(sample.State, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
			{
				var x = Math.Clamp((sample.Time - start).TotalSeconds / span, 0, 1);
				if (points.Count > 0 && points[^1].X == x)
				{
					points.RemoveAt(points.Count - 1);
				}

				points.Add(new(x, value));
			}
		}

		if (points.Count > 0)
		{
			points.Add(new(1, points[^1].Y));
		}

		Points = points;
	}
}
