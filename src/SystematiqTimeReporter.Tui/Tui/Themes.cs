using Terminal.Gui;

namespace SystematiqTimeReporter.Tui;

/// <summary>
/// Ett färgtema för TUI:n. Byggs till Terminal.Gui-ColorSchemes vid tillämpning.
/// </summary>
public class AppTheme
{
    public string Name { get; init; } = "";
    public Color WinFg { get; init; }
    public Color WinBg { get; init; }
    public Color MenuFg { get; init; }
    public Color MenuBg { get; init; }
    public Color DialogFg { get; init; }
    public Color DialogBg { get; init; }
    public Color FocusFg { get; init; }
    public Color FocusBg { get; init; }
    public Color HotFg { get; init; }
    public Color ErrFg { get; init; }

    /// <summary>Tillgängliga teman. Första (Mörk) är standard.</summary>
    public static readonly IReadOnlyList<AppTheme> All = new List<AppTheme>
    {
        new()
        {
            // Inspirerat av Claude Code: nästan-svart bakgrund, ljus text och en varm
            // bärnstens-/orange accent (närmaste 16-färg till Claudes korall) för
            // markering och snabbtangenter.
            Name = "Mörk",
            WinFg = Color.White,      WinBg = Color.Black,
            MenuFg = Color.White,     MenuBg = Color.DarkGray,
            DialogFg = Color.White,   DialogBg = Color.DarkGray,
            FocusFg = Color.Black,    FocusBg = Color.Brown,
            HotFg = Color.Brown,      ErrFg = Color.BrightRed,
        },
        new()
        {
            Name = "Ljus",
            WinFg = Color.Black,      WinBg = Color.White,
            MenuFg = Color.Black,     MenuBg = Color.Gray,
            DialogFg = Color.Black,   DialogBg = Color.Gray,
            FocusFg = Color.White,    FocusBg = Color.Blue,
            HotFg = Color.Red,        ErrFg = Color.Red,
        },
        new()
        {
            Name = "Blå",
            WinFg = Color.White,      WinBg = Color.Blue,
            MenuFg = Color.Black,     MenuBg = Color.Gray,
            DialogFg = Color.Black,   DialogBg = Color.Gray,
            FocusFg = Color.Black,    FocusBg = Color.Cyan,
            HotFg = Color.BrightYellow, ErrFg = Color.BrightRed,
        },
        new()
        {
            Name = "Hög kontrast",
            WinFg = Color.White,      WinBg = Color.Black,
            MenuFg = Color.Black,     MenuBg = Color.White,
            DialogFg = Color.Black,   DialogBg = Color.White,
            FocusFg = Color.Black,    FocusBg = Color.BrightYellow,
            HotFg = Color.BrightYellow, ErrFg = Color.BrightRed,
        },
        new()
        {
            // Tre tydligt åtskilda nivåer för bredare kontrast: svart bakgrund,
            // dämpad grön brödtext och ljusgrön accent/markering.
            Name = "Matrix",
            WinFg = Color.Green,       WinBg = Color.Black,
            MenuFg = Color.Black,      MenuBg = Color.BrightGreen,
            DialogFg = Color.Green,    DialogBg = Color.Black,
            FocusFg = Color.Black,     FocusBg = Color.BrightGreen,
            HotFg = Color.BrightGreen, ErrFg = Color.BrightRed,
        },
    };

    public static AppTheme ByName(string? name)
        => All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    private static Terminal.Gui.Attribute A(Color fg, Color bg) => Application.Driver.MakeAttribute(fg, bg);

    // Bygger ett schema för en given för-/bakgrund. HotFocus får en kontrasterande
    // färg om accenten (HotFg) råkar vara samma som markeringsbakgrunden (FocusBg),
    // annars skulle snabbtangenten bli osynlig på en markerad rad.
    private ColorScheme Build(Color fg, Color bg) => new()
    {
        Normal = A(fg, bg),
        Focus = A(FocusFg, FocusBg),
        HotNormal = A(HotFg, bg),
        HotFocus = A(HotFg == FocusBg ? FocusFg : HotFg, FocusBg),
        Disabled = A(Color.DarkGray, bg),
    };

    public ColorScheme BaseScheme() => Build(WinFg, WinBg);
    public ColorScheme MenuScheme() => Build(MenuFg, MenuBg);
    public ColorScheme DialogScheme() => Build(DialogFg, DialogBg);

    public ColorScheme ErrorScheme() => new()
    {
        Normal = A(ErrFg, DialogBg),
        Focus = A(DialogBg, ErrFg),
        HotNormal = A(ErrFg, DialogBg),
        HotFocus = A(DialogBg, ErrFg),
        Disabled = A(Color.DarkGray, DialogBg),
    };
}
