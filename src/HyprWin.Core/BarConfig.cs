namespace HyprWin.Core;

/// <summary>One item on the bar.</summary>
/// <param name="Kind">One of <see cref="BarConfig.Kinds"/>, or "custom" for a Lua function.</param>
/// <param name="Format">For the clock a .NET date format, else a text in which {} is replaced by the value.</param>
/// <param name="Interval">How often a custom widget is asked again, in seconds.</param>
public sealed record Widget(string Kind, string Format = "{}", int Interval = 1, Func<string>? Text = null, Action? Click = null);

public sealed record BarConfig
{
    /// <summary>Built-in widgets and their default format.</summary>
    public static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string>
    {
        ["workspaces"] = "", ["tabs"] = "", ["title"] = "{}", ["layout"] = "{}", ["clock"] = "HH:mm",
        ["cpu"] = "CPU {}%", ["memory"] = "RAM {}%", ["battery"] = "BAT {}%",
    };

    /// <summary>The launcher has the look of the bar, also when there is none.</summary>
    public bool Enabled { get; init; } = true;
    public bool Bottom { get; init; }
    public int Height { get; init; } = 30;
    public uint Background { get; init; } = 0x1e1e2e;
    public uint Foreground { get; init; } = 0xcdd6f4;
    public uint Accent { get; init; } = 0x89b4fa;
    public double Opacity { get; init; } = 0.9;
    public string Font { get; init; } = "Segoe UI";
    public int FontSize { get; init; } = 13;
    public IReadOnlyList<Widget> Left { get; init; } = [new("workspaces")];
    public IReadOnlyList<Widget> Center { get; init; } = [new("tabs"), new("title")];
    public IReadOnlyList<Widget> Right { get; init; } = [new("cpu", "CPU {}%"), new("memory", "RAM {}%"), new("battery", "BAT {}%"), new("clock", "HH:mm")];
}
