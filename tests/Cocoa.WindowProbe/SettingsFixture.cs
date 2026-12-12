using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Cocoa.Core;

internal sealed class SettingsFixture : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(SettingsStore.JsonOptions) { WriteIndented = false };
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _server;

    public SettingsFixture(string pipeName) => _server = Task.Run(() => Serve(pipeName, _stop.Token));

    private static async Task Serve(string pipeName, CancellationToken stop)
    {
        var snapshot = new PetSnapshot
        {
            Settings = new PetSettings { Mode = BehaviorMode.Quiet, Theme = ThemePreference.Dark, Bubbles = false },
            Action = ActionKind.Idle,
            Reason = "刚来到了你的桌面",
            Screens = Screen.AllScreens.Select(screen => new ScreenInfo
            {
                Device = screen.DeviceName,
                Label = $"屏幕 · {screen.Bounds.Width} × {screen.Bounds.Height}" + (screen.Primary ? " 主屏幕" : "")
            }).ToList(),
            Events = [new PetEvent(0, ActionKind.Idle, "刚来到了你的桌面")]
        };

        while (!stop.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.WaitForConnectionAsync(stop);
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            var line = await reader.ReadLineAsync(stop);
            if (line is null || JsonSerializer.Deserialize<ControlRequest>(line, Json) is not { } request) continue;

            switch (request.Command)
            {
                case "update" when request.Settings is not null:
                    snapshot.Settings = request.Settings;
                    break;
                case "hide":
                    snapshot.Hidden = true;
                    break;
                case "pause":
                    snapshot.Paused = !snapshot.Paused;
                    break;
                case "home":
                    snapshot.Hidden = snapshot.Paused = false;
                    break;
            }

            await writer.WriteLineAsync(JsonSerializer.Serialize(snapshot, Json).AsMemory(), stop);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _server.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        finally { _stop.Dispose(); }
    }
}
