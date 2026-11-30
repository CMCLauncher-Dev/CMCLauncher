namespace CMCLauncher;

public sealed class BannerDesign
{
    public sealed record Dye(string Id, string Label, string Color, int LegacyId);
    public sealed record Pattern(string Id, string Label, string LegacyId, string Geometry);
    public sealed record Layer(Pattern Pattern, Dye Dye);
    public const int MaxLayers = 6;

    public static IReadOnlyList<Dye> Dyes { get; } = Array.AsReadOnly(new Dye[]
    {
        new("white", "White", "#F1F1EA", 0), new("orange", "Orange", "#F9801D", 1),
        new("magenta", "Magenta", "#C74EBD", 2), new("light_blue", "Light blue", "#3AB3DA", 3),
        new("yellow", "Yellow", "#FED83D", 4), new("lime", "Lime", "#80C71F", 5),
        new("pink", "Pink", "#F38BAA", 6), new("gray", "Gray", "#474F52", 7),
        new("light_gray", "Light gray", "#9D9D97", 8), new("cyan", "Cyan", "#169C9C", 9),
        new("purple", "Purple", "#8932B8", 10), new("blue", "Blue", "#3C44AA", 11),
        new("brown", "Brown", "#835432", 12), new("green", "Green", "#5E7C16", 13),
        new("red", "Red", "#B02E26", 14), new("black", "Black", "#1D1D21", 15),
    });

    // Original diagram geometry in a 100 × 200 viewport, independent of game textures.
    public static IReadOnlyList<Pattern> Patterns { get; } = Array.AsReadOnly(new Pattern[]
    {
        new("stripe_top", "Top stripe", "ts", "M0,0 H100 V55 H0 Z"),
        new("stripe_bottom", "Bottom stripe", "bs", "M0,145 H100 V200 H0 Z"),
        new("stripe_left", "Left stripe", "ls", "M0,0 H30 V200 H0 Z"),
        new("stripe_right", "Right stripe", "rs", "M70,0 H100 V200 H70 Z"),
        new("stripe_center", "Vertical stripe", "cs", "M35,0 H65 V200 H35 Z"),
        new("stripe_middle", "Horizontal stripe", "ms", "M0,75 H100 V125 H0 Z"),
        new("stripe_downright", "Descending diagonal", "drs", "M0,0 H22 L100,157 V200 H78 L0,43 Z"),
        new("stripe_downleft", "Ascending diagonal", "dls", "M78,0 H100 V43 L22,200 H0 V157 Z"),
        new("small_stripes", "Thin stripes", "ss", "M12,0 H23 V200 H12 Z M44,0 H55 V200 H44 Z M76,0 H87 V200 H76 Z"),
        new("cross", "Diagonal cross", "cr", "F1 M0,0 H15 L100,170 V200 H85 L0,30 Z M85,0 H100 V30 L15,200 H0 V170 Z"),
        new("straight_cross", "Straight cross", "sc", "M36,0 H64 V78 H100 V122 H64 V200 H36 V122 H0 V78 H36 Z"),
        new("triangle_top", "Top triangle", "tt", "M0,0 H100 L50,100 Z"),
        new("triangle_bottom", "Bottom triangle", "bt", "M0,200 H100 L50,100 Z"),
        new("triangles_top", "Top teeth", "tts", "M0,0 H100 L83,65 L67,0 L50,65 L33,0 L17,65 Z"),
        new("triangles_bottom", "Bottom teeth", "bts", "M0,200 H100 L83,135 L67,200 L50,135 L33,200 L17,135 Z"),
        new("square_top_left", "Top-left corner", "tl", "M0,0 H50 V70 H0 Z"),
        new("square_top_right", "Top-right corner", "tr", "M50,0 H100 V70 H50 Z"),
        new("square_bottom_left", "Bottom-left corner", "bl", "M0,130 H50 V200 H0 Z"),
        new("square_bottom_right", "Bottom-right corner", "br", "M50,130 H100 V200 H50 Z"),
        new("circle", "Circle", "mc", "M50,66 A34,34 0 1 1 50,134 A34,34 0 1 1 50,66 Z"),
        new("rhombus", "Diamond", "mr", "M50,42 L89,100 L50,158 L11,100 Z"),
        new("half_vertical", "Left half", "vh", "M0,0 H50 V200 H0 Z"),
        new("half_vertical_right", "Right half", "vhr", "M50,0 H100 V200 H50 Z"),
        new("half_horizontal", "Top half", "hh", "M0,0 H100 V100 H0 Z"),
        new("half_horizontal_bottom", "Bottom half", "hhb", "M0,100 H100 V200 H0 Z"),
        new("diagonal_left", "Upper-left diagonal", "ld", "M0,0 H100 L0,200 Z"),
        new("diagonal_right", "Upper-right diagonal", "rd", "M0,0 H100 V200 Z"),
        new("diagonal_up_left", "Lower-left diagonal", "lud", "M0,0 L100,200 H0 Z"),
        new("diagonal_up_right", "Lower-right diagonal", "rud", "M100,0 V200 H0 Z"),
        new("border", "Border", "bo", "F0 M0,0 H100 V200 H0 Z M10,14 H90 V186 H10 Z"),
    });

    readonly List<Layer> layers = new();
    readonly Stack<(Dye Base, Layer[] Layers)> history = new();
    public BannerDesign() => Layers = layers.AsReadOnly();
    public Dye Base { get; private set; } = Dyes[0];
    public IReadOnlyList<Layer> Layers { get; }
    public bool CanUndo => history.Count > 0;

    public void SetBase(Dye dye)
    {
        if (Base == dye)
            return;
        Remember();
        Base = dye;
    }

    public void Add(Pattern pattern, Dye dye)
    {
        if (layers.Count >= MaxLayers)
            return;
        Remember();
        layers.Add(new(pattern, dye));
    }

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= layers.Count)
            return;
        Remember();
        layers.RemoveAt(index);
    }

    public void Undo()
    {
        if (!history.TryPop(out var previous))
            return;
        Base = previous.Base;
        layers.Clear();
        layers.AddRange(previous.Layers);
    }

    void Remember() => history.Push((Base, layers.ToArray()));

    public string GiveCommand(bool legacy) => $"/give @s minecraft:{Base.Id}_banner{ItemData(legacy)} 1";

    string ItemData(bool legacy)
    {
        if (layers.Count == 0)
            return "";
        var entries = string.Join(",", layers.Select(layer => legacy
            ? FormattableString.Invariant(
                $"{{Pattern:\"{layer.Pattern.LegacyId}\",Color:{layer.Dye.LegacyId}}}")
            : $"{{pattern:\"minecraft:{layer.Pattern.Id}\",color:\"{layer.Dye.Id}\"}}"));
        return legacy ? $"{{BlockEntityTag:{{Patterns:[{entries}]}}}}" : $"[minecraft:banner_patterns=[{entries}]]";
    }
}
