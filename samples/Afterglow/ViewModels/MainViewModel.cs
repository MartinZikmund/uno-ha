using System.ComponentModel;
using Microsoft.UI.Dispatching;

namespace Afterglow.ViewModels;

public partial class MainViewModel : ObservableObject
{
	private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(100);
	private static readonly TimeSpan SummaryInterval = TimeSpan.FromSeconds(1);
	private static readonly TimeSpan TimeRulesInterval = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan LanesInterval = TimeSpan.FromSeconds(5);

	private readonly IHomeAssistant _ha;
	private readonly DispatcherQueue _dispatcher;
	private readonly DispatcherQueueTimer _flushTimer;
	private readonly RegistryService _registry;
	private readonly RoomActions _actions;
	private readonly HistoryLoader _history;
	private readonly Dictionary<string, RoomViewModel> _roomsById = new(StringComparer.Ordinal);
	private RoomTracker _tracker = new(HomeModel.Empty, _ => null);
	private HashSet<string> _tracked = new(StringComparer.Ordinal);
	private Task? _historyTask;
	private bool _summaryDirty = true;
	private DateTimeOffset _lastSummary;
	private DateTimeOffset _lastLanes;
	private int _lanesVersion = -1;
	private bool _rewindPending;

	public MainViewModel(IHomeAssistant ha)
	{
		_ha = ha;
		_dispatcher = DispatcherQueue.GetForCurrentThread();
		Config = AppConfig.Parse(ha.Host.Config);
		_actions = new RoomActions(ha, Config.ReadOnly);
		_registry = new RegistryService(ha);
		Timeline = new TimelineViewModel(Config.Window, _dispatcher);
		_history = new HistoryLoader(ha, Timeline.Store);

		_flushTimer = _dispatcher.CreateTimer();
		_flushTimer.Interval = FlushInterval;
		_flushTimer.Tick += (_, _) => OnFlushTick();

		Timeline.PropertyChanged += OnTimelineChanged;
		Timeline.HistoryRequested += (_, _) => EnsureHistory();
		ha.StateChanged += OnStateChanged;
		ha.VisibilityChanged += OnVisibilityChanged;
		_registry.Changed += (_, _) => BuildModel(_registry.Current);
	}

	public AppConfig Config { get; }

	public TimelineViewModel Timeline { get; }

	public ObservableCollection<RoomViewModel> Rooms { get; } = new();

	public ObservableCollection<InsightViewModel> Insights { get; } = new();

	public bool ShowTimeline => Config.ShowTimeline;

	public bool IsSingleRoom => Config.Area is not null;

	public bool IsReadOnly => Config.ReadOnly;

	[ObservableProperty]
	public partial string Summary { get; set; } = "Loading…";

	[ObservableProperty]
	public partial bool IsLoading { get; set; } = true;

