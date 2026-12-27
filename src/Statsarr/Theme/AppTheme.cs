using MudBlazor;

namespace Statsarr.Theme;

/// <summary>
/// Every colour of the app. Pages use MudBlazor colours, or the --app-* variables made here, never a fixed value.
/// To add a theme, add one to <see cref="All"/>; to use it, set "Ui:Theme" in appsettings.json to its name.
/// </summary>
public record AppTheme(string Name)
{
    // Surfaces, from the page up.
    public required string Background { get; init; }
    public required string Surface { get; init; }
    public required string Navigation { get; init; }
    public required string Line { get; init; }
    public required string FieldLine { get; init; }

    // Text. OnColor is the text on a filled button, chip or treemap tile.
    public required string Text { get; init; }
    public required string MutedText { get; init; }
    public required string OnColor { get; init; }

    // Accent and states.
    public required string Primary { get; init; }

    /// <summary>A lighter tint of <see cref="Primary"/>: links are small text, so they need more contrast than buttons.</summary>
    public required string Link { get; init; }

    public required string Success { get; init; }
    public required string Warning { get; init; }
    public required string Error { get; init; }
    public required string Info { get; init; }

    // Storage bar and charts. Movies and shows use the Radarr and Sonarr colours below.
    public required string Unlinked { get; init; }
    public required string Other { get; init; }
    public required string Free { get; init; }

    /// <summary>Outlines cards with <see cref="Line"/> instead of a shadow, which hardly shows on a dark page.</summary>
    public bool OutlinedCards { get; init; } = true;

    /// <summary>Colours that only tell chart slices apart.</summary>
    public string[] Chart { get; init; } =
        ["#5B8FF9", "#5AD8A6", "#F6BD16", "#E8684A", "#6DC8EC", "#9270CA", "#FF9D4D", "#4DB6AC", "#FF99C3"];

    // The services' own colours. They stay the same in every theme.
    private static readonly (string Name, string Color)[] Services =
    [
        ("plex", "#E5A00D"), ("radarr", "#FFC230"), ("sonarr", "#00C0F0"),
        ("qbit", "#3A86F5"), ("tautulli", "#FF5C5C"), ("seer", "#C395FC")
    ];

    /// <summary>Tells the instances of a service apart: warm for Radarr, cool for Sonarr, and distinct when colour blind.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Instances = new Dictionary<string, string[]>
    {
        ["radarr"] = ["#FFC230", "#D9731A", "#FFE9A8"],
        ["sonarr"] = ["#00C0F0", "#8E7BFF", "#5EE0B5"]
    };

