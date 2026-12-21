using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Whisper.net;

namespace AskAnythingAI.Core.Transcription;

/// <summary>
/// Fully local speech-to-text using Whisper.net (whisper.cpp). Whisper is a batch model,
/// so streaming is built on top of it: incoming 16 kHz / 16-bit / mono PCM is cut into
/// utterances with a simple energy-based voice-activity detector, and each utterance is
/// transcribed on a single background worker.
///
///  - While someone is speaking, an interim (IsFinal = false) segment is produced every
///    couple of seconds from the audio so far, if the worker is idle.
///  - After a short pause the whole utterance is transcribed once more and raised as a
///    final (IsFinal = true) segment - this is what SessionManager uses to detect questions.
///
/// Same contract as DeepgramTranscriptionService, so it is a drop-in replacement.
/// </summary>
public sealed class WhisperTranscriptionService : ITranscriptionService
{
    private const int SampleRate = 16000;
    private const int BytesPerSecond = SampleRate * 2; // 16-bit mono

    // ---- Voice-activity / chunking tuning (raise the threshold if background noise
    // keeps triggering transcription; lower it if quiet speech gets missed) ----
    private const double SpeechRmsThreshold = 0.012;                 // 0..1 of full scale
    private const double EndOfSpeechSilenceSeconds = 0.7;            // pause that ends an utterance
    private const double MinSpeechSeconds = 0.4;                     // ignore shorter blips
    private const double MaxUtteranceSeconds = 20;                   // force a cut for very long speech
    private const double PreRollSeconds = 0.3;                       // audio kept from before speech starts
    private const double InterimIntervalSeconds = 2.5;               // how often to refresh partial text

    private static readonly Regex NonSpeechTag =
        new(@"^\s*[\[\(\*].*[\]\)\*]\s*$", RegexOptions.Compiled); // "[BLANK_AUDIO]", "(music)", ...

    private readonly string _modelNameOrPath;
    private readonly string _language;

    private WhisperFactory? _factory;
    private WhisperProcessor? _processor;
    private Channel<TranscribeJob>? _jobs;
    private Task? _worker;
    private CancellationTokenSource? _cts;

    // Audio state - guarded by _audioLock (SendAudioAsync is called from the capture thread).
    private readonly object _audioLock = new();
    private readonly MemoryStream _utterance = new();
    private readonly Queue<byte[]> _preRoll = new();
    private int _preRollBytes;
    private bool _speaking;
    private int _trailingSilenceBytes;
    private int _bytesSinceInterim;
    private int _interimPending; // 1 while an interim job is queued/running

    public bool EnableInterimResults { get; set; } = true;

    public event EventHandler<TranscriptSegment>? SegmentReceived;
    public event EventHandler? Connected;
    public event EventHandler<string>? ErrorOccurred;

    /// <param name="modelNameOrPath">
    /// A ggml model file name such as "ggml-base.en.bin" (looked up in
    /// %AppData%\AskAnythingAI\models and downloaded there on first use), or a full path.
    /// </param>
    /// <param name="language">"en" for English; use "auto" with a multilingual model.</param>
    public WhisperTranscriptionService(string modelNameOrPath = "ggml-base.en.bin", string language = "en")
    {
        _modelNameOrPath = string.IsNullOrWhiteSpace(modelNameOrPath) ? "ggml-base.en.bin" : modelNameOrPath.Trim();
        _language = string.IsNullOrWhiteSpace(language) ? "en" : language;
    }

