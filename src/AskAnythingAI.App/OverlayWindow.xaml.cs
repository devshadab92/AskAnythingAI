using System.Windows;
using System.Windows.Input;
using AskAnythingAI.App.Interop;
using AskAnythingAI.App.Settings;
using AskAnythingAI.App.ViewModels;

namespace AskAnythingAI.App;

/// <summary>
/// The app's only window: always-on-top, excluded from screen capture, and
/// holds every control (device picker, start/stop/answer, live transcript).
/// </summary>
public partial class OverlayWindow : Window
{
    private readonly OverlayViewModel _viewModel;
    private GlobalHotkey? _answerHotkey;

    public OverlayWindow()
    {
        InitializeComponent();

        var settings = AppSettings.Load();
        Left = settings.OverlayLeft;
        Top = settings.OverlayTop;
        Opacity = settings.OverlayOpacity;

        _viewModel = new OverlayViewModel();
        DataContext = _viewModel;

        SourceInitialized += (_, _) =>
        {
            WindowCaptureExclusion.TryExcludeFromCapture(this);

            _answerHotkey = new GlobalHotkey(this, id: 1, ModifierKeys.Control | ModifierKeys.Shift, Key.A,
                () => _viewModel.TriggerAnswerCommand.Execute(null));
        };
    }

    private void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var settingsWindow = new SettingsWindow { Owner = this };
        if (settingsWindow.ShowDialog() == true)
        {
            // Apply anything the overlay itself controls immediately; everything
            // else (keys, provider, resume/JD) takes effect on the next Start.
            var settings = AppSettings.Load();
            Opacity = settings.OverlayOpacity;
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    protected override async void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _answerHotkey?.Dispose();

        var settings = AppSettings.Load();
        settings.OverlayLeft = Left;
        settings.OverlayTop = Top;
        settings.OverlayOpacity = Opacity;
        settings.Save();

        await _viewModel.DisposeAsync();
    }
}
