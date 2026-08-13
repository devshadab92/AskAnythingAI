using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AskAnythingAI.Core.Audio;

/// <summary>A selectable playback device, for populating a device-picker dropdown.</summary>
public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault);

/// <summary>
/// Captures a chosen playback device's output via WASAPI loopback - this is how
/// you "hear" the other side of a call without touching the mic feed. Defaults
/// to the current default playback device if none is specified.
/// </summary>
public sealed class WasapiLoopbackCaptureService : IAudioCaptureService
{
    private readonly WasapiLoopbackCapture _capture;
    private readonly MMDevice _device;
    private bool _disposed;

    public event EventHandler<AudioFrameCapturedEventArgs>? FrameCaptured;

    public bool IsCapturing { get; private set; }

    /// <param name="deviceId">
    /// An MMDevice.ID as returned by <see cref="ListRenderDevices"/>. Null or empty
    /// uses the current default playback device.
    /// </param>
    public WasapiLoopbackCaptureService(string? deviceId = null)
    {
        using var enumerator = new MMDeviceEnumerator();
        _device = string.IsNullOrEmpty(deviceId)
            ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
            : enumerator.GetDevice(deviceId);

        _capture = new WasapiLoopbackCapture(_device);
        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += (_, _) => IsCapturing = false;
    }

    /// <summary>Lists active playback (render) devices for a device-selection dropdown.</summary>
    public static IReadOnlyList<AudioDeviceInfo> ListRenderDevices()
    {
        using var enumerator = new MMDeviceEnumerator();
        using var defaultDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var defaultId = defaultDevice.ID;

        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        return devices
            .Select(d => new AudioDeviceInfo(d.ID, d.FriendlyName, d.ID == defaultId))
            .ToList();
    }

    public void Start()
    {
        if (IsCapturing) return;
        _capture.StartRecording();
        IsCapturing = true;
    }

    public void Stop()
    {
        if (!IsCapturing) return;
        _capture.StopRecording();
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded == 0) return;

        FrameCaptured?.Invoke(this, new AudioFrameCapturedEventArgs
        {
            Buffer = e.Buffer,
            BytesRecorded = e.BytesRecorded,
            SourceFormat = _capture.WaveFormat
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _capture.Dispose();
        _device.Dispose();
    }
}
