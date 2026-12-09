namespace LightsDemo;

public partial class MainViewModel : ObservableObject
{
	private const string DemoAutomation = "automation.test_toggle_ceiling_lights";
	private const string DemoScript = "script.test_bed_light_blue";

	private readonly IHomeAssistant _ha;

	public MainViewModel(IHomeAssistant ha)
	{
		_ha = ha;
		foreach (var state in ha.States.Values.Where(s => s.Domain == "light").OrderBy(s => s.FriendlyName ?? s.EntityId))
		{
			Lights.Add(new LightViewModel(ha, state));
		}

		ha.StateChanged += OnStateChanged;
		ha.HostChanged += (_, _) => UpdateHost();
		UpdateHost();
	}

	public ObservableCollection<LightViewModel> Lights { get; } = new();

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
		await RunAsync("All lights off", () => _ha.CallActionAsync("light", "turn_off", new { entity_id = "all" }));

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
		else if (e.NewState is { Domain: "light" })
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
