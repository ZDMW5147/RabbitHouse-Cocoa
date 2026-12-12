namespace Cocoa.Core;

public sealed class ControlRequest
{
    public string Command { get; set; } = "snapshot";
    public PetSettings? Settings { get; set; }
    public ActionKind Action { get; set; }
    public string Value { get; set; } = "";
}
public sealed class ScreenInfo
{
    public string Device { get; set; } = "";
    public string Label { get; set; } = "";
}
public sealed record OutfitInfo(string Id, string Label);

public sealed class PetSnapshot
{
    public PetSettings Settings { get; set; } = new();
    public InternalState State { get; set; } = new();
    public ActionKind Action { get; set; }
    public string Reason { get; set; } = "";
    public bool Paused { get; set; }
    public bool Hidden { get; set; }
    public bool FullscreenHidden { get; set; }
    public bool Dizzy { get; set; }
    public int Frames { get; set; }
    public IReadOnlyList<OutfitInfo> Outfits { get; set; } = [];
    public List<ScreenInfo> Screens { get; set; } = [];
    public List<PetEvent> Events { get; set; } = [];
    public string? Error { get; set; }
}
