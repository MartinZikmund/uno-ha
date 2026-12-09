using System.ComponentModel;
using Afterglow.Controls;
using Afterglow.ViewModels;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;

namespace Afterglow;

public sealed partial class MainPage : Page
{
	private const double WideTileHeight = 150;
	private const double CompactTileHeight = 96;
	private const double DrawerWidth = 380;

	private bool _compact;
	private Storyboard? _detailAnimation;

	public MainPage()
	{
		InitializeComponent();
		RoomsScroller.SizeChanged += (_, _) => UpdateGridLayout();
		Loaded += (_, _) => UpdateGridLayout();
	}

	public MainViewModel ViewModel { get; private set; } = null!;

	protected override async void OnNavigatedTo(NavigationEventArgs e)
	{
		ViewModel = (MainViewModel)e.Parameter;
		Bindings.Update();
		ViewModel.PropertyChanged += OnViewModelPropertyChanged;
		ViewModel.Timeline.PropertyChanged += OnTimelinePropertyChanged;
		ViewModel.Rooms.CollectionChanged += (_, _) => UpdateGridLayout();
		ApplyLayout(LayoutStates.CurrentState == Narrow);
		await ViewModel.InitializeAsync();
		UpdateGridLayout();
	}

	private void OnLayoutStateChanged(object sender, VisualStateChangedEventArgs e) => ApplyLayout(e.NewState == Narrow);

	private void ApplyLayout(bool compact)
	{
		_compact = compact;
		Ribbon.IsCompact = compact;
		foreach (var tile in Tiles())
		{
			tile.IsCompact = compact;
		}

		DetailHost.ShowBack = compact;
		if (ViewModel is { IsSingleRoom: true })
		{
			DetailHost.CanClose = false;
		}

		UpdateGridLayout();
		ShowDetail(ViewModel?.Detail is not null, animate: false);
	}

	private void UpdateGridLayout()
	{
		var width = RoomsScroller.ActualWidth > 0 ? RoomsScroller.ActualWidth : Body.ActualWidth;
		if (width <= 0 || ViewModel is null)
		{
			return;
		}

		var spacing = _compact ? 8 : 12;
		RoomsLayout.MinColumnSpacing = spacing;
		RoomsLayout.MinRowSpacing = spacing;

		int? columns = ViewModel.Config.Columns ?? (_compact ? 2 : null);
		RoomsLayout.MinItemHeight = _compact ? CompactTileHeight : WideTileHeight;
		if (!_compact && ViewModel.Rooms.Count > 0 && RoomsScroller.ActualHeight > 0)
		{
			// Few rooms: let the tiles grow into the spare height instead of leaving a gap.
			var perRow = columns ?? Math.Clamp((int)((width + spacing) / (220 + spacing)), 1, 5);
			var rows = (int)Math.Ceiling(ViewModel.Rooms.Count / (double)perRow);
			var fit = (RoomsScroller.ActualHeight - spacing * (rows - 1)) / rows;
			RoomsLayout.MinItemHeight = Math.Clamp(Math.Floor(fit), WideTileHeight, 200);
		}

		if (columns is { } count)
		{
			RoomsLayout.MaximumRowsOrColumns = count;
			// Leave room for a scrollbar; ItemsStretch fills the rest.
			RoomsLayout.MinItemWidth = Math.Max(60, Math.Floor((width - 24 - spacing * (count - 1)) / count));
		}
		else
		{
			RoomsLayout.MaximumRowsOrColumns = 5;
			RoomsLayout.MinItemWidth = 220;
		}
	}

	private void OnRoomPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
	{
		if (args.Element is Button { Content: RoomTile tile })
		{
			tile.IsCompact = _compact;
		}
	}

	private void OnRoomClick(object sender, RoutedEventArgs e)
	{
		if (sender is FrameworkElement { DataContext: RoomViewModel room })
		{
			ViewModel.OpenRoomCommand.Execute(room);
		}
	}

