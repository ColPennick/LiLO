using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LiLO.App.Services;

internal static class SingleInstanceActivation
{
    private const string PipeName = "LiLO.SingleInstance.Activation";

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AllowSetForegroundWindow(uint processId);

    public static async Task RequestAsync(CancellationToken ct)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(ct);
        if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var processId))
            AllowSetForegroundWindow(processId);
        await pipe.WriteAsync(new byte[] { 1 }, ct);
        var response = new byte[1];
        if (await pipe.ReadAsync(response, ct) != 1 || response[0] != 1)
            throw new IOException("Die laufende Instanz hat die Aktivierung nicht bestätigt.");
    }

    public static async Task ListenAsync(Func<Task> activate, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct);
                var request = new byte[1];
                if (await pipe.ReadAsync(request, ct) != 1 || request[0] != 1) continue;
                await activate();
                await pipe.WriteAsync(new byte[] { 1 }, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (IOException ex) { ErrorLog.Write(ex); }
        }
    }
}
