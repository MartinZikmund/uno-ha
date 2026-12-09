using System.ComponentModel;
using Afterglow.ViewModels;

namespace Afterglow.Controls;

/// <summary>
/// A room, lit by its lights. Cross-fades when the room's snapshot changes and ripples once when
/// motion starts.
/// </summary>
public sealed partial class RoomTile : UserControl
{
	public static readonly DependencyProperty RoomProperty =
		DependencyProperty.Register(nameof(Room), typeof(RoomViewModel), typeof(RoomTile), new PropertyMetadata(null, (d, e) => ((RoomTile)d).OnRoomChanged((RoomViewModel?)e.OldValue)));

	public static readonly DependencyProperty IsCompactProperty =
		DependencyProperty.Register(nameof(IsCompact), typeof(bool), typeof(RoomTile), new PropertyMetadata(false, (d, _) => ((RoomTile)d).ApplyCompact()));

	private bool _hadMotion;
	private bool _attached;

	public RoomTile()
	{
		InitializeComponent();
		Loaded += (_, _) => Attach();
		Unloaded += (_, _) => Detach(Room);
		ActualThemeChanged += (_, _) => Glow.IsDark = ActualTheme == ElementTheme.Dark;
		Glow.IsDark = ActualTheme == ElementTheme.Dark;
	}

	public RoomViewModel? Room
	{
		get => (RoomViewModel?)GetValue(RoomProperty);
		set => SetValue(RoomProperty, value);
	}

	public bool IsCompact
	{
		get => (bool)GetValue(IsCompactProperty);
		set => SetValue(IsCompactProperty, value);
	}

	private void OnRoomChanged(RoomViewModel? old)
	{
		Detach(old);
		Attach();
	}

	private void Attach()
	{
		if (Room is not { } room || !IsLoaded)
		{
			Apply(animate: false);
			return;
		}

		if (!_attached)
		{
			room.PropertyChanged += OnRoomPropertyChanged;
			_attached = true;
		}

		Glow.IsDark = ActualTheme == ElementTheme.Dark;
		Apply(animate: false);
	}

	private void Detach(RoomViewModel? room)
	{
		if (room is not null && _attached)
		{
			room.PropertyChanged -= OnRoomPropertyChanged;
		}

		_attached = false;
	}

	private void OnRoomPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(RoomViewModel.Snapshot))
		{
			Apply(animate: true);
		}
	}

	private void Apply(bool animate)
	{
		if (Room is not { } room)
		{
			return;
		}

		var snapshot = room.Snapshot;
		Glow.SetGlow(snapshot.GlowColor, snapshot.Intensity, animate);
		if (animate && snapshot.Motion && !_hadMotion)
		{
			Glow.Ripple();
		}

		_hadMotion = snapshot.Motion;

		NameText.Text = room.Name;
		SubtitleText.Text = room.Subtitle;
		TemperatureText.Text = room.TemperatureText;
		TemperatureText.Opacity = room.HasTemperature ? 1 : 0;
		AlertIcon.Visibility = Show(room.HasAlert);
		LightsChip.Visibility = Show(room.HasLightsOn);
		LightsCount.Text = room.LightsOnText;
		OpenChip.Visibility = Show(room.HasOpen);
		OpenCount.Text = room.OpenText;
		MotionChip.Visibility = Show(room.Motion);
		PlayingChip.Visibility = Show(room.Playing);
	}

	private void ApplyCompact()
	{
		var compact = IsCompact;
		Body.Padding = compact ? new Thickness(12, 9, 10, 8) : new Thickness(16, 14, 14, 12);
		NameText.FontSize = compact ? 13 : 15;
		SubtitleText.Visibility = Show(!compact);
		TemperatureText.FontSize = compact ? 22 : 34;
		TemperatureText.Margin = compact ? new Thickness(0, 0, 0, -2) : new Thickness(0, 0, 0, -4);
		Glow.TileRadius = compact ? 12 : 16;
		Glow.Invalidate();
	}

	private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
}