    public async Task ConnectAsync(int sampleRate, int channels, CancellationToken ct = default)
    {
        if (sampleRate != SampleRate || channels != 1)
            throw new InvalidOperationException(
                $"Whisper expects 16 kHz mono audio but was opened with {sampleRate} Hz / {channels} ch.");

        var modelPath = await ResolveModelPathAsync(_modelNameOrPath, ct);

        // Model load is heavy (hundreds of MB) - keep it off the UI thread.
        await Task.Run(() =>
        {
            _factory = WhisperFactory.FromPath(modelPath);
            _processor = _factory.CreateBuilder()
                .WithLanguage(_language)
                .Build();
        }, ct);

        _cts = new CancellationTokenSource();
        _jobs = Channel.CreateUnbounded<TranscribeJob>(new UnboundedChannelOptions { SingleReader = true });
        _worker = Task.Run(() => WorkerLoopAsync(_cts.Token));

        Connected?.Invoke(this, EventArgs.Empty);
    }

    public Task SendAudioAsync(ReadOnlyMemory<byte> pcm, CancellationToken ct = default)
    {
        if (_jobs is null || pcm.IsEmpty) return Task.CompletedTask;

        var chunk = pcm.ToArray();
        var isSpeech = Rms(chunk) >= SpeechRmsThreshold;

        lock (_audioLock)
        {
            if (!_speaking)
            {
                if (isSpeech)
                {
                    // Speech just started: seed the utterance with the pre-roll so the first
                    // syllable isn't clipped.
                    _speaking = true;
                    _trailingSilenceBytes = 0;
                    _bytesSinceInterim = 0;
                    foreach (var old in _preRoll) _utterance.Write(old, 0, old.Length);
                    _preRoll.Clear();
                    _preRollBytes = 0;
                    _utterance.Write(chunk, 0, chunk.Length);
                }
                else
                {
                    _preRoll.Enqueue(chunk);
                    _preRollBytes += chunk.Length;
                    while (_preRoll.Count > 1 && _preRollBytes - _preRoll.Peek().Length >= PreRollSeconds * BytesPerSecond)
                        _preRollBytes -= _preRoll.Dequeue().Length;
                }
                return Task.CompletedTask;
            }

            _utterance.Write(chunk, 0, chunk.Length);
            _bytesSinceInterim += chunk.Length;
            _trailingSilenceBytes = isSpeech ? 0 : _trailingSilenceBytes + chunk.Length;

            var endOfSpeech = _trailingSilenceBytes >= EndOfSpeechSilenceSeconds * BytesPerSecond;
            var tooLong = _utterance.Length >= MaxUtteranceSeconds * BytesPerSecond;

            if (endOfSpeech || tooLong)
            {
                FinishUtterance_NoLock();
            }
            else if (EnableInterimResults
                     && _bytesSinceInterim >= InterimIntervalSeconds * BytesPerSecond
                     && Interlocked.CompareExchange(ref _interimPending, 1, 0) == 0)
            {
                _bytesSinceInterim = 0;
                _jobs.Writer.TryWrite(new TranscribeJob(_utterance.ToArray(), IsFinal: false));
            }
        }

        return Task.CompletedTask;
    }

