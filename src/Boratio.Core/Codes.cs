using System.Security.Cryptography;
using System.Text;

namespace Boratio.Core;

/// <summary>
/// Codes people read and type: recovery codes of a profile and invite codes of a board.
/// The alphabet leaves out characters that are easily confused (0/O, 1/I/L).
/// </summary>
public static class Codes
{
    public const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";
    public const int RecoveryLength = 12;
    public const int InviteLength = 8;

    public static string NewRecovery() => Generate(RecoveryLength);

    public static string NewInvite() => Generate(InviteLength);

    public static string Generate(int length)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++)
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(chars);
    }

    /// <summary>Removes everything people add or change when typing: case, spaces, dashes.</summary>
    public static string Normalize(string? input)
    {
        if (string.IsNullOrEmpty(input)) return "";
        var sb = new StringBuilder(input.Length);
        foreach (var raw in input)
        {
            var c = char.ToUpperInvariant(raw);
            if (Alphabet.Contains(c)) sb.Append(c);
            else if (!char.IsWhiteSpace(raw) && raw is not ('-' or '–' or '_' or '.')) return "";
        }
        return sb.ToString();
    }

    public static bool IsValid(string normalized, int length)
        => normalized.Length == length && normalized.All(Alphabet.Contains);

    /// <summary>Groups of four, separated by dashes: K7QF-93MX-TR2D.</summary>
    public static string Format(string normalized)
        => string.Join('-', normalized.Chunk(4).Select(g => new string(g)));
}