    public static readonly IReadOnlyList<AppTheme> All =
    [
        new("Midnight")
        {
            Background = "#0A1019", Surface = "#182437", Navigation = "#111B29", Line = "#2B3C54", FieldLine = "#7089AA",
            Text = "#EDF2F9", MutedText = "#AEBCCD", OnColor = "#06192E",
            Primary = "#7DBDFF", Link = "#A6D2FF", Success = "#45D6A0", Warning = "#FFB84D", Error = "#FF7B86", Info = "#6FD6E8",
            Unlinked = "#FF7B86", Other = "#8497AE", Free = "#4A6283",
            OutlinedCards = false
        },
        new("Classic")
        {
            Background = "#32333D", Surface = "#373740", Navigation = "#27272F", Line = "#4F4F57", FieldLine = "#92929A",
            Text = "#C9C9CC", MutedText = "#A9A9AE", OnColor = "#201B39",
            Primary = "#B6ADFF", Link = "#D3CDFF", Success = "#71DAAB", Warning = "#FFB74D", Error = "#FF9999", Info = "#80CBFF",
            Unlinked = "#FF9999", Other = "#9B9B9F", Free = "#6F6F78",
            OutlinedCards = false
        },
        new("Violet")
        {
            Background = "#121118", Surface = "#1C1A25", Navigation = "#17151F", Line = "#2D2A3A", FieldLine = "#7C7696",
            Text = "#ECEAF4", MutedText = "#A9A5BA", OnColor = "#1B1033",
            Primary = "#A78BFA", Link = "#C9B8FF", Success = "#4ADE9B", Warning = "#FBBF4B", Error = "#FB7185", Info = "#5CC8F5",
            Unlinked = "#FB7185", Other = "#7D7890", Free = "#383447"
        },
        new("Cinema")
        {
            Background = "#141210", Surface = "#1F1C19", Navigation = "#1A1715", Line = "#322D28", FieldLine = "#857A6D",
            Text = "#F2EDE6", MutedText = "#B0A79B", OnColor = "#2A1D00",
            Primary = "#F5C451", Link = "#F8D584", Success = "#7FD08A", Warning = "#FF9A57", Error = "#FF7A70", Info = "#7DBBE8",
            Unlinked = "#FF7A70", Other = "#8A8175", Free = "#3E3831"
        },
        new("Lagoon")
        {
            Background = "#0B1616", Surface = "#132323", Navigation = "#0F1C1C", Line = "#223939", FieldLine = "#648A88",
            Text = "#E4F1EF", MutedText = "#9BB3B0", OnColor = "#03211D",
            Primary = "#3FD6C0", Link = "#86E8DA", Success = "#9BD85F", Warning = "#FFBE55", Error = "#FF8078", Info = "#74BFF5",
            Unlinked = "#FF8078", Other = "#74908D", Free = "#2A4343"
        },
        new("Graphite")
        {
            Background = "#131314", Surface = "#1D1D1F", Navigation = "#18181A", Line = "#303033", FieldLine = "#7E7E84",
            Text = "#EDEDEF", MutedText = "#A8A8AE", OnColor = "#2E0B24",
            Primary = "#F08BD0", Link = "#F7B8E2", Success = "#5FD79A", Warning = "#FFBD52", Error = "#FF7D66", Info = "#73C2F7",
            Unlinked = "#FF7D66", Other = "#85858C", Free = "#3A3A3E"
        }
    ];

    public static AppTheme Find(string? name) =>
        All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    public MudTheme ToMudTheme()
    {
        var theme = new MudTheme
        {
            PaletteDark = new PaletteDark
            {
                Background = Background, BackgroundGray = Navigation, Surface = Surface, Dark = Navigation,
                AppbarBackground = Navigation, AppbarText = Text,
                DrawerBackground = Navigation, DrawerText = MutedText, DrawerIcon = MutedText,
                TextPrimary = Text, TextSecondary = MutedText, ActionDefault = MutedText,
                LinesDefault = Line, LinesInputs = FieldLine, TableLines = Line, Divider = Line, GrayLight = Other,
                Primary = Primary, PrimaryContrastText = OnColor,
                Secondary = Info, SecondaryContrastText = OnColor,
                Tertiary = Info, TertiaryContrastText = OnColor,
                Info = Info, InfoContrastText = OnColor,
                Success = Success, SuccessContrastText = OnColor,
                Warning = Warning, WarningContrastText = OnColor,
                Error = Error, ErrorContrastText = OnColor
            }
        };
        if (OutlinedCards) theme.Shadows.Elevation[1] = $"0 0 0 1px {Line}";
        return theme;
    }

    /// <summary>The colours MudBlazor has no name for.</summary>
    public string ToCss() => ":root{color-scheme:dark;" + string.Concat(
        new[] { ("accent", Primary), ("link", Link), ("unlinked", Unlinked), ("other", Other), ("free", Free), ("on-color", OnColor) }
            .Concat(Services.Select(s => ("service-" + s.Name, s.Color)))
            .Concat(Instances.SelectMany(s => s.Value.Select((color, i) => ($"service-{s.Key}-{i + 1}", color))))
            .Concat(Chart.Select((color, i) => ($"chart-{i + 1}", color)))
            .Select(v => $"--app-{v.Item1}:{v.Item2};")) + "}";
}