	private void OnDetailCloseRequested(object? sender, EventArgs e) => ViewModel.CloseDetailCommand.Execute(null);

	private void OnScrimTapped(object sender, TappedRoutedEventArgs e) => ViewModel.CloseDetailCommand.Execute(null);

	private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(MainViewModel.Detail))
		{
			ShowDetail(ViewModel.Detail is not null, animate: true);
		}
	}

	private void OnTimelinePropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(TimelineViewModel.IsRewinding) || e.PropertyName == nameof(TimelineViewModel.Playhead))
		{
			var rewinding = ViewModel.Timeline.IsRewinding;
			InsightsScroller.Opacity = rewinding ? 0.35 : 1;
			InsightsScroller.IsHitTestVisible = !rewinding;
			ModeDot.Fill = (Brush)Application.Current.Resources[rewinding ? "AfterglowRewindBrush" : "AfterglowLiveBrush"];
		}
	}

	/// <summary>
	/// Wide: a drawer slides in from the right over a scrim. Compact or single room: the detail
	/// replaces the grid.
	/// </summary>
	private void ShowDetail(bool open, bool animate)
	{
		var replaces = _compact || ViewModel?.IsSingleRoom == true;
		DetailHost.Width = replaces ? double.NaN : DrawerWidth;
		DetailHost.HorizontalAlignment = replaces ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
		DetailHost.Margin = replaces ? new Thickness(0) : new Thickness(16, 0, 0, 0);
		Scrim.IsHitTestVisible = open && !replaces;

		_detailAnimation?.Stop();
		DetailHost.RenderTransform = DetailSlide;
		if (open)
		{
			DetailHost.Visibility = Visibility.Visible;
		}

		RoomsScroller.Visibility = open && replaces ? Visibility.Collapsed : Visibility.Visible;
		var offset = replaces ? 24 : DrawerWidth + 24;
		if (!animate)
		{
			DetailSlide.X = open ? 0 : offset;
			DetailHost.RenderTransform = open ? null : DetailSlide;
			DetailHost.Opacity = open ? 1 : 0;
			Scrim.Opacity = open && !replaces ? 1 : 0;
			DetailHost.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
			return;
		}

		Storyboard story = new();
		var duration = TimeSpan.FromMilliseconds(open ? 300 : 200);
		EasingFunctionBase ease = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn };
		story.Children.Add(Animate(DetailSlide, "X", open ? offset : 0, open ? 0 : offset, duration, ease));
		story.Children.Add(Animate(DetailHost, "Opacity", open ? 0 : 1, open ? 1 : 0, duration, ease));
		if (!replaces)
		{
			story.Children.Add(Animate(Scrim, "Opacity", open ? 0 : 1, open ? 1 : 0, duration, ease));
		}

		story.Completed += (_, _) =>
		{
			// Drop the transform once settled: Uno's semantic (a11y) DOM can keep the drawer at its
			// start offset after a theme change, so clicks on it would miss.
			story.Stop();
			DetailSlide.X = open ? 0 : offset;
			DetailHost.RenderTransform = open ? null : DetailSlide;
			DetailHost.Opacity = open ? 1 : 0;
			Scrim.Opacity = open && !replaces ? 1 : 0;
			if (ViewModel?.Detail is null)
			{
				DetailHost.Visibility = Visibility.Collapsed;
			}
		};

		_detailAnimation = story;
		story.Begin();
	}

	private static DoubleAnimation Animate(DependencyObject target, string property, double from, double to, TimeSpan duration, EasingFunctionBase ease)
	{
		DoubleAnimation animation = new() { From = from, To = to, Duration = duration, EasingFunction = ease };
		Storyboard.SetTarget(animation, target);
		Storyboard.SetTargetProperty(animation, property);
		return animation;
	}

	private IEnumerable<RoomTile> Tiles()
	{
		for (var i = 0; i < ViewModel?.Rooms.Count; i++)
		{
			if (RoomsRepeater.TryGetElement(i) is Button { Content: RoomTile tile })
			{
				yield return tile;
			}
		}
	}
}
