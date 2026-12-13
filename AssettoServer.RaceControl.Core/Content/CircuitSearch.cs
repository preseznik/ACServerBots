using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AssettoServer.RaceControl.Core.Models;

namespace AssettoServer.RaceControl.Core.Content;

/// <summary>Presentation and search keys only. Keep the original track and layout IDs for staging.</summary>
public sealed class CircuitSearch
{
    private readonly string _index;
    public string Name { get; }
    public string Layout { get; }

    public CircuitSearch(AcTrackLayout track)
    {
        string name = track.Name.Trim();
        string layout = track.LayoutName.Trim();
        if (layout.StartsWith("Layout ", StringComparison.OrdinalIgnoreCase)) layout = layout[7..];
        int separator = name.LastIndexOf(" - ", StringComparison.Ordinal);
        if (separator > 0 && layout.Length > 0)
        {
            string suffix = name[(separator + 3)..];
            if (Normalize(layout).StartsWith(Normalize(suffix), StringComparison.Ordinal))
                name = name[..separator];
            else if (Normalize(layout) == "c1 time attack" && Normalize(suffix).StartsWith("c1 "))
            {
                name = name[..separator];
                layout = suffix.Replace("С1", "C1", StringComparison.Ordinal);
            }
            else if (Normalize(suffix).StartsWith(Normalize(layout), StringComparison.Ordinal))
            {
                layout = suffix;
                name = name[..separator];
            }
        }
        else if (layout.Length > 0 && name.EndsWith(" " + layout, StringComparison.OrdinalIgnoreCase))
            name = name[..^(layout.Length + 1)];

        Name = name.Replace("С1", "C1", StringComparison.Ordinal);
        Layout = layout.ToUpperInvariant() switch
        {
            "" => "Default layout",
            "GP" => "Grand Prix",
            _ when layout.EndsWith(" Ta", StringComparison.Ordinal) => layout[..^2] + "TA",
            _ when layout.StartsWith("Gp ", StringComparison.Ordinal) => "GP " + layout[3..],
            _ => layout
        };
        _index = " " + Normalize($"{track.Key} {track.DisplayName} {Layout} {track.City} {track.Country}") + " ";
        if (_index.Contains(" gp ")) _index += "grand prix ";
        if (_index.Contains(" grand prix ")) _index += "gp ";
        if (_index.Contains(" nordschleife ")) _index += "nurburgring ";
        if (_index.Contains(" nurburgring ")) _index += "nuerburgring ";
    }

    public static string[] Terms(string input) => Normalize(input).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public bool Matches(string[] terms) => terms.All(term =>
        _index.Contains(term.Length == 2 && char.IsLetter(term[0]) && char.IsDigit(term[1])
            ? " " + term : term, StringComparison.Ordinal));

    private static string Normalize(string input)
    {
        // Some C1 layouts use Cyrillic С, even though their folder ID uses Latin C.
        var text = input.Normalize(NormalizationForm.FormD).ToLowerInvariant().Replace("с1", "c1");
        var result = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) result.Append(c);
            else if (result.Length > 0 && result[^1] != ' ') result.Append(' ');
        }
        return result.ToString().TrimEnd();
    }

    internal static double? ParseLength(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = Regex.Match(text.Trim(), @"^(\d+(?:[.,]\d+)?)\s*(km|m)?$", RegexOptions.IgnoreCase);
        if (!match.Success || !double.TryParse(match.Groups[1].Value.Replace(',', '.'),
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value))
            return null;

        // AC metadata mixes metres, explicit kilometres and values like "4.326".
        if (match.Groups[2].Value.Equals("km", StringComparison.OrdinalIgnoreCase)
            || (value < 100 && match.Groups[1].Value.Length > 3 && match.Groups[1].Value[^4] is '.' or ',')
            || (value < 100 && !match.Groups[2].Success && value % 1 != 0))
            value *= 1000;
        return value is > 0 and < 1_000_000 ? value : null;
    }
}
