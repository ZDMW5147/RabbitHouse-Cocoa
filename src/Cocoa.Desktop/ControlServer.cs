using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cocoa.Core;

namespace Cocoa.Desktop;

internal sealed class ControlServer : IDisposable
{
    private readonly PetWindow _pet;
    private readonly CancellationTokenSource _stop = new();
    public string PipeName { get; } = "CocoaRabbitHouse-" + Environment.ProcessId;
    private static readonly JsonSerializerOptions Options = new(SettingsStore.JsonOptions) { WriteIndented = false };
    public ControlServer(PetWindow pet) { _pet = pet; _ = Run(); }
    private async Task Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token); timeout.CancelAfter(3000);
                var line = await reader.ReadLineAsync(timeout.Token);
                if (line == null || line.Length > 32768) continue;
                var request = JsonSerializer.Deserialize<ControlRequest>(line, Options) ?? new();
                var response = await _pet.Dispatcher.InvokeAsync(() => Handle(request));
                var snapshot = await response;
                await writer.WriteLineAsync(JsonSerializer.Serialize(snapshot, Options));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            { Program.Log("设置通信：" + ex.Message); }
        }
    }
    private async Task<PetSnapshot> Handle(ControlRequest request)
    {
        string? outfitError = null;
        switch (request.Command)
        {
            case "update" when request.Settings is { } incoming:
                incoming.Validate(); var s = _pet.Settings;
                s.Mode=incoming.Mode; s.Theme=incoming.Theme; s.Backdrop=incoming.Backdrop;
                s.Activity=incoming.Activity; s.Scale=incoming.Scale;
                s.Bubbles=incoming.Bubbles; s.Topmost=incoming.Topmost; s.Tickling=incoming.Tickling; s.Tripping=incoming.Tripping;
                s.ChaseCursor=incoming.ChaseCursor; s.EdgePeeking=incoming.EdgePeeking; s.HideOnFullscreen=incoming.HideOnFullscreen;
                s.StartWithWindows=incoming.StartWithWindows; s.RememberPosition=incoming.RememberPosition;
                _pet.ApplySettings(); break;
            case "outfit" when request.Value != _pet.Settings.OutfitId:
                var next = await Task.Run(() => _pet.Wardrobe.TryOpen(request.Value));
                outfitError = _pet.ChangeOutfit(request.Value, next);
                break;
            case "screen":
                var screen=System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s=>s.DeviceName==request.Value);
                if(screen!=null)_pet.SelectScreen(screen); break;
            case "food-coffee": _pet.Engine.Feed(true); break;
            case "food-bread": _pet.Engine.Feed(false); break;
            case "peek-left": _pet.Engine.BeginPeek(EdgeSide.Left); break;
            case "peek-right": _pet.Engine.BeginPeek(EdgeSide.Right); break;
            case "peek-bottom": _pet.Engine.BeginPeek(EdgeSide.Bottom); break;
            case "home": _pet.RestoreHome(); break;
            case "pause": _pet.TogglePause(); break;
            case "hide": _pet.ToggleHidden(); break;
            case "settings": _pet.OpenSettings(); break;
            case "exit": _ = _pet.Dispatcher.BeginInvoke(new System.Action(_pet.Close)); break;
            case "action" when Enum.IsDefined(request.Action): _pet.Engine.Force(request.Action); break;
        }
        return new PetSnapshot
        {
            Settings=_pet.Settings, State=_pet.Engine.State, Action=_pet.Engine.Action, Reason=_pet.Engine.Reason,
            Paused=_pet.Engine.Paused, Hidden=_pet.UserHidden, FullscreenHidden=_pet.FullscreenHidden,
            Dizzy=_pet.Engine.IsDizzy, Frames=_pet.Catalog.FrameCount,
            Outfits=_pet.Wardrobe.Available.ToArray(),
            Screens=System.Windows.Forms.Screen.AllScreens.Select((s,i)=>new ScreenInfo { Device=s.DeviceName,Label=$"屏幕 {i+1}  ·  {s.Bounds.Width} × {s.Bounds.Height}{(s.Primary?"  主屏幕":"")}" }).ToList(),
            Events=_pet.Engine.Events.TakeLast(6).Reverse().ToList(),
            Error=request.Command == "outfit" ? outfitError : _pet.Store.LastWarning
        };
    }
    public void Dispose() { _stop.Cancel(); _stop.Dispose(); }
}
