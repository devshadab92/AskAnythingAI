using System.Windows;
using System.Windows.Threading;
using AskAnythingAI.Core.Transcription;

namespace AskAnythingAI.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Last line of defense: any exception that slips past the try/catch blocks
        // in the ViewModel (e.g. thrown from a constructor, or a path we missed)
        // shows up here instead of the app silently doing nothing or hard-crashing.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.ToString(), "Unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Process-wide Deepgram SDK cleanup - safe to call once here even though
        // DeepgramTranscriptionService instances are created/disposed per session.
        try { DeepgramTranscriptionService.ShutdownLibrary(); } catch { /* Deepgram never initialised (local Whisper session) */ }
        base.OnExit(e);
    }
}
