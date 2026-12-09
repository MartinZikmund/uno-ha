namespace LightsDemo;

public sealed partial class MainPage : Page
{
	public MainPage()
	{
		InitializeComponent();
	}

	public MainViewModel ViewModel { get; private set; } = null!;

	protected override void OnNavigatedTo(NavigationEventArgs e)
	{
		ViewModel = (MainViewModel)e.Parameter;
		Bindings.Update();
	}
}
