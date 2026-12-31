namespace Statsarr.Components.Dashboard;

/// <summary>How tall the lists of a dashboard card are, in pixels, so that the card beside it can fill the same height.</summary>
public static class CardHeight
{
    /// <summary>How many titles a list shows at first.</summary>
    public const int Shown = 5;

    // As in styles.css: a name with a number, a title with its buttons, and the end of a list with a button or only a link.
    private const int Line = 37, Title = 56, End = 48, LinkEnd = 36;

    public static int Lines(int count) => count * Line;

    /// <summary>A list with its name.</summary>
    /// <param name="hasButton">It ends with a button for all of its titles, so also when all of them are shown.</param>
    public static int List(int count, bool hasButton) =>
        count == 0 ? 0 : Line + Math.Min(count, Shown) * Title + (count > (hasButton ? 1 : Shown) ? hasButton ? End : LinkEnd : 0);

    /// <summary>How many titles of a list fit in the space that is left, together with its end.</summary>
    public static int Fitting(int space) => Math.Clamp((space - End) / Title, 0, Shown);
}
