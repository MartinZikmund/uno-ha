using Afterglow.ViewModels;

namespace Afterglow.Views;

public sealed partial class RoomDetailView : UserControl
{
	public static readonly DependencyProperty ViewModelProperty =
		DependencyProperty.Register(nameof(ViewModel), typeof(RoomDetailViewModel), typeof(RoomDetailView), new PropertyMetadata(null, (d, _) => ((RoomDetailView)d).OnViewModelChanged()));

	public RoomDetailView()
	{
		InitializeComponent();
	}

	public RoomDetailViewModel? ViewModel
	{
		get => (RoomDetailViewModel?)GetValue(ViewModelProperty);
		set => SetValue(ViewModelProperty, value);
	}

	/// <summary>Card layout: a back button instead of a close button.</summary>
	public bool ShowBack
	{
		get => BackButton.Visibility == Visibility.Visible;
		set
		{
			BackButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
			CloseButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
		}
	}

	/// <summary>A single-room card cannot go anywhere else.</summary>
	public bool CanClose
	{
		set
		{
			if (!value)
			{
				BackButton.Visibility = Visibility.Collapsed;
				CloseButton.Visibility = Visibility.Collapsed;
			}
		}
	}

	public event EventHandler? CloseRequested;

	private void OnViewModelChanged()
	{
		Footer.Visibility = ViewModel is { HasLights: true, IsReadOnly: false } ? Visibility.Visible : Visibility.Collapsed;
		Bindings.Update();
	}

	private void OnClose(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
