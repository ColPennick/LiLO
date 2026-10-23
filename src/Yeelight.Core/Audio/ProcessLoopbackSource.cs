#pragma warning disable CA1416 // Windows-only by design
using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Yeelight.Core.Audio;

/// <summary>An application that currently has an audio session (as shown in the Windows volume mixer).</summary>
public sealed record AudioApplication(string ProcessName, string Display, bool Active);

public static class AudioApplications
{
    /// <summary>Lists applications with a render audio session; active ones first.</summary>
    public static IReadOnlyList<AudioApplication> List()
    {
        var result = new Dictionary<string, AudioApplication>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (device)
                {
                    var sessions = device.AudioSessionManager.Sessions;
                    for (var i = 0; i < sessions.Count; i++)
                    {
                        var session = sessions[i];
                        var pid = (int)session.GetProcessID;
                        if (pid == 0) continue; // system sounds
                        try
                        {
                            using var process = Process.GetProcessById(pid);
                            var name = process.ProcessName;
                            var title = string.IsNullOrWhiteSpace(session.DisplayName) ? name : $"{session.DisplayName} ({name})";
                            var active = session.State == AudioSessionState.AudioSessionStateActive;
                            if (!result.TryGetValue(name, out var existing) || (active && !existing.Active))
                                result[name] = new AudioApplication(name, title, active);
                        }
                        catch (ArgumentException) { }
                    }
                }
            }
        }
        catch (Exception) { }

        return result.Values.OrderByDescending(a => a.Active).ThenBy(a => a.ProcessName, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

/// <summary>
/// Captures the audio of a single application (including its child processes) via the Windows
/// process-loopback API (Windows 10 2004 / build 19041 or newer).
/// </summary>
public sealed class ProcessLoopbackSource : IAudioSource
{
    private const int SampleRate = 48000;
    private const int Channels = 2;
    private readonly string _processName;

    public ProcessLoopbackSource(string processName) => _processName = processName;

    public string Name => $"Anwendung: {_processName}";

    public async Task RunAsync(Func<AudioFrame, ValueTask> onFrame, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            throw new PlatformNotSupportedException("Anwendungs-Audio benötigt Windows 10 (Build 19041) oder neuer.");

        var pid = ResolveRootProcess(_processName)
            ?? throw new InvalidOperationException($"Anwendung „{_processName}“ läuft nicht.");

        await Task.Run(() => Capture(pid, onFrame, ct), CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Picks the oldest process of that name; capturing its tree includes helper processes (browsers, Electron apps).</summary>
    private static int? ResolveRootProcess(string name)
    {
        Process? best = null;
        foreach (var p in Process.GetProcessesByName(name))
        {
            DateTime start;
            try { start = p.StartTime; } catch (Exception) { p.Dispose(); continue; }
            if (best is null || start < best.StartTime) { best?.Dispose(); best = p; } else p.Dispose();
        }
        var id = best?.Id;
        best?.Dispose();
        return id;
    }

    private static void Capture(int pid, Func<AudioFrame, ValueTask> onFrame, CancellationToken ct)
    {
        var client = Activate(pid);
        var formatPtr = Marshal.AllocHGlobal(18);
        try
        {
            Marshal.WriteInt16(formatPtr, 0, 3); // WAVE_FORMAT_IEEE_FLOAT
            Marshal.WriteInt16(formatPtr, 2, Channels);
            Marshal.WriteInt32(formatPtr, 4, SampleRate);
            Marshal.WriteInt32(formatPtr, 8, SampleRate * Channels * 4);
            Marshal.WriteInt16(formatPtr, 12, Channels * 4);
            Marshal.WriteInt16(formatPtr, 14, 32);
            Marshal.WriteInt16(formatPtr, 16, 0);

            const uint flags = 0x00020000 | 0x00040000 | 0x80000000 | 0x08000000; // LOOPBACK | EVENTCALLBACK | AUTOCONVERTPCM | SRC_DEFAULT_QUALITY
            Check(client.Initialize(0, flags, 2_000_000, 0, formatPtr, IntPtr.Zero));

            using var evt = new AutoResetEvent(false);
            Check(client.SetEventHandle(evt.SafeWaitHandle.DangerousGetHandle()));
            var captureIid = typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref captureIid, out var captureObj));
            var capture = (IAudioCaptureClient)captureObj;

            Check(client.Start());
            try
            {
                var waits = new WaitHandle[] { evt, ct.WaitHandle };
                while (WaitHandle.WaitAny(waits, 500) != 1)
                {
                    if (!IsRunning(pid)) throw new InvalidOperationException("Die Anwendung wurde beendet.");
                    while (capture.GetNextPacketSize(out var packet) == 0 && packet > 0)
                    {
                        Check(capture.GetBuffer(out var data, out var frames, out var bufferFlags, out _, out _));
                        var mono = new float[frames];
                        if ((bufferFlags & 2) == 0) // AUDCLNT_BUFFERFLAGS_SILENT
                        {
                            var raw = new float[frames * Channels];
                            Marshal.Copy(data, raw, 0, raw.Length);
                            for (var i = 0; i < frames; i++) mono[i] = (raw[i * 2] + raw[i * 2 + 1]) * 0.5f;
                        }
                        Check(capture.ReleaseBuffer(frames));
                        if (frames > 0) _ = onFrame(new AudioFrame(mono, SampleRate));
                    }
                }
            }
            finally
            {
                client.Stop();
            }
        }
        finally
        {
            Marshal.FreeHGlobal(formatPtr);
            Marshal.ReleaseComObject(client);
        }
    }

    private static bool IsRunning(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    private static IAudioClient Activate(int pid)
    {
        var paramsPtr = Marshal.AllocHGlobal(12);
        var variantPtr = Marshal.AllocHGlobal(24);
        try
        {
            Marshal.WriteInt32(paramsPtr, 0, 1); // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
            Marshal.WriteInt32(paramsPtr, 4, pid);
            Marshal.WriteInt32(paramsPtr, 8, 0); // PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE
            for (var i = 0; i < 24; i += 8) Marshal.WriteInt64(variantPtr, i, 0);
            Marshal.WriteInt16(variantPtr, 0, 65); // VT_BLOB
            Marshal.WriteInt32(variantPtr, 8, 12);
            Marshal.WriteIntPtr(variantPtr, 16, paramsPtr);

            var handler = new CompletionHandler();
            var iid = typeof(IAudioClient).GUID;
            ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, variantPtr, handler, out var operation);
            if (!handler.Done.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Aktivierung des Anwendungs-Audios hat nicht geantwortet.");

            operation.GetActivateResult(out var hr, out var result);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            return (IAudioClient)result;
        }
        finally
        {
            Marshal.FreeHGlobal(variantPtr);
            Marshal.FreeHGlobal(paramsPtr);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath, ref Guid riid, IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler, out IActivateAudioInterfaceAsyncOperation operation);

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90")]
    private interface IAgileObject { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig] int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    [ClassInterface(ClassInterfaceType.None)]
    private sealed class CompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public ManualResetEventSlim Done { get; } = new(false);

        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
        {
            Done.Set();
            return 0;
        }
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint bufferFrames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
