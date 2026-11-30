using System.Collections.Generic;
using System.Globalization;

namespace CardsExtension.Helpers;

/// <summary>
/// Target pos values for moving a card or list one slot up or down. Trello orders
/// items by a fractional pos, so the target is the midpoint of the destination slot,
/// which lands exactly one slot away however small the gaps are. At either end the
/// API's "top" / "bottom" keywords are sent and the server assigns the pos.
/// </summary>
internal static class MovePosition
{
    /// <param name="sorted">Positions of all items, ascending (top to bottom).</param>
    /// <param name="index">Index of the item being moved.</param>
    /// <returns>The pos to send, and a local estimate to sort by until the server answers.</returns>
    public static (string Pos, double Estimate) Up(IReadOnlyList<double> sorted, int index)
    {
        if (index <= 1)
            return ("top", sorted[0] - 1.0);

        return Midpoint(sorted[index - 2], sorted[index - 1]);
    }

    /// <inheritdoc cref="Up"/>
    public static (string Pos, double Estimate) Down(IReadOnlyList<double> sorted, int index)
    {
        if (index >= sorted.Count - 2)
            return ("bottom", sorted[^1] + 1.0);

        return Midpoint(sorted[index + 1], sorted[index + 2]);
    }

    private static (string Pos, double Estimate) Midpoint(double a, double b)
    {
        var mid = (a + b) / 2.0;
        return (mid.ToString("R", CultureInfo.InvariantCulture), mid);
    }
}
