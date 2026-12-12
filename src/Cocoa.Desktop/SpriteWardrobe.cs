using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Cocoa.Core;

namespace Cocoa.Desktop;

internal sealed class SpriteWardrobe(string root)
{
    private static readonly OutfitInfo[] KnownOutfits =
    [
        new(PetSettings.DefaultOutfitId, "Rabbit House"),
        new("school", "校服"),
        new("clockwork-rabbit", "CLOCKWORK RABBIT"),
        new("clockwork-rabbit-summer", "CLOCKWORK RABBIT 夏装"),
        new("maid-by-rabbits", "Maid by Rabbits"),
        new("christmas", "圣诞"),
        new("catgirl", "猫娘"),
        new("magic-academy", "魔法学院"),
        new("detective", "侦探"),
        new("regene-play-rabbits", "Regene Play Rabbits"),
        new("swordswoman", "剑士"),
        new("idol", "偶像"),
        new("swimwear", "比基尼"),
    ];

    private readonly SpriteCatalog.Layout _layout = new(root);
    private readonly string _spriteDirectory = Path.Combine(root, "assets", "sprites");
    private readonly List<OutfitInfo> _available = [];
    private IReadOnlyDictionary<string, BodyBounds>? _bodyBounds;

    internal IReadOnlyList<OutfitInfo> Available => _available;

    internal SpriteCatalog OpenInitial(PetSettings settings)
    {
        IReadOnlyDictionary<string, BodyBounds>? computerReference = null;
        try
        {
            computerReference = _layout.OpenComputerHitReference(Path.Combine(_spriteDirectory, "hit-reference"));
        }
        catch (Exception ex) when (IsAssetError(ex))
        {
            Program.Log($"桌前互动区域参考无法载入：{ex.Message}");
        }
        var baseline = _layout.Open(_spriteDirectory, computerReference);
        _bodyBounds = baseline.Frames.ToDictionary(frame => frame.Id, frame => frame.GetBodyBounds());

        _available.Clear();
        _available.Add(KnownOutfits[0]);
        SpriteCatalog initial = baseline;
        foreach (var outfit in KnownOutfits.Skip(1))
        {
            string directory = OutfitDirectory(outfit.Id);
            if (!_layout.HasAllSheets(directory)) continue;
            try
            {
                if (outfit.Id == settings.OutfitId)
                    initial = _layout.Open(directory, _bodyBounds);
                else
                    _layout.Validate(directory);
                _available.Add(outfit);
            }
            catch (Exception ex) when (IsAssetError(ex))
            {
                Program.Log($"服装资源无效（{outfit.Id}）：{ex.Message}");
            }
        }
        if (!_available.Any(outfit => outfit.Id == settings.OutfitId))
            settings.OutfitId = PetSettings.DefaultOutfitId;
        return initial;
    }

    internal SpriteCatalog? TryOpen(string outfitId)
    {
        var outfit = _available.Find(outfit => outfit.Id == outfitId);
        if (outfit is null) return null;
        try
        {
            string directory = outfitId == PetSettings.DefaultOutfitId ? _spriteDirectory : OutfitDirectory(outfitId);
            return _layout.Open(directory, _bodyBounds);
        }
        catch (Exception ex) when (IsAssetError(ex))
        {
            if (outfitId != PetSettings.DefaultOutfitId) _available.Remove(outfit);
            Program.Log($"服装加载失败（{outfitId}）：{ex.Message}");
            return null;
        }
    }

    private string OutfitDirectory(string id) => Path.Combine(_spriteDirectory, "outfits", id);

    private static bool IsAssetError(Exception ex) => ex is IOException or UnauthorizedAccessException or
        InvalidDataException or FormatException or NotSupportedException or COMException or OverflowException or System.Text.Json.JsonException;
}
