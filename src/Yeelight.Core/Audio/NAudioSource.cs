#pragma warning disable CS0618, CA1416 // classic NAudio WASAPI API is still fully functional; app is Windows-only
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Yeelight.Core.Audio;

public enum AudioSourceKind { Loopback, Microphone, Application }

/// <summary>Captures Windows loopback (everything you hear) or the default microphone via WASAPI.</summary>
public sealed class NAudioSource : IAudioSource
{
    private readonly AudioSourceKind _kind;

    public NAudioSource(AudioSourceKind kind) => _kind = kind;

    public string Name => _kind == AudioSourceKind.Loopback ? "Windows-Wiedergabe (Loopback)" : "Mikrofon";

    public async Task RunAsync(Func<AudioFrame, ValueTask> onFrame, CancellationToken ct)
    {
        using var capture = _kind == AudioSourceKind.Loopback ? new WasapiLoopbackCapture() : (IWaveIn)new WasapiCapture();
        var format = capture.WaveFormat;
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
                sum += format.Encoding == WaveFormatEncoding.IeeeFloat && bytesPerSample == 4
                    ? BitConverter.ToSingle(buffer, offset)
                    : bytesPerSample == 2 ? BitConverter.ToInt16(buffer, offset) / 32768f : 0;
            }
            result[f] = sum / channels;
        }
        return result;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
