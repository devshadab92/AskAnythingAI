using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AskAnythingAI.Core.Audio;

/// <summary>
/// Converts captured audio (typically 32-bit float, device-native sample rate,
/// stereo) down to 16-bit PCM mono at a target sample rate - what streaming STT
/// APIs like Deepgram expect. Feed frames in as they're captured; call Process()
/// per frame and forward whatever bytes come back to the STT client.
/// </summary>
public sealed class AudioResampler
{
    private readonly BufferedWaveProvider _inputBuffer;
    private readonly IWaveProvider _outputProvider;
    private readonly byte[] _scratch;

    public WaveFormat OutputFormat { get; }

    public AudioResampler(WaveFormat sourceFormat, int targetSampleRate = 16000, int targetChannels = 1)
    {
        _inputBuffer = new BufferedWaveProvider(sourceFormat)
        {
            DiscardOnBufferOverflow = true,
            BufferDuration = TimeSpan.FromSeconds(5),
            // Don't pad with silence when we ask for more than is currently buffered -
            // that would otherwise inject continuous silence between real frames.
            ReadFully = false
        };

        ISampleProvider sample = _inputBuffer.ToSampleProvider();

        if (sample.WaveFormat.Channels > 1 && targetChannels == 1)
        {
            sample = new StereoToMonoSampleProvider(sample) { LeftVolume = 0.5f, RightVolume = 0.5f };
        }

        if (sample.WaveFormat.SampleRate != targetSampleRate)
        {
            sample = new WdlResamplingSampleProvider(sample, targetSampleRate);
        }

        _outputProvider = new SampleToWaveProvider16(sample);
        OutputFormat = _outputProvider.WaveFormat;
        _scratch = new byte[targetSampleRate * targetChannels * 2]; // ~1s scratch buffer
    }

    /// <summary>Feed source-format bytes in, get 16-bit PCM bytes at the target rate out.</summary>
    public byte[] Process(byte[] buffer, int bytesRecorded)
    {
        _inputBuffer.AddSamples(buffer, 0, bytesRecorded);

        using var ms = new MemoryStream();
        int bytesRead;
        while ((bytesRead = _outputProvider.Read(_scratch, 0, _scratch.Length)) > 0)
        {
            ms.Write(_scratch, 0, bytesRead);
        }
        return ms.ToArray();
    }
}
