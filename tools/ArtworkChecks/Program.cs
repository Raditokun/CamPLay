using System.Text.Json;
using Camplay;

static void Expect<T>(T expected, T actual, string check)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"{check}: expected {expected}, got {actual}.");
}

var voice = new VoiceGate();
voice.Configure([new(1, -43), new(2, -18), new(3, -30), new(4, -10)]);
Expect(0, voice.Update(-65, 0, 100), "Quiet selects idle");
Expect(1, voice.Update(-43, 20, 100), "Starter talking threshold");
Expect(3, voice.Update(-25, 40, 100), "Custom threshold outranks talking");
Expect(2, voice.Update(-15, 60, 100), "Loud outranks a lower custom threshold");
Expect(4, voice.Update(-8, 80, 100), "Highest reached threshold wins");
Expect(4, voice.Update(-12, 170, 100), "Hysteresis keeps a pose near its threshold");
Expect(4, voice.Update(-26, 220, 100), "Release hold prevents flicker");
Expect(3, voice.Update(-26, 280, 100), "Release drops to current lower threshold");
Expect(1, voice.Update(-40, 400, 100), "Drops through the starter threshold");
Expect(0, voice.Update(-85, 520, 100), "Returns to idle");
voice.Configure([new(7, -18), new(2, -18)]);
Expect(7, voice.Update(-17, 600, 0), "Equal thresholds use configured priority");

var f5 = new ArtworkButton(false, 0x74);
var f6 = new ArtworkButton(false, 0x75);
var left = new ArtworkButton(true, 1);
var right = new ArtworkButton(true, 2);
var z = new ArtworkButton(false, 0x5A);
var manual = new ManualArtworkSelector();
const ShortcutModifiers none = ShortcutModifiers.None;
const ShortcutModifiers control = ShortcutModifiers.Control;
manual.Configure([new(3, f5, none, true), new(4, f6, none, true), new(5, left, none, false),
    new(6, right, none, false), new(7, z, control, false)]);
manual.Input(f5, true, none);
manual.Input(f5, true, none);
Expect<int?>(3, manual.Active(none), "Repeated F5 held down toggles once");
manual.Input(f5, false, none);
manual.Input(left, true, none);
manual.Input(right, true, none);
Expect<int?>(6, manual.Active(none), "Most recent held button overrides other holds and toggle");
manual.Input(right, false, none);
Expect<int?>(5, manual.Active(none), "Release restores the earlier held button");
manual.Input(left, false, none);
Expect<int?>(3, manual.Active(none), "Release restores the toggle");
manual.Input(f5, true, none);
Expect<int?>(null, manual.Active(none), "Second F5 press restores the mic layer");
manual.Input(f5, false, none);
manual.Input(f5, true, control);
Expect<int?>(null, manual.Active(none), "Ctrl+F5 does not fire bare F5");
manual.Input(f5, false, control);
manual.Input(z, true, control);
Expect<int?>(7, manual.Active(control), "Keyboard chord activates a hold");
Expect<int?>(null, manual.Active(none), "Releasing a modifier ends a chord hold");
manual.Input(f5, true, none);
manual.Input(f6, true, none);
Expect<int?>(4, manual.Active(none), "A new toggle replaces the previous one");
manual.Reset();
Expect<int?>(null, manual.Active(none), "Reset clears manual poses");

var legacy = Settings.FromJson("""{"Images":["idle.png","talk.png","loud.png"],"Talk":-48,"Loud":-12}""");
Expect("talk.png", legacy.Images[1], "Load existing artwork paths");
Expect("Idle", legacy.StarterName(0), "Legacy starter labels keep their default names");
Expect(-48d, legacy.Talk, "Load existing talk threshold");
Expect(-12d, legacy.Loud, "Load existing loud threshold");
Expect(0, legacy.CustomArtwork.Count, "Legacy settings start with no custom bindings");
legacy.CustomArtwork.Add(new() { ImagePath = "wave.png", Trigger = ArtworkTrigger.Keyboard, Code = 0x74, Toggle = true });
legacy.StarterNames[1] = "  Speaking  ";
var reloaded = Settings.FromJson(JsonSerializer.Serialize(legacy));
Expect("idle.png", reloaded.Images[0], "Keep starter entries when saving custom settings");
Expect(true, reloaded.CustomArtwork.Single().Toggle, "Restore toggle behavior");
Expect(f5, reloaded.CustomArtwork.Single().Button, "Restore saved key binding");
Expect("wave", reloaded.CustomArtwork.Single().Name, "Old custom artwork keeps its filename label");
Expect("Speaking", reloaded.StarterName(1), "Persist a renamed starter label");
Expect("talk.png", reloaded.Images[1], "Renaming the starter keeps its original file");
reloaded.CustomArtwork.Single().Label = "Wave hello";
var renamed = Settings.FromJson(JsonSerializer.Serialize(reloaded)).CustomArtwork.Single();
Expect("Wave hello", renamed.Name, "Persist a custom artwork name");
Expect("wave.png", renamed.ImagePath, "Renaming custom artwork keeps its original file");

var workspace = new OutputWorkspace { Tabs = [new() { Settings = legacy }] };
var extra = workspace.Add();
Expect("Camplay 2", extra.DeviceName, "Numbered second device");
Expect(true, OutputTab.IsOutputId(extra.Id), "Generated GUID belongs to Camplay's output namespace");
Expect(false, workspace.Tabs[0].Id == extra.Id, "Independent camera identity");
extra.Name = "Webcam view";
extra.Settings.Mode = "Webcam";
extra.Settings.Webcam.Size = 55;
workspace.Selected = extra.Id;
var outputs = OutputWorkspace.FromJson(JsonSerializer.Serialize(workspace));
Expect(OutputTab.FirstId, outputs.Tabs[0].Id, "Keep legacy device identity");
Expect("Camplay Virtual Camera", outputs.Tabs[0].DeviceName, "Keep the existing OBS device name");
Expect("idle.png", outputs.Tabs[0].Settings.Images[0], "Preserve old artwork in first tab");
Expect("Avatar", outputs.Tabs[0].Settings.Mode, "Original mode stays independent");
Expect(55d, outputs.Tabs[1].Settings.Webcam.Size, "Separate framing saved for the new tab");
Expect("Webcam view", outputs.Tabs[1].Name, "Restore renamed tab label");
Expect("Camplay 2", outputs.Tabs[1].DeviceName, "Rename never changes the OBS device");
Expect(extra.Id, outputs.Selected, "Restore the selected output");
outputs.Tabs.RemoveAt(1);
Expect("Camplay 3", outputs.Add().DeviceName, "Removed device numbers are not reused");
Console.WriteLine("PASS: artwork triggers, legacy settings compatibility, and independent output tabs.");