    private void FinishUtterance_NoLock()
    {
        var speechBytes = _utterance.Length - _trailingSilenceBytes;
        if (speechBytes >= MinSpeechSeconds * BytesPerSecond)
            _jobs?.Writer.TryWrite(new TranscribeJob(_utterance.ToArray(), IsFinal: true));

        _utterance.SetLength(0);
        _speaking = false;
        _trailingSilenceBytes = 0;
        _bytesSinceInterim = 0;
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var job in _jobs!.Reader.ReadAllAsync(ct))
            {
                try
                {
                    var text = await TranscribeAsync(job.Pcm, ct);
                    if (string.IsNullOrWhiteSpace(text) || NonSpeechTag.IsMatch(text)) continue;

                    SegmentReceived?.Invoke(this, new TranscriptSegment { Text = text, IsFinal = job.IsFinal });
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    ErrorOccurred?.Invoke(this, $"Whisper transcription failed: {ex.Message}");
                }
                finally
                {
                    if (!job.IsFinal) Interlocked.Exchange(ref _interimPending, 0);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private async Task<string> TranscribeAsync(byte[] pcm, CancellationToken ct)
    {
        using var wav = BuildWavStream(pcm);

        var sb = new StringBuilder();
        await foreach (var segment in _processor!.ProcessAsync(wav, ct))
            sb.Append(segment.Text);

        return sb.ToString().Trim();
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        // Stop immediately and discard whatever is still queued: flushing here would raise a
        // final segment after the user pressed Stop and could trigger an unwanted answer.
        _cts?.Cancel();
        _jobs?.Writer.TryComplete();

        if (_worker is not null)
        {
            try { await _worker.WaitAsync(TimeSpan.FromSeconds(10), ct); }
            catch (Exception) { /* worker is cancelled/timed out - nothing more to do */ }
        }

        lock (_audioLock)
        {
            _utterance.SetLength(0);
            _preRoll.Clear();
            _preRollBytes = 0;
            _speaking = false;
            _trailingSilenceBytes = 0;
            _bytesSinceInterim = 0;
            Interlocked.Exchange(ref _interimPending, 0);
        }

        _jobs = null;
        _worker = null;
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();

        if (_processor is not null) await _processor.DisposeAsync();
        _factory?.Dispose();
        _processor = null;
        _factory = null;
        _cts?.Dispose();
        _cts = null;
        _utterance.Dispose();
    }

    // ------------------------------------------------------------------ helpers

    private static double Rms(byte[] pcm16)
    {
        var samples = pcm16.Length / 2;
        if (samples == 0) return 0;

        double sumSquares = 0;
        for (var i = 0; i < samples; i++)
        {
            var s = BitConverter.ToInt16(pcm16, i * 2) / 32768.0;
            sumSquares += s * s;
        }
        return Math.Sqrt(sumSquares / samples);
    }

    /// <summary>Wraps raw 16 kHz / 16-bit / mono PCM in a minimal WAV container.</summary>
    private static MemoryStream BuildWavStream(byte[] pcm)
    {
        var ms = new MemoryStream(44 + pcm.Length);
        using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8);
            w.Write(36 + pcm.Length);
            w.Write("WAVE"u8);
            w.Write("fmt "u8);
            w.Write(16);                       // PCM header size
            w.Write((short)1);                 // PCM format
            w.Write((short)1);                 // mono
            w.Write(SampleRate);
            w.Write(BytesPerSecond);           // byte rate
            w.Write((short)2);                 // block align
            w.Write((short)16);                // bits per sample
            w.Write("data"u8);
            w.Write(pcm.Length);
            w.Write(pcm);
        }
        ms.Position = 0;
        return ms;
    }

    /// <summary>
    /// Finds the model file, downloading a standard whisper.cpp ggml model
    /// (e.g. ggml-base.en.bin) from Hugging Face the first time it is needed.
    /// </summary>
    private static async Task<string> ResolveModelPathAsync(string nameOrPath, CancellationToken ct)
    {
        if (Path.IsPathRooted(nameOrPath))
        {
            if (!File.Exists(nameOrPath))
                throw new FileNotFoundException($"Whisper model file not found: {nameOrPath}");
            return nameOrPath;
        }

        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AskAnythingAI", "models");
        Directory.CreateDirectory(dir);

        var path = Path.Combine(dir, nameOrPath);
        if (File.Exists(path)) return path;

        if (!nameOrPath.StartsWith("ggml-", StringComparison.OrdinalIgnoreCase) ||
            !nameOrPath.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
        {
            throw new FileNotFoundException(
                $"Whisper model '{nameOrPath}' not found in {dir}. Use a name like 'ggml-base.en.bin' " +
                "(downloaded automatically) or a full path to a model file.");
        }

        var url = $"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/{nameOrPath}";
        var tempPath = path + ".download";

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        await using (var source = await response.Content.ReadAsStreamAsync(ct))
        await using (var target = File.Create(tempPath))
        {
            await source.CopyToAsync(target, ct);
        }

        File.Move(tempPath, path, overwrite: true);
        return path;
    }

    private sealed record TranscribeJob(byte[] Pcm, bool IsFinal);
}
