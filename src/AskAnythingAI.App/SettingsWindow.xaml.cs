using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows.Media;
using AskAnythingAI.Core.Llm;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using AskAnythingAI.App.Settings;
using AskAnythingAI.Core.Documents;
using AskAnythingAI.Core.Session;
using Microsoft.Win32;

namespace AskAnythingAI.App;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private string? _pendingResumeText;
    private string? _pendingJobDescriptionText;

    // Working copies of both LLM configs, so switching Online/Local in the dialog keeps both.
    private readonly LlmEndpoint _online;
    private readonly LlmEndpoint _local;
    private LlmMode _shownMode;
    private bool _loading;
    private CancellationTokenSource? _testCts;

    public SettingsWindow()
    {
        InitializeComponent();
        _settings = AppSettings.Load();

        _online = Clone(_settings.Online);
        _local = Clone(_settings.Local);
        _shownMode = _settings.Mode;
        _loading = true;
        ModeCombo.SelectedIndex = _shownMode == LlmMode.Local ? 1 : 0;
        _loading = false;
        ShowEndpoint(_shownMode);

        SystemPromptBox.Text = _settings.SystemPrompt;
        IncludeResumeCheck.IsChecked = _settings.IncludeResumeAndJd;
        SttCombo.SelectedIndex = _settings.TranscriptionProvider == "Whisper" ? 1 : 0;
        WhisperModelBox.Text = _settings.WhisperModel;
        DeepgramKeyBox.Password = _settings.DeepgramApiKey;
        OpacitySlider.Value = _settings.OverlayOpacity;

        ResumeStatus.Text = string.IsNullOrWhiteSpace(_settings.ResumeText) ? "Not loaded" : "Loaded";
        JobDescriptionStatus.Text = string.IsNullOrWhiteSpace(_settings.JobDescription) ? "Not loaded" : "Loaded";
    }

    private static LlmEndpoint Clone(LlmEndpoint e) => new()
    {
        BaseUrl = e.BaseUrl, ApiKey = e.ApiKey, Model = e.Model, ExtraBodyJson = e.ExtraBodyJson
    };

    private LlmEndpoint Endpoint(LlmMode mode) => mode == LlmMode.Local ? _local : _online;

    /// <summary>Copies the visible fields into the working copy of the given mode.</summary>
    private void CommitEndpoint(LlmMode mode)
    {
        var ep = Endpoint(mode);
        ep.BaseUrl = BaseUrlBox.Text.Trim();
        ep.ApiKey = ApiKeyBox.Password;
        ep.Model = ModelBox.Text.Trim();
        ep.ExtraBodyJson = ExtraJsonBox.Text.Trim();
    }

    /// <summary>Loads the working copy of the given mode into the visible fields.</summary>
    private void ShowEndpoint(LlmMode mode)
    {
        var wasLoading = _loading;
        _loading = true;

        var ep = Endpoint(mode);
        var presets = LlmPresets.For(mode);
        PresetCombo.ItemsSource = presets;
        PresetCombo.SelectedItem =
            presets.FirstOrDefault(p => !p.IsCustom && string.Equals(p.BaseUrl, ep.BaseUrl, StringComparison.OrdinalIgnoreCase))
            ?? presets.First(p => p.IsCustom);

        BaseUrlBox.Text = ep.BaseUrl;
        ApiKeyBox.Password = ep.ApiKey;
        ModelBox.ItemsSource = null;   // a fetched model list belongs to the previous provider
        ModelBox.Text = ep.Model;
        ExtraJsonBox.Text = ep.ExtraBodyJson;
        ApiKeyLabel.Text = mode == LlmMode.Local
            ? "API key (not needed for local servers - leave empty)"
            : "API key";

        _loading = wasLoading;
    }

    private void ModeCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading) return;

        CommitEndpoint(_shownMode);
        _shownMode = ModeCombo.SelectedIndex == 1 ? LlmMode.Local : LlmMode.Online;
        ShowEndpoint(_shownMode);
    }

    private void PresetCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading || PresetCombo.SelectedItem is not LlmPreset preset || preset.IsCustom) return;

        BaseUrlBox.Text = preset.BaseUrl;
        ModelBox.ItemsSource = null;
        if (!string.IsNullOrEmpty(preset.SampleModel)) ModelBox.Text = preset.SampleModel;
        // Always replace the extra JSON, so options meant for one provider (e.g. OpenRouter's
        // "reasoning") never leak into a request to another one.
        ExtraJsonBox.Text = preset.ExtraBodyJson;
    }

    /// <summary>
    /// Asks the provider for the model names this key can actually use (GET {baseUrl}/models,
    /// part of the OpenAI-style API) and puts them in the Model dropdown.
    /// </summary>
    private async void ListModels_Click(object sender, RoutedEventArgs e)
    {
        CommitEndpoint(_shownMode);
        var ep = Endpoint(_shownMode);

        var problem =
            string.IsNullOrWhiteSpace(ep.BaseUrl) ? "Base URL is empty." :
            _shownMode == LlmMode.Online && string.IsNullOrWhiteSpace(ep.ApiKey) ? "API key is empty." :
            null;
        if (problem is not null)
        {
            ShowTestResult(false, problem, failLabel: "Can't list models.");
            return;
        }

        ListModelsButton.IsEnabled = false;
        TestResultBox.Visibility = Visibility.Collapsed;
        TestStatus.Foreground = Brushes.Gray;
        TestStatus.Text = "Asking the provider for its models...";

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using var request = new HttpRequestMessage(HttpMethod.Get, ep.BaseUrl.TrimEnd('/') + "/models");
            if (!string.IsNullOrWhiteSpace(ep.ApiKey))
                request.Headers.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ep.ApiKey.Trim());

            using var response = await http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{(int)response.StatusCode} {response.StatusCode} - {body}");

            using var doc = JsonDocument.Parse(body);
            var ids = doc.RootElement.GetProperty("data").EnumerateArray()
                .Select(m => m.TryGetProperty("id", out var id) ? id.GetString() : null)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id!)
                .Order()
                .ToList();

            var current = ModelBox.Text;
            ModelBox.ItemsSource = ids;
            ModelBox.Text = current;

            ShowTestResult(ids.Count > 0,
                ids.Count > 0
                    ? $"Open the Model dropdown to pick one of {ids.Count} models."
                    : "The provider returned an empty model list.",
                okLabel: $"Found {ids.Count} models.", failLabel: "No models found.");
        }
        catch (HttpRequestException ex) when (ex.InnerException is System.Net.Sockets.SocketException)
        {
            ShowTestResult(false, $"Can't reach {ep.BaseUrl} - is the server running?", failLabel: "Can't list models.");
        }
        catch (Exception ex)
        {
            ShowTestResult(false,
                $"{ex.Message}\n\nSome providers don't offer a model list - you can still type the model name.",
                failLabel: "Can't list models.");
        }
        finally
        {
            ListModelsButton.IsEnabled = true;
        }
    }

    private const string TestQuestion = "In one sentence, what is dependency injection in C#?";

    /// <summary>
    /// Sends a short sample question using the values currently in the dialog (nothing has to
    /// be saved first) so a wrong URL, key or model name shows up here rather than mid-interview.
    /// </summary>
    private async void TestModel_Click(object sender, RoutedEventArgs e)
    {
        CommitEndpoint(_shownMode);
        var ep = Endpoint(_shownMode);

        var problem =
            string.IsNullOrWhiteSpace(ep.BaseUrl) ? "Base URL is empty." :
            string.IsNullOrWhiteSpace(ep.Model) ? "Model name is empty." :
            _shownMode == LlmMode.Online && string.IsNullOrWhiteSpace(ep.ApiKey) ? "API key is empty." :
            null;
        if (problem is not null)
        {
            ShowTestResult(false, problem);
            return;
        }

        TestButton.IsEnabled = false;
        TestResultBox.Visibility = Visibility.Collapsed;
        TestStatus.Foreground = Brushes.Gray;
        TestStatus.Text = _shownMode == LlmMode.Local
            ? "Testing... the first reply can take a while if the model has to load."
            : "Testing...";

        _testCts?.Cancel();
        _testCts = new CancellationTokenSource();
        var ct = _testCts.Token;

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            var client = new OpenAiCompatibleLlmClient(http, ep.BaseUrl, ep.ApiKey, ep.Model, ep.ExtraBodyJson);

            var reply = new StringBuilder();
            await foreach (var token in client.StreamAnswerAsync(
                               "You are a helpful assistant. Answer very briefly.",
                               new[] { new ChatMessage("user", TestQuestion) }, ct))
                reply.Append(token);

            if (reply.Length == 0)
                ShowTestResult(false,
                    "The server responded but sent no answer text. A reasoning model may have used all its " +
                    "tokens thinking - raise max_tokens or add \"reasoning_effort\":\"none\" in the extra JSON.");
            else
                ShowTestResult(true, reply.ToString().Trim(), client.LastStats?.Summary);
        }
        catch (OperationCanceledException)
        {
            // Dialog closed or a newer test started.
        }
        catch (HttpRequestException ex) when (ex.InnerException is System.Net.Sockets.SocketException)
        {
            ShowTestResult(false, $"Can't reach {ep.BaseUrl} - is the server running?");
        }
        catch (Exception ex)
        {
            // Providers explain 401 (bad key), 404 (unknown model) and 429 (quota) in the message.
            ShowTestResult(false, ex.Message);
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    private void ShowTestResult(bool ok, string text, string? stats = null, string okLabel = "Model is responding.", string failLabel = "Test failed.")
    {
        TestStatus.Foreground = ok ? Brushes.ForestGreen : Brushes.Firebrick;
        TestStatus.Text = ok ? okLabel : failLabel;
        TestResultBox.Text = stats is null ? text : $"{text}\n\n{stats}";
        TestResultBox.Visibility = Visibility.Visible;
    }

    protected override void OnClosed(EventArgs e)
    {
        _testCts?.Cancel();
        base.OnClosed(e);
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
        CommitEndpoint(_shownMode);

        // Fail here, not at the first Answer click, if the extra JSON is malformed.
        var activeExtra = (_shownMode == LlmMode.Local ? _local : _online).ExtraBodyJson;
        if (!string.IsNullOrWhiteSpace(activeExtra))
        {
            try
            {
                if (JsonNode.Parse(activeExtra) is not JsonObject)
                    throw new FormatException("It must be a JSON object, e.g. {\"max_tokens\":250}");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"'Extra request JSON' is invalid: {ex.Message}", "Settings",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        _settings.Mode = _shownMode;
        _settings.Online = _online;
        _settings.Local = _local;
        _settings.SystemPrompt = string.IsNullOrWhiteSpace(SystemPromptBox.Text) ? SessionContext.DefaultRolePrompt : SystemPromptBox.Text.Trim();
        _settings.IncludeResumeAndJd = IncludeResumeCheck.IsChecked == true;
        _settings.TranscriptionProvider = SttCombo.SelectedIndex == 1 ? "Whisper" : "Deepgram";
        _settings.WhisperModel = string.IsNullOrWhiteSpace(WhisperModelBox.Text) ? "ggml-base.en.bin" : WhisperModelBox.Text.Trim();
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
