using System.ComponentModel;
using Afterglow.ViewModels;
using Microsoft.UI.Xaml.Input;

namespace Afterglow.Controls;

/// <summary>
/// One lane per room with light bars in the light colors, motion dots, open ticks and the
/// temperature line. Press or drag to move the playhead.
/// </summary>
public sealed partial class TimelineRibbon : UserControl
{
	public static readonly DependencyProperty TimelineProperty =
		DependencyProperty.Register(nameof(Timeline), typeof(TimelineViewModel), typeof(TimelineRibbon), new PropertyMetadata(null, (d, e) => ((TimelineRibbon)d).OnTimelineChanged(e.OldValue as TimelineViewModel)));

	public static readonly DependencyProperty IsCompactProperty =
		DependencyProperty.Register(nameof(IsCompact), typeof(bool), typeof(TimelineRibbon), new PropertyMetadata(false, (d, _) => ((TimelineRibbon)d).ApplyCompact()));

	private bool _scrubbing;
	private bool _requested;

	public TimelineRibbon()
	{
		InitializeComponent();
		Loaded += (_, _) =>
		{
			Attach(Timeline);
			RequestHistory();
		};
		Unloaded += (_, _) => Detach(Timeline);
		ActualThemeChanged += (_, _) => ApplyTheme();
		Surface.SizeChanged += (_, _) => Layout();
		Surface.PointerPressed += OnPointerPressed;
		Surface.PointerMoved += OnPointerMoved;
		Surface.PointerReleased += OnPointerReleased;
		Surface.PointerCanceled += OnPointerReleased;
		Surface.PointerCaptureLost += (_, _) => _scrubbing = false;
		ApplyTheme();
	}

	public TimelineViewModel? Timeline
	{
		get => (TimelineViewModel?)GetValue(TimelineProperty);
		set => SetValue(TimelineProperty, value);
	}

	public bool IsCompact
	{
		get => (bool)GetValue(IsCompactProperty);
		set => SetValue(IsCompactProperty, value);
	}

	private void OnTimelineChanged(TimelineViewModel? old)
	{
		Detach(old);
		if (IsLoaded)
		{
			Attach(Timeline);
			RequestHistory();
		}
	}

	private void Attach(TimelineViewModel? timeline)
	{
		if (timeline is null)
		{
			return;
		}

		timeline.PropertyChanged -= OnTimelinePropertyChanged;
		timeline.PropertyChanged += OnTimelinePropertyChanged;
		UpdateLanes();
		Ribbon.SetPlayhead(timeline.Playhead);
	}

	private void Detach(TimelineViewModel? timeline)
	{
		if (timeline is not null)
		{
			timeline.PropertyChanged -= OnTimelinePropertyChanged;
		}
	}

	private void RequestHistory()
	{
		if (!_requested && Timeline is { } timeline && Visibility == Visibility.Visible)
		{
			_requested = true;
			timeline.RequestHistory();
		}
	}

	private void OnTimelinePropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		switch (e.PropertyName)
		{
			case nameof(TimelineViewModel.Lanes) or nameof(TimelineViewModel.HistoryStart):
				UpdateLanes();
				break;
			case nameof(TimelineViewModel.Playhead):
				Ribbon.SetPlayhead(Timeline?.Playhead);
				break;
		}
	}

	private void UpdateLanes()
	{
		if (Timeline is not { } timeline)
		{
			return;
		}

		var end = DateTimeOffset.Now;
		Ribbon.SetLanes(timeline.Lanes, end - timeline.Window, end, timeline.HistoryStart);
		Layout();
	}

	private void Layout()
	{
		var width = Surface.ActualWidth;
		var height = Surface.ActualHeight;
		if (width <= 0 || Timeline is null)
		{
			return;
		}

		var lanes = Ribbon.Lanes;
		var pitch = RibbonCanvas.PitchFor(height, lanes.Count, IsCompact);

		LaneLabels.Children.Clear();
		HourLabels.Children.Clear();
		if (!IsCompact)
		{
			foreach (var lane in lanes)
			{
				LaneLabels.Children.Add(new TextBlock
				{
					Text = lane.Room.Name,
					Height = pitch,
					FontSize = pitch >= 14 ? 11 : 9,
					LineHeight = pitch,
					TextTrimming = TextTrimming.CharacterEllipsis,
					Padding = new Thickness(0, 0, 0, 5),
					VerticalAlignment = VerticalAlignment.Center,
				});
			}

			var step = width < 420 ? 6 : 3;
			var start = Ribbon.Start;
			var first = new DateTimeOffset(start.Year, start.Month, start.Day, start.Hour, 0, 0, start.Offset).AddHours(1);
			for (var t = first; t < Ribbon.End; t = t.AddHours(1))
			{
				var local = t.ToLocalTime();
				if (local.Hour % step != 0)
				{
					continue;
				}

				var x = Ribbon.XFor(t, width);
				if (x < 12 || x > width - 24)
				{
					continue;
				}

				TextBlock label = new()
				{
					Text = local.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture),
					FontSize = 10,
				};
				Canvas.SetLeft(label, x - 14);
				HourLabels.Children.Add(label);
			}
		}

		if (Ribbon.HistoryStart is { } historyStart && !IsCompact)
		{
			var x = Ribbon.XFor(historyStart, width);
			HistoryStartLabel.Visibility = Visibility.Visible;
			Canvas.SetLeft(HistoryStartLabel, Math.Max(0, Math.Min(x - 112, width - 110)));
			Canvas.SetTop(HistoryStartLabel, Math.Max(0, height - 18));
		}
		else
		{
			HistoryStartLabel.Visibility = Visibility.Collapsed;
		}
	}

	private void ApplyCompact()
	{
		LabelsColumn.Width = IsCompact ? new GridLength(0) : new GridLength(92);
		HoursRow.Height = IsCompact ? new GridLength(0) : new GridLength(18);
		Root.ColumnSpacing = IsCompact ? 0 : 10;
		Ribbon.IsCompact = IsCompact;
		Ribbon.Refresh();
		Layout();
	}

	private void ApplyTheme()
	{
		Ribbon.IsDark = ActualTheme == ElementTheme.Dark;
		Ribbon.Refresh();
		Layout();
	}

	private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
	{
		_scrubbing = Surface.CapturePointer(e.Pointer);
		Scrub(e);
		e.Handled = true;
	}

	private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
	{
		if (_scrubbing)
		{
			Scrub(e);
			e.Handled = true;
		}
	}

	private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
	{
		if (_scrubbing)
		{
			_scrubbing = false;
			Surface.ReleasePointerCapture(e.Pointer);
		}
	}

	private void Scrub(PointerRoutedEventArgs e)
	{
		if (Timeline is { } timeline)
		{
			var x = e.GetCurrentPoint(Surface).Position.X;
			timeline.Scrub(Ribbon.TimeAt(x, Surface.ActualWidth));
		}
	}
}
