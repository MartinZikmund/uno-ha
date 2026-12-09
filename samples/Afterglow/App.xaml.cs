using Afterglow.ViewModels;
using MZikmund.HomeAssistant.Uno.Theming;

namespace Afterglow;

public partial class App : Application
{
	public App()
	{
		InitializeComponent();
	}

	public static Window? MainWindow { get; private set; }

	protected override async void OnLaunched(LaunchActivatedEventArgs args)
	{
		MainWindow = new Window();
		Frame rootFrame = new();
		MainWindow.Content = rootFrame;
		MainWindow.Activate();

		// Inside Home Assistant this uses the panel/card connection; standalone it uses the
		// dev connection (user-secrets) or, failing that, an in-memory demo house.
		var ha = await HomeAssistant.InitializeAsync(new HomeAssistantOptions { FallBackToMock = true });
		HomeAssistantTheme.Follow(ha, MainWindow);

		rootFrame.Navigate(typeof(MainPage), new MainViewModel(ha));
	}

	public static void InitializeLogging()
	{
#if DEBUG
		var factory = LoggerFactory.Create(builder =>
		{
			builder.AddProvider(new global::Uno.Extensions.Logging.WebAssembly.WebAssemblyConsoleLoggerProvider());
			builder.SetMinimumLevel(LogLevel.Information);
			builder.AddFilter("Uno", LogLevel.Warning);
			builder.AddFilter("Windows", LogLevel.Warning);
			builder.AddFilter("Microsoft", LogLevel.Warning);
		});

		global::Uno.Extensions.LogExtensionPoint.AmbientLoggerFactory = factory;
		global::Uno.UI.Adapter.Microsoft.Extensions.Logging.LoggingAdapter.Initialize();
#endif
	}
}
