using System.IO;
using System.Windows;
using AskAnythingAI.App.Settings;
using AskAnythingAI.Core.Documents;
using Microsoft.Win32;

namespace AskAnythingAI.App;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private string? _pendingResumeText;
    private string? _pendingJobDescriptionText;

    public SettingsWindow()
    {
        InitializeComponent();
        _settings = AppSettings.Load();

        ProviderCombo.SelectedIndex = _settings.Provider switch
        {
            "Gemini" => 1,
            "OpenAI" => 2,
            _ => 0
        };
        AnthropicKeyBox.Password = _settings.AnthropicApiKey;
        AnthropicModelBox.Text = _settings.AnthropicModel;
        GeminiKeyBox.Password = _settings.GeminiApiKey;
        GeminiModelBox.Text = _settings.GeminiModel;
        OpenAiKeyBox.Password = _settings.OpenAiApiKey;
        OpenAiModelBox.Text = _settings.OpenAiModel;
        DeepgramKeyBox.Password = _settings.DeepgramApiKey;
        OpacitySlider.Value = _settings.OverlayOpacity;

        ResumeStatus.Text = string.IsNullOrWhiteSpace(_settings.ResumeText) ? "Not loaded" : "Loaded";
        JobDescriptionStatus.Text = string.IsNullOrWhiteSpace(_settings.JobDescription) ? "Not loaded" : "Loaded";
    }

    private void LoadResume_Click(object sender, RoutedEventArgs e)
    {
        var path = PickFile();
        if (path is null) return;

        try
        {
            _pendingResumeText = DocumentTextExtractor.ExtractText(path);
            ResumeStatus.Text = $"Loaded: {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't read that file: {ex.Message}", "Load Resume",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void LoadJobDescription_Click(object sender, RoutedEventArgs e)
    {
        var path = PickFile();
        if (path is null) return;

        try
        {
            _pendingJobDescriptionText = DocumentTextExtractor.ExtractText(path);
            JobDescriptionStatus.Text = $"Loaded: {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't read that file: {ex.Message}", "Load Job Description",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string? PickFile()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Documents (*.pdf;*.docx;*.txt)|*.pdf;*.docx;*.txt|All files (*.*)|*.*"
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        _settings.Provider = ProviderCombo.SelectedIndex switch
        {
            1 => "Gemini",
            2 => "OpenAI",
            _ => "Anthropic"
        };
        _settings.AnthropicApiKey = AnthropicKeyBox.Password;
        _settings.AnthropicModel = string.IsNullOrWhiteSpace(AnthropicModelBox.Text) ? "claude-sonnet-4-6" : AnthropicModelBox.Text;
        _settings.GeminiApiKey = GeminiKeyBox.Password;
        _settings.GeminiModel = string.IsNullOrWhiteSpace(GeminiModelBox.Text) ? "gemini-2.5-flash" : GeminiModelBox.Text;
        _settings.OpenAiApiKey = OpenAiKeyBox.Password;
        _settings.OpenAiModel = string.IsNullOrWhiteSpace(OpenAiModelBox.Text) ? "gpt-4o" : OpenAiModelBox.Text;
        _settings.DeepgramApiKey = DeepgramKeyBox.Password;
        _settings.OverlayOpacity = OpacitySlider.Value;

        if (_pendingResumeText is not null) _settings.ResumeText = _pendingResumeText;
        if (_pendingJobDescriptionText is not null) _settings.JobDescription = _pendingJobDescriptionText;

        _settings.Save();

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