	[ObservableProperty]
	public partial string DateText { get; set; } = DateTimeOffset.Now.ToString("dddd · HH:mm", System.Globalization.CultureInfo.CurrentCulture).ToUpperInvariant();

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(HasEmptyMessage))]
	public partial string EmptyMessage { get; set; } = "–";

	public bool HasEmptyMessage => !IsLoading && Rooms.Count == 0;

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(IsDetailOpen))]
	public partial RoomDetailViewModel? Detail { get; set; }

	public bool IsDetailOpen => Detail is not null;

	public bool HasInsights => Insights.Count > 0;

	public async Task InitializeAsync()
	{
		var registry = await _registry.LoadAsync();
		BuildModel(registry);
		IsLoading = false;
		OnPropertyChanged(nameof(HasEmptyMessage));
		_flushTimer.Start();
		await _registry.WatchAsync();
	}

	[RelayCommand]
	private void OpenRoom(RoomViewModel room)
	{
		RoomDetailViewModel detail = new(room.Room, _actions);
		Detail = detail;
		RefreshDetail();
		EnsureHistory();
		if (Timeline.IsHistoryLoaded)
		{
			detail.SetHistory(Timeline.Store, Timeline.WindowStart, Timeline.Now);
		}
	}

	[RelayCommand]
	private void CloseDetail()
	{
		if (!IsSingleRoom)
		{
			Detail = null;
		}
	}

	public void OpenInsight(InsightViewModel insight)
	{
		if (_roomsById.TryGetValue(insight.Insight.RoomId, out var room))
		{
			OpenRoom(room);
		}
	}

	public Task TurnOffInsightAsync(InsightViewModel insight) => _actions.TurnOffAsync(insight.Insight.EntityId);

	private void BuildModel(RegistrySnapshot? registry)
	{
		var model = HomeModel.Build(registry, _ha.States, Config);
		_tracker = new RoomTracker(model, _ha.GetState);

		Rooms.Clear();
		_roomsById.Clear();
		foreach (var room in model.Rooms)
		{
			RoomViewModel vm = new(room, _tracker.Snapshots[room.Id]);
			Rooms.Add(vm);
			_roomsById[room.Id] = vm;
		}

		EmptyMessage = Config switch
		{
			{ Area: { } area } => $"There is no room called “{area}” with lights or sensors.",
			{ Areas: not null } => "None of the configured areas have lights or sensors yet.",
			_ => "No rooms yet. Assign lights and sensors to areas in Home Assistant.",
		};
		OnPropertyChanged(nameof(HasEmptyMessage));

		var tracked = HistoryLoader.SelectTracked(model);
		var added = tracked.Where(id => !_tracked.Contains(id)).ToList();
		_tracked = tracked.ToHashSet(StringComparer.Ordinal);
		if (Timeline.IsHistoryLoaded && added.Count > 0)
		{
			_ = LoadHistoryForAsync(added);
		}

		if (Detail is { } detail)
		{
			Detail = null;
			if (_roomsById.TryGetValue(detail.Room.Id, out var reopened))
			{
				OpenRoom(reopened);
			}
		}

		if (IsSingleRoom && Detail is null && Rooms.Count == 1)
		{
			OpenRoom(Rooms[0]);
		}

		_summaryDirty = true;
		UpdateSummary(force: true);
		if (Timeline.IsRewinding)
		{
			ScheduleRewind();
		}
	}

	private void OnStateChanged(object? sender, StateChangedEventArgs e)
	{
		if (!_tracker.MarkDirty(e.EntityId))
		{
			return;
		}

		_summaryDirty = true;
		if (Timeline.IsHistoryLoaded && e.NewState is { } state && _tracked.Contains(e.EntityId))
		{
			Timeline.Store.Append(state);
		}

		if (!Timeline.IsRewinding && Detail is { } detail && detail.Contains(e.EntityId))
		{
			detail.UpdateEntity(e.EntityId, e.NewState);
		}
	}

	private void OnFlushTick()
	{
		var changed = _tracker.Flush();
		if (!Timeline.IsRewinding)
		{
			foreach (var snapshot in changed)
			{
				if (_roomsById.TryGetValue(snapshot.RoomId, out var room))
				{
					room.Snapshot = snapshot;
				}

				if (Detail?.Room.Id == snapshot.RoomId)
				{
					Detail.ApplySnapshot(snapshot);
				}
			}
		}

		var now = DateTimeOffset.Now;
		if (now - _lastSummary >= (_summaryDirty ? SummaryInterval : TimeRulesInterval))
		{
			UpdateSummary(force: false);
		}

		if (Timeline.IsHistoryLoaded && Timeline.Store.Version != _lanesVersion && now - _lastLanes >= LanesInterval)
		{
			RebuildLanes();
		}
	}

	private void UpdateSummary(bool force)
	{
		if (!force && Timeline.IsRewinding)
		{
			return;
		}

		_lastSummary = DateTimeOffset.Now;
		_summaryDirty = false;
		DateText = _lastSummary.ToString("dddd · HH:mm", System.Globalization.CultureInfo.CurrentCulture).ToUpperInvariant();
		if (Timeline.IsRewinding)
		{
			return;
		}

		Summary = Rooms.Count == 0 ? "Nothing to show" : SummaryBuilder.Build(Rooms.Select(r => (r.Room, _tracker.Snapshots[r.Room.Id])));

		var insights = InsightEngine.Evaluate(_tracker.Model, _ha.GetState, DateTimeOffset.Now);
		if (!insights.SequenceEqual(Insights.Select(i => i.Insight)))
		{
			Insights.Clear();
			foreach (var insight in insights)
			{
				Insights.Add(new InsightViewModel(insight, this, _roomsById.GetValueOrDefault(insight.RoomId)?.Name ?? ""));
			}

			OnPropertyChanged(nameof(HasInsights));
		}
	}

	private void OnVisibilityChanged(object? sender, bool visible)
	{
		if (!visible)
		{
			_flushTimer.Stop();
			return;
		}

		foreach (var snapshot in _tracker.RebuildAll())
		{
			if (!Timeline.IsRewinding && _roomsById.TryGetValue(snapshot.RoomId, out var room))
			{
				room.Snapshot = snapshot;
			}
		}

		if (!Timeline.IsRewinding)
		{
			RefreshDetail();
		}

		UpdateSummary(force: true);
		_flushTimer.Start();
		if (Timeline.IsHistoryLoaded)
		{
			_ = RunHistoryAsync(() => _history.FetchGapAsync(_tracked.ToList(), DateTimeOffset.Now, Config.Window));
		}
	}

	private void OnTimelineChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName != nameof(TimelineViewModel.Playhead))
		{
			return;
		}

		if (Timeline.IsRewinding)
		{
			ScheduleRewind();
			return;
		}

		// Back to live.
		_tracker.RebuildAll();
		foreach (var room in Rooms)
		{
			room.Snapshot = _tracker.Snapshots[room.Room.Id];
		}

		RefreshDetail();
		UpdateSummary(force: true);
	}

	/// <summary>Scrubbing can move the playhead many times per frame; render the latest once.</summary>
	private void ScheduleRewind()
	{
		if (_rewindPending)
		{
			return;
		}

		_rewindPending = true;
		_dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
		{
			_rewindPending = false;
			if (Timeline.Playhead is { } time)
			{
				ApplyRewind(time);
			}
		});
	}

	private void ApplyRewind(DateTimeOffset time)
	{
		var lookup = TimelineLanes.LookupAt(Timeline.Store, _ha.GetState, time);
		List<(Room, RoomSnapshot)> snapshots = new();
		foreach (var room in Rooms)
		{
			var snapshot = SnapshotBuilder.Build(room.Room, lookup);
			room.Snapshot = snapshot;
			snapshots.Add((room.Room, snapshot));
		}

		Summary = SummaryBuilder.Build(snapshots);
		if (Detail is { } detail)
		{
			detail.Refresh(lookup, snapshots.First(s => s.Item1.Id == detail.Room.Id).Item2, interactive: false);
		}
	}

	private void RefreshDetail()
	{
		if (Detail is { } detail && _tracker.Snapshots.TryGetValue(detail.Room.Id, out var snapshot))
		{
			detail.Refresh(_ha.GetState, snapshot, interactive: true);
		}
	}

	private void EnsureHistory()
	{
		_historyTask ??= RunHistoryAsync(async () =>
		{
			await _history.FetchGapAsync(_tracked.ToList(), DateTimeOffset.Now, Config.Window);
			Timeline.IsHistoryLoaded = true;
		});
	}

	private Task LoadHistoryForAsync(IReadOnlyList<string> ids) =>
		RunHistoryAsync(() => _history.LoadAsync(ids, Timeline.WindowStart, Timeline.Store.CoveredUntil ?? DateTimeOffset.Now));

	private async Task RunHistoryAsync(Func<Task> load)
	{
		try
		{
			await load();
		}
		catch (Exception ex)
		{
			// No recorder or no permission: the ribbon shows what live updates bring.
			Timeline.IsHistoryLoaded = true;
			System.Diagnostics.Debug.WriteLine($"Afterglow: loading history failed: {ex.Message}");
		}

		RebuildLanes();
		if (Detail is { } detail)
		{
			detail.SetHistory(Timeline.Store, Timeline.WindowStart, Timeline.Now);
		}
	}

	private void RebuildLanes()
	{
		var store = Timeline.Store;
		var end = DateTimeOffset.Now;
		var start = end - Config.Window;
		store.Trim(start);
		_lanesVersion = store.Version;
		_lastLanes = end;
		Timeline.HistoryStart = store.Earliest is { } earliest && earliest > start + TimeSpan.FromMinutes(5) ? earliest : null;
		Timeline.Lanes = _tracker.Model.Rooms
			.Select(room => TimelineLanes.Build(room, store, t => TimelineLanes.LookupAt(store, _ha.GetState, t), start, end))
			.ToList();
	}
}

public partial class InsightViewModel(Insight insight, MainViewModel owner, string roomName) : ObservableObject
{
	public Insight Insight { get; } = insight;

	public string Text => Insight.Text;

	public string RoomName { get; } = roomName;

	public string Glyph => Insight.Kind switch
	{
		InsightKind.Safety => "",
		InsightKind.LightLeftOn => "",
		_ => "",
	};

	public bool IsSafety => Insight.Kind == InsightKind.Safety;

	public bool CanTurnOff => Insight.CanTurnOff && !owner.IsReadOnly;

	[RelayCommand]
	private void Open() => owner.OpenInsight(this);

	[RelayCommand]
	private Task TurnOffAsync() => owner.TurnOffInsightAsync(this);
}
