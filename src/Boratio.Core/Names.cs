using System.Text;

namespace Boratio.Core;

/// <summary>Rules for names of people and boards.</summary>
public static class Names
{
    public const int MaxUser = 24;
    public const int MaxBoard = 40;

    /// <summary>Trims, collapses whitespace and drops control characters. Null if nothing is left or it is too long.</summary>
    public static string? Clean(string? input, int max)
    {
        if (input is null) return null;
        var sb = new StringBuilder(input.Length);
        var space = false;
        foreach (var c in input)
        {
            if (char.IsWhiteSpace(c)) { space = sb.Length > 0; continue; }
            if (char.IsControl(c)) continue;
            if (space) sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        var name = sb.ToString();
        return name.Length == 0 || name.Length > max ? null : name;
    }
}
