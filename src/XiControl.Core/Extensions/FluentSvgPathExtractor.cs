using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace XiControl.Extensions;

/// <summary>
/// Extracts XAML <c>Geometry</c> mini-language path strings from official Fluent System Icons SVG files
/// so WinUI <c>PathIcon</c> controls render crisp monochromatic theme-reactive vectors.
/// </summary>
public static class FluentSvgPathExtractor
{
    /// <summary>
    /// Extracts combined XAML path markup (prefixed with <c>F1</c> for <c>nonzero</c> or <c>F0</c> for
    /// <c>evenodd</c>) from an SVG document string, or returns <see langword="null"/> if invalid or empty.
    /// </summary>
    public static string? TryExtractXamlPathData(string svgXml)
    {
        if (string.IsNullOrWhiteSpace(svgXml))
            return null;

        XDocument doc;
        try
        {
            doc = XDocument.Parse(svgXml, LoadOptions.None);
        }
        catch
        {
            return null;
        }

        if (doc.Root is null || doc.Root.Name.LocalName != "svg")
            return null;

        var segments = new List<string>();
        bool anyEvenOdd = false;

        foreach (var el in doc.Descendants())
        {
            if (el.Name.LocalName != "path")
                continue;

            string? d = el.Attribute("d")?.Value;
            if (string.IsNullOrWhiteSpace(d))
                continue;

            if (string.Equals(el.Attribute("fill-rule")?.Value?.Trim(), "evenodd", StringComparison.OrdinalIgnoreCase))
                anyEvenOdd = true;

            string normalized = NormalizeSvgPathForXaml(d);
            if (!string.IsNullOrWhiteSpace(normalized))
                segments.Add(normalized);
        }

        if (segments.Count == 0)
            return null;

        // SVG defaults to nonzero (F1), whereas XAML PathGeometry defaults to EvenOdd (F0).
        string prefix = anyEvenOdd ? "F0 " : "F1 ";
        return prefix + string.Join(' ', segments);
    }

    /// <summary>
    /// Normalizes SVG path data into XAML Geometry mini-language syntax (separating compact arc flags,
    /// concatenated decimals, and expanding scientific notation).
    /// </summary>
    public static string NormalizeSvgPathForXaml(string d)
    {
        if (string.IsNullOrWhiteSpace(d))
            return string.Empty;

        var sb = new StringBuilder(d.Length + 16);
        int i = 0;
        int len = d.Length;
        char currentCmd = '\0';
        int argIndex = 0;

        while (i < len)
        {
            char c = d[i];
            if (char.IsWhiteSpace(c) || c == ',')
            {
                i++;
                continue;
            }

            if (IsPathCommand(c))
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(c);
                currentCmd = c;
                argIndex = 0;
                i++;
                continue;
            }

            // Inside A/a command: parameter indices 3 (large-arc-flag) and 4 (sweep-flag) are single-bit digits.
            int paramSlot = currentCmd is 'A' or 'a' ? argIndex % 7 : -1;
            if (paramSlot is 3 or 4 && (c == '0' || c == '1'))
            {
                if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
                sb.Append(c);
                argIndex++;
                i++;
                continue;
            }

            string? num = ReadSvgNumber(d, ref i);
            if (num is null)
            {
                // Skip unexpected character safely to avoid infinite loop.
                i++;
                continue;
            }

            if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
            sb.Append(num);
            argIndex++;
        }

        return sb.ToString();
    }

    private static bool IsPathCommand(char c) => c is
        'M' or 'm' or 'L' or 'l' or 'H' or 'h' or 'V' or 'v' or
        'C' or 'c' or 'S' or 's' or 'Q' or 'q' or 'T' or 't' or
        'A' or 'a' or 'Z' or 'z';

    private static string? ReadSvgNumber(string s, ref int index)
    {
        int start = index;
        int len = s.Length;

        if (index < len && (s[index] == '+' || s[index] == '-'))
            index++;

        bool hasDigits = false;
        while (index < len && char.IsAsciiDigit(s[index]))
        {
            hasDigits = true;
            index++;
        }

        if (index < len && s[index] == '.')
        {
            index++;
            while (index < len && char.IsAsciiDigit(s[index]))
            {
                hasDigits = true;
                index++;
            }
        }

        if (!hasDigits)
        {
            index = start;
            return null;
        }

        bool hasExponent = false;
        if (index < len && (s[index] == 'e' || s[index] == 'E'))
        {
            int expPos = index + 1;
            if (expPos < len && (s[expPos] == '+' || s[expPos] == '-'))
                expPos++;
            if (expPos < len && char.IsAsciiDigit(s[expPos]))
            {
                hasExponent = true;
                index = expPos;
                while (index < len && char.IsAsciiDigit(s[index]))
                    index++;
            }
        }

        string raw = s.Substring(start, index - start);
        if (hasExponent && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            return val.ToString("0.##########", CultureInfo.InvariantCulture);

        return raw.StartsWith('.') ? "0" + raw : raw.StartsWith("-.") ? "-0" + raw[1..] : raw;
    }
}
