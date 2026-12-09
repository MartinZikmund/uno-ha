namespace LightsDemo;

public partial class MainViewModel : ObservableObject
{
	private const string DemoAutomation = "automation.test_toggle_ceiling_lights";
	private const string DemoScript = "script.test_bed_light_blue";

	private readonly IHomeAssistant _ha;
	private readonly HashSet<string>? _allowedLights;
	private readonly string? _announceEntity;

	public MainViewModel(IHomeAssistant ha)
	{
		_ha = ha;

		// Optional card/panel config: `lights: [light.a, light.b]` limits what the app shows and touches,
		// `announce_entity: assist_satellite.x` enables the announce button.
		_allowedLights = ReadList(ha.Host, "lights");
		_announceEntity = ha.Host.GetConfigValue("announce_entity");

		foreach (var state in ha.States.Values.Where(IsShownLight).OrderBy(s => s.FriendlyName ?? s.EntityId))
		{
			Lights.Add(new LightViewModel(ha, state));
		}

		HasDemoAutomation = ha.GetState(DemoAutomation) is not null;
		HasDemoScript = ha.GetState(DemoScript) is not null;
		CanAnnounce = _announceEntity is not null;

		ha.StateChanged += OnStateChanged;
		ha.HostChanged += (_, _) => UpdateHost();
		UpdateHost();
	}

	public ObservableCollection<LightViewModel> Lights { get; } = new();

	public bool HasDemoAutomation { get; }

	public bool HasDemoScript { get; }

	public bool CanAnnounce { get; }

	[ObservableProperty]
	public partial string HostSummary { get; set; } = "";

	[ObservableProperty]
	public partial string Status { get; set; } = "Ready";

	[RelayCommand]
	private async Task TriggerAutomationAsync() => await RunAsync($"Triggered {DemoAutomation}", () => _ha.TriggerAutomationAsync(DemoAutomation));

	[RelayCommand]
	private async Task RunScriptAsync() => await RunAsync($"Ran {DemoScript}", () => _ha.RunScriptAsync(DemoScript));

	[RelayCommand]
	private async Task AllOffAsync() =>
		await RunAsync("Shown lights off", () => _ha.CallActionAsync("light", "turn_off", new { entity_id = Lights.Select(l => l.EntityId).ToArray() }));

	[RelayCommand]
	private async Task AnnounceAsync() =>
		await RunAsync("Announced", () => _ha.CallActionAsync("assist_satellite", "announce", new { entity_id = _announceEntity, message = "Hello from an Uno Platform app." }));

	private bool IsShownLight(EntityState state) =>
		state.Domain == "light" && (_allowedLights is null || _allowedLights.Contains(state.EntityId));

	private static HashSet<string>? ReadList(HostContext host, string key) =>
		host.Config.ValueKind == System.Text.Json.JsonValueKind.Object
		&& host.Config.TryGetProperty(key, out var value)
		&& value.ValueKind == System.Text.Json.JsonValueKind.Array
			? value.EnumerateArray().Select(v => v.GetString()).OfType<string>().ToHashSet()
			: null;

	private async Task RunAsync(string done, Func<Task> action)
	{
		try
		{
			await action();
			Status = done;
		}
		catch (Exception ex)
		{
			Status = ex.Message;
		}
	}

	private void OnStateChanged(object? sender, StateChangedEventArgs e)
	{
		var existing = Lights.FirstOrDefault(l => l.EntityId == e.EntityId);
		if (existing is not null)
		{
			if (e.NewState is null)
			{
				Lights.Remove(existing);
			}
			else
			{
				existing.Update(e.NewState);
			}
		}
		else if (e.NewState is not null && IsShownLight(e.NewState))
		{
			Lights.Add(new LightViewModel(_ha, e.NewState));
		}
	}

	private void UpdateHost()
	{
		var host = _ha.Host;
		var user = host.User is { } u ? $"{u.Name}{(u.IsAdmin ? " (admin)" : "")}" : "no user";
		var theme = host.Theme.DarkMode ? "dark" : "light";
		HostSummary = $"{host.Kind} · {user} · {host.Language} · {theme} theme";
	}
}
