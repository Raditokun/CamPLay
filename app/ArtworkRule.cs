using System.IO;
using System.Text.Json.Serialization;

namespace Camplay;

internal enum ArtworkTrigger { Microphone, Keyboard, Mouse }

[Flags]
internal enum ShortcutModifiers { None = 0, Alt = 1, Control = 2, Shift = 4, Windows = 8 }

internal readonly record struct ArtworkButton(bool Mouse, int Code);

internal sealed class ArtworkRule
{
    public const int MinThreshold = -80;
    public const int MaxThreshold = 0;
    public const int MaxNameLength = 60;
    public string ImagePath { get; set; } = "";
    public string? Label { get; set; }
    public ArtworkTrigger Trigger { get; set; }
    public int Threshold { get; set; } = -30;
    public int Code { get; set; }
    public ShortcutModifiers Modifiers { get; set; }
    public bool Toggle { get; set; }

    [JsonIgnore] public string Name => Label ?? Path.GetFileNameWithoutExtension(ImagePath);
    [JsonIgnore] public ArtworkButton Button => new(Trigger == ArtworkTrigger.Mouse, Code);

    public bool Normalize()
    {
        if (string.IsNullOrWhiteSpace(ImagePath) || !Enum.IsDefined(Trigger)) return false;
        Label = CleanName(Label);
        Threshold = Math.Clamp(Threshold, MinThreshold, MaxThreshold);
        Modifiers &= ShortcutModifiers.Alt | ShortcutModifiers.Control | ShortcutModifiers.Shift | ShortcutModifiers.Windows;
        if (Trigger == ArtworkTrigger.Mouse) Modifiers = ShortcutModifiers.None;
        return Trigger switch
        {
            ArtworkTrigger.Microphone => true,
            ArtworkTrigger.Keyboard => Code is >= 0x08 and <= 0xFE && !IsModifierKey(Code),
            ArtworkTrigger.Mouse => Code is 1 or 2 or 4 or 5 or 6,
            _ => false
        };
    }

    public static string? CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var trimmed = name.Trim();
        return trimmed.Length <= MaxNameLength ? trimmed : trimmed[..MaxNameLength].TrimEnd();
    }

    public static bool IsModifierKey(int code) => code is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5;
}

internal readonly record struct ManualArtwork(int Index, ArtworkButton Button, ShortcutModifiers Modifiers, bool Toggle);

internal sealed class ManualArtworkSelector
{
    private ILookup<ArtworkButton, ManualArtwork> bindings = Array.Empty<ManualArtwork>().ToLookup(binding => binding.Button);
    private readonly HashSet<ArtworkButton> down = [];
    private readonly List<ManualArtwork> held = [];
    private ManualArtwork? toggle;

    public void Configure(IEnumerable<ManualArtwork> items)
    {
        bindings = items.ToLookup(binding => binding.Button);
        Reset();
    }

    public void Reset()
    {
        down.Clear();
        held.Clear();
        toggle = null;
    }

    public void Input(ArtworkButton button, bool pressed, ShortcutModifiers modifiers)
    {
        if (!bindings.Contains(button)) return;
        if (!pressed)
        {
            down.Remove(button);
            held.RemoveAll(binding => binding.Button == button);
            return;
        }
        // Auto-repeat must not trigger a toggle again while the key is down.
        if (!down.Add(button)) return;
        foreach (var binding in bindings[button])
        {
            if (!button.Mouse && binding.Modifiers != modifiers) continue;
            if (binding.Toggle) toggle = toggle == binding ? null : binding;
            else held.Add(binding);
            break;
        }
    }

    public int? Active(ShortcutModifiers modifiers)
    {
        held.RemoveAll(binding => !binding.Button.Mouse && (binding.Modifiers & modifiers) != binding.Modifiers);
        return held.Count > 0 ? held[^1].Index : toggle?.Index;
    }
}
