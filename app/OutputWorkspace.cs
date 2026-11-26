using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Camplay;

internal sealed class OutputTab
{
    public static readonly Guid FirstId = new("f4a87aa9-065f-49ea-a557-ea0bae358344");
    public const int MaxNameLength = 40;
    public Guid Id { get; set; } = FirstId;
    public int Number { get; set; } = 1;
    public string Name { get; set; } = "Camplay 1";
    public Settings Settings { get; set; } = new();

    [JsonIgnore] public string DeviceName => DeviceNameFor(Number);
    public static string DeviceNameFor(int number) => number == 1 ? "Camplay Virtual Camera" : FormattableString.Invariant($"Camplay {number}");
    public static bool IsOutputId(Guid id) => id.ToString("N").StartsWith("f4a87aa9", StringComparison.Ordinal);

    public static Guid NewId()
    {
        var bytes = Guid.NewGuid().ToByteArray();
        Array.Copy(FirstId.ToByteArray(), bytes, 4);
        return new Guid(bytes);
    }
}

internal sealed class OutputWorkspace
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Camplay");
    private static readonly string FileName = Path.Combine(Folder, "outputs.json");
    public List<OutputTab> Tabs { get; set; } = [];
    public Guid Selected { get; set; } = OutputTab.FirstId;
    public int NextNumber { get; set; } = 2;
    public static string? LoadError { get; private set; }

    public static OutputWorkspace Load()
    {
        if (File.Exists(FileName))
        {
            try { return FromJson(File.ReadAllText(FileName)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                LoadError = "Could not read saved outputs. Camplay loaded the original setup.";
            }
        }
        var first = Settings.Load();
        LoadError ??= Settings.LoadError;
        return new() { Tabs = [new() { Settings = first }] };
    }

    internal static OutputWorkspace FromJson(string json)
    {
        var value = JsonSerializer.Deserialize<OutputWorkspace>(json) ?? new();
        var ids = new HashSet<Guid>();
        var numbers = new HashSet<int>();
        value.Tabs = (value.Tabs ?? []).Where(tab => tab != null && OutputTab.IsOutputId(tab.Id) &&
            (tab.Id == OutputTab.FirstId ? tab.Number == 1 : tab.Number is >= 2 and < int.MaxValue) &&
            ids.Add(tab.Id) && numbers.Add(tab.Number)).ToList();
        if (!value.Tabs.Any(tab => tab.Id == OutputTab.FirstId)) value.Tabs.Insert(0, new());
        foreach (var tab in value.Tabs)
        {
            tab.Name = string.IsNullOrWhiteSpace(tab.Name) ? $"Camplay {tab.Number}" : tab.Name.Trim();
            if (tab.Name.Length > OutputTab.MaxNameLength) tab.Name = tab.Name[..OutputTab.MaxNameLength];
            tab.Settings = (tab.Settings ?? new()).Normalize();
        }
        if (!value.Tabs.Any(tab => tab.Id == value.Selected)) value.Selected = OutputTab.FirstId;
        value.NextNumber = Math.Max(value.NextNumber, value.Tabs.Max(tab => tab.Number) + 1);
        return value;
    }

    public OutputTab Add()
    {
        var number = NextNumber++;
        var tab = new OutputTab { Id = OutputTab.NewId(), Number = number, Name = $"Camplay {number}" };
        Tabs.Add(tab);
        return tab;
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(FileName + ".tmp", FileName, overwrite: true);
    }
}
