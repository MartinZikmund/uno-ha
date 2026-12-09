using System.Diagnostics;
using Microsoft.UI.Dispatching;

namespace Afterglow.ViewModels;

/// <summary>
/// The rewind window and its playhead. A null <see cref="Playhead"/> means live.
/// </summary>
public partial class TimelineViewModel : ObservableObject
{
	/// <summary>Replay speed: one hour of history per second.</summary>
	private const double ReplaySpeed = 3600;
	private static readonly TimeSpan ReturnDuration = TimeSpan.FromMilliseconds(450);

	private readonly DispatcherQueueTimer _timer;
	private readonly Stopwatch _clock = new();
	private TimeSpan _lastTick;
	private DateTimeOffset _returnFrom;

	public TimelineViewModel(TimeSpan window, DispatcherQueue dispatcher)
	{
		Window = window;
		_timer = dispatcher.CreateTimer();
		_timer.Interval = TimeSpan.FromMilliseconds(16);
		_timer.Tick += (_, _) => OnTick();
	}

	public TimeSpan Window { get; }

	public HistoryStore Store { get; } = new();

	public DateTimeOffset Now => DateTimeOffset.Now;

	public DateTimeOffset WindowStart => Now - Window;

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(IsRewinding), nameof(ModeText))]
	public partial DateTimeOffset? Playhead { get; set; }

	public bool IsRewinding => Playhead is not null;

	public string ModeText => Playhead is { } time ? $"Rewind · {time.ToLocalTime():ddd HH:mm}" : "Live";

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(PlayGlyph), nameof(PlayLabel))]
	public partial bool IsPlaying { get; set; }

	[ObservableProperty]
	public partial bool IsReturning { get; set; }

	public string PlayGlyph => IsPlaying ? "" : "";

	public string PlayLabel => IsPlaying ? "Pause replay" : "Replay the day";

	[ObservableProperty]
	public partial bool IsHistoryLoaded { get; set; }

	[ObservableProperty]
	public partial IReadOnlyList<TimelineLane> Lanes { get; set; } = [];

	/// <summary>When recorded history begins, if inside the window.</summary>
	[ObservableProperty]
	public partial DateTimeOffset? HistoryStart { get; set; }

	/// <summary>Raised when the ribbon should be asked to load history (first render).</summary>
	public event EventHandler? HistoryRequested;

	public void RequestHistory() => HistoryRequested?.Invoke(this, EventArgs.Empty);

	/// <summary>Pointer scrub: jumps the playhead (stops a replay).</summary>
	public void Scrub(DateTimeOffset time)
	{
		IsPlaying = false;
		IsReturning = false;
		Playhead = Clamp(time);
	}

	[RelayCommand]
	private void PlayPause()
	{
		if (IsPlaying)
		{
			IsPlaying = false;
			StopTimerIfIdle();
			return;
		}

		IsReturning = false;
		if (Playhead is null || Playhead >= Now.AddMinutes(-1))
		{
			Playhead = HistoryStart is { } start && start > WindowStart ? start : WindowStart;
		}

		IsPlaying = true;
		StartTimer();
	}

	[RelayCommand]
	private void GoLive()
	{
		if (Playhead is null)
		{
			return;
		}

		IsPlaying = false;
		IsReturning = true;
		_returnFrom = Playhead.Value;
		_clock.Restart();
		StartTimer();
	}

	private void OnTick()
	{
		var now = _clock.Elapsed;
		var delta = now - _lastTick;
		_lastTick = now;

		if (IsReturning)
		{
			var t = Math.Clamp(now / ReturnDuration, 0, 1);
			var eased = 1 - Math.Pow(1 - t, 3);
			if (t >= 1)
			{
				IsReturning = false;
				Playhead = null;
			}
			else
			{
				Playhead = _returnFrom + (Now - _returnFrom) * eased;
			}
		}
		else if (IsPlaying && Playhead is { } playhead)
		{
			var next = playhead + TimeSpan.FromSeconds(delta.TotalSeconds * ReplaySpeed);
			if (next >= Now)
			{
				GoLive();
			}
			else
			{
				Playhead = next;
			}
		}

		StopTimerIfIdle();
	}

	private void StartTimer()
	{
		if (!_timer.IsRunning)
		{
			_clock.Restart();
			_lastTick = TimeSpan.Zero;
			_timer.Start();
		}
	}

	private void StopTimerIfIdle()
	{
		if (!IsPlaying && !IsReturning)
		{
			_timer.Stop();
		}
	}

	private DateTimeOffset Clamp(DateTimeOffset time)
	{
		var start = WindowStart;
		var now = Now;
		return time < start ? start : time > now ? now : time;
	}
}
