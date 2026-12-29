using System.Diagnostics;
using System.IO.Pipes;
using ThixShred.Core.Models;

namespace ThixShred.Core.Wiping;

/// <summary>Starts this program once more with administrator rights as the helper process, and gives the pipe to it.</summary>
internal static class ElevatedHelper
{
    /// <summary>The time the person has to confirm UAC or type the password.</summary>
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromMinutes(3);

    /// <summary>Tests and the demo serve the pipe themselves, with disks that do not exist.</summary>
    internal static Action<Stream>? ServeForTests { get; set; }

    /// <summary>Tests: the person says no to the rights (true) – asked before <see cref="ServeForTests"/>.</summary>
    internal static Func<bool>? DeclineForTests { get; set; }

    public static async Task<Stream> StartAsync(CancellationToken cancellationToken)
    {
        var pipeName = OperatingSystem.IsWindows() ? $"thixshred-{Guid.NewGuid():N}" : Path.Combine("/tmp", $"thixshred-{Guid.NewGuid():N}");
        var options = PipeOptions.Asynchronous | (OperatingSystem.IsWindows() ? PipeOptions.CurrentUserOnly : PipeOptions.None);
        var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, options, 1 << 20, 1 << 16);
        try
        {
            if (DeclineForTests?.Invoke() == true)
            {
                throw new System.ComponentModel.Win32Exception(1223);
            }

            if (ServeForTests is { } serve)
            {
                var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                new Thread(() =>
                {
                    using (pipe)
                    {
                        pipe.Connect(10_000);
                        serve(pipe);
                    }
                }) { IsBackground = true, Name = "ThixShred simulated wiper" }.Start();
                await server.WaitForConnectionAsync(cancellationToken);
                return server;
            }

            using var starter = Start(pipeName);
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            waiting.CancelAfter(ConfirmTimeout);
            var connect = server.WaitForConnectionAsync(waiting.Token);
            var exit = starter is null ? Task.Delay(Timeout.Infinite, waiting.Token) : starter.WaitForExitAsync(waiting.Token);
            if (await Task.WhenAny(connect, exit) != connect || !connect.IsCompletedSuccessfully)
            {
                await waiting.CancelAsync();
                cancellationToken.ThrowIfCancellationRequested();
                throw new BusinessException(WithoutRights);
            }

            return server;
        }
        catch (Exception exception)
        {
            await server.DisposeAsync();
            if (exception is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 })
            {
                throw new BusinessException(WithoutRights);
            }

            throw;
        }
    }

    private static string WithoutRights => T("Ohne Administratorrechte kann ThixShred keine Platte löschen. Es wurde nichts verändert.",
        "Without administrator rights ThixShred cannot erase a disk. Nothing was changed.");

    /// <summary>Windows asks (UAC), macOS and Linux want the password. Throws Win32Exception 1223 when declined.</summary>
    private static Process? Start(string pipeName)
    {
        var program = Environment.ProcessPath ?? throw new InvalidOperationException("The program path is unknown.");
        if (OperatingSystem.IsWindows())
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            // a development run with "dotnet ThixShred.dll": then the dll is the first argument
            if (Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "ThixShred.dll"));
            }

            start.ArgumentList.Add(WiperHost.Argument);
            start.ArgumentList.Add(pipeName);
            return Process.Start(start);
        }

        if (OperatingSystem.IsLinux())
        {
            return Infrastructure.Disks.LinuxDisks.StartAsRoot(WiperHost.Argument, pipeName);
        }

        var prompt = T("ThixShred möchte Platten löschen.", "ThixShred wants to erase disks.");
        var command = $"{ShellQuote(program)} {ShellQuote(WiperHost.Argument)} {ShellQuote(pipeName)} >/dev/null 2>&1";
        var script = $"do shell script \"{AppleScriptEscape(command)}\" with prompt \"{AppleScriptEscape(prompt)}\" with administrator privileges";
        var osascript = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        osascript.ArgumentList.Add("-e");
        osascript.ArgumentList.Add(script);
        return Process.Start(osascript);
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static string AppleScriptEscape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}
