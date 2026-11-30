#pragma warning disable CS0618, CA1416 // classic NAudio WASAPI API is still fully functional; app is Windows-only
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace LiLO.Core.Audio;

public enum AudioSourceKind { Loopback, Microphone, Application }
public sealed record AudioDeviceChoice(string Id, string Name);

/// <summary>Captures Windows loopback (everything you hear) or the default microphone via WASAPI.</summary>
public sealed class NAudioSource : IAudioSource
{
    private readonly AudioSourceKind _kind;
    private readonly string _deviceId;

    public NAudioSource(AudioSourceKind kind, string deviceId = "")
    {
        if (kind == AudioSourceKind.Application) throw new ArgumentException("Anwendungs-Audio benötigt ProcessLoopbackSource.", nameof(kind));
        _kind = kind;
        _deviceId = deviceId;
    }

    public static IReadOnlyList<AudioDeviceChoice> ListDevices(AudioSourceKind kind)
    {
        if (kind == AudioSourceKind.Application) return [];
        using var enumerator = new MMDeviceEnumerator();
        using var devices = enumerator.EnumerateAudioEndPoints(kind == AudioSourceKind.Loopback ? DataFlow.Render : DataFlow.Capture, DeviceState.Active);
        return devices.Select(d => new AudioDeviceChoice(d.ID, d.FriendlyName)).ToList();
    }

    public string Name => _kind == AudioSourceKind.Loopback ? "Windows-Wiedergabe (Loopback)" : "Mikrofon";

    public async Task RunAsync(Func<AudioFrame, ValueTask> onFrame, CancellationToken ct)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = string.IsNullOrEmpty(_deviceId)
            ? enumerator.GetDefaultAudioEndpoint(_kind == AudioSourceKind.Loopback ? DataFlow.Render : DataFlow.Capture, Role.Multimedia)
            : enumerator.GetDevice(_deviceId);
        if (device.State != DeviceState.Active) throw new InvalidOperationException("Das ausgewählte Audiogerät ist nicht aktiv.");
        using var capture = _kind == AudioSourceKind.Loopback ? new WasapiLoopbackCapture(device) : (IWaveIn)new WasapiCapture(device);
        var format = capture.WaveFormat;
        ValidateFormat(format);
        var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        capture.DataAvailable += (_, e) =>
        {
            var mono = ToMono(e.Buffer, e.BytesRecorded, format);
            if (mono.Length > 0) _ = onFrame(new AudioFrame(mono, format.SampleRate));
        };
        capture.RecordingStopped += (_, e) =>
        {
            if (e.Exception is not null) failure.TrySetException(e.Exception); else failure.TrySetResult();
        };

        capture.StartRecording();
        try
        {
            await Task.WhenAny(failure.Task, Task.Delay(Timeout.Infinite, ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await failure.Task.ConfigureAwait(false);
        }
        finally
        {
            try { capture.StopRecording(); } catch (Exception) { }
        }
    }

    internal static float[] ToMono(byte[] buffer, int bytes, WaveFormat format)
    {
        var encoding = EncodingOf(format);
        var channels = Math.Max(1, format.Channels);
        var bytesPerSample = format.BitsPerSample / 8;
        var frames = bytes / (bytesPerSample * channels);
        var result = new float[frames];
        for (var f = 0; f < frames; f++)
        {
            float sum = 0;
            for (var c = 0; c < channels; c++)
            {
                var offset = (f * channels + c) * bytesPerSample;
                sum += encoding == WaveFormatEncoding.IeeeFloat
                    ? BitConverter.ToSingle(buffer, offset)
                    : bytesPerSample switch
                    {
                        2 => BitConverter.ToInt16(buffer, offset) / 32768f,
                        3 => ((buffer[offset] | buffer[offset + 1] << 8 | buffer[offset + 2] << 16) << 8 >> 8) / 8388608f,
                        4 => BitConverter.ToInt32(buffer, offset) / 2147483648f,
                        _ => throw new InvalidOperationException("Nicht unterstütztes Audioformat."),
                    };
            }

            result[f] = sum / channels;
        }
        return result;
    }

    private static WaveFormatEncoding EncodingOf(WaveFormat format)
    {
        if (format is not WaveFormatExtensible extensible) return format.Encoding;
        if (extensible.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71")) return WaveFormatEncoding.IeeeFloat;
        if (extensible.SubFormat == new Guid("00000001-0000-0010-8000-00aa00389b71")) return WaveFormatEncoding.Pcm;
        return format.Encoding;
    }

    private static void ValidateFormat(WaveFormat format)
    {
        var encoding = EncodingOf(format);
        if ((encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
            || (encoding == WaveFormatEncoding.Pcm && format.BitsPerSample is 16 or 24 or 32)) return;
        throw new NotSupportedException($"Nicht unterstütztes Audioformat: {format.Encoding}, {format.BitsPerSample} Bit.");
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
