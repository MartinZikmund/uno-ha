namespace HouseStatus;

public sealed partial class MainPage : Page
{
	public MainPage()
	{
		InitializeComponent();
	}

	public MainViewModel ViewModel { get; private set; } = null!;

	protected override async void OnNavigatedTo(NavigationEventArgs e)
	{
		ViewModel = (MainViewModel)e.Parameter;
		Bindings.Update();
		await ViewModel.InitializeAsync();
	}
}
