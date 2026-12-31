using System.Globalization;
using System.IO;
using System.Text;

namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

/// <summary>
/// Loads <c>charset_train</c> from NDLOCR-Lite's <c>NDLmoji.yaml</c> as Unicode scalar values (runes)
/// so supplementary-plane kanji never shift subsequent recognition indices.
/// </summary>
internal static class NdlocrLiteCharset
{
    private const string CharsetKey = "charset_train:";

    public static string[] LoadFromFile(string yamlPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(yamlPath);
        var content = File.ReadAllText(yamlPath, Encoding.UTF8);
        return Parse(content);
    }

    public static string[] Parse(string yamlContent)
    {
        ArgumentNullException.ThrowIfNull(yamlContent);

        var keyIndex = yamlContent.IndexOf(CharsetKey, StringComparison.Ordinal);
        if (keyIndex < 0)
            throw new InvalidDataException($"Missing '{CharsetKey}' entry in NDLmoji.yaml.");

        var valueStart = keyIndex + CharsetKey.Length;
        while (valueStart < yamlContent.Length && (yamlContent[valueStart] == ' ' || yamlContent[valueStart] == '\t'))
            valueStart++;

        if (valueStart >= yamlContent.Length)
            throw new InvalidDataException($"Empty '{CharsetKey}' value in NDLmoji.yaml.");

        var decoded = yamlContent[valueStart] == '"'
            ? ParseDoubleQuotedYamlString(yamlContent, valueStart)
            : ParseUnquotedOrSingleQuotedYamlString(yamlContent, valueStart);

        var runes = new List<string>(decoded.Length);
        foreach (var rune in decoded.EnumerateRunes())
            runes.Add(rune.ToString());

        if (runes.Count == 0)
            throw new InvalidDataException($"Decoded '{CharsetKey}' charset is empty.");

        return [.. runes];
    }

    private static string ParseDoubleQuotedYamlString(string content, int openQuoteIndex)
    {
        var builder = new StringBuilder(content.Length - openQuoteIndex);
        for (var i = openQuoteIndex + 1; i < content.Length; i++)
        {
            var ch = content[i];
            if (ch == '"')
                return builder.ToString();

            if (ch != '\\')
            {
                builder.Append(ch);
                continue;
            }

            if (++i >= content.Length)
                throw new InvalidDataException("Unterminated escape sequence in NDLmoji.yaml charset_train.");

            switch (content[i])
            {
                case '"': builder.Append('"'); break;
                case '\\': builder.Append('\\'); break;
                case '/': builder.Append('/'); break;
                case '0': builder.Append('\0'); break;
                case 'a': builder.Append('\a'); break;
                case 'b': builder.Append('\b'); break;
                case 't': builder.Append('\t'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 'e': builder.Append('\x1b'); break;
                case ' ': builder.Append(' '); break;
                case 'x':
                    AppendHexRune(builder, content, ref i, digits: 2);
                    break;
                case 'u':
                    AppendHexRune(builder, content, ref i, digits: 4);
                    break;
                case 'U':
                    AppendHexRune(builder, content, ref i, digits: 8);
                    break;
                case '\r':
                case '\n':
                    // YAML escaped newline folds the line break and following indentation.
                    if (content[i] == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
                        i++;
                    while (i + 1 < content.Length && (content[i + 1] == ' ' || content[i + 1] == '\t'))
                        i++;
                    break;
                default:
                    throw new InvalidDataException($"Unsupported escape '\\{content[i]}' in NDLmoji.yaml charset_train.");
            }
        }

        throw new InvalidDataException("Unterminated double-quoted string in NDLmoji.yaml charset_train.");
    }

    private static string ParseUnquotedOrSingleQuotedYamlString(string content, int startIndex)
    {
        if (content[startIndex] == '\'')
        {
            var builder = new StringBuilder();
            for (var i = startIndex + 1; i < content.Length; i++)
            {
                if (content[i] == '\'')
                {
                    if (i + 1 < content.Length && content[i + 1] == '\'')
                    {
                        builder.Append('\'');
                        i++;
                        continue;
                    }
                    return builder.ToString();
                }
                builder.Append(content[i]);
            }
            throw new InvalidDataException("Unterminated single-quoted string in NDLmoji.yaml charset_train.");
        }

        var lineEnd = content.IndexOfAny(['\r', '\n'], startIndex);
        return (lineEnd < 0 ? content[startIndex..] : content[startIndex..lineEnd]).TrimEnd();
    }

    private static void AppendHexRune(StringBuilder builder, string content, ref int index, int digits)
    {
        if (index + digits >= content.Length)
            throw new InvalidDataException($"Truncated hex escape in NDLmoji.yaml charset_train.");

        var slice = content.AsSpan(index + 1, digits);
        if (!int.TryParse(slice, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
            throw new InvalidDataException($"Invalid hex escape '{slice}' in NDLmoji.yaml charset_train.");

        if (digits == 4 && Rune.TryCreate((char)value, out var bmpRune))
            builder.Append(bmpRune.ToString());
        else if (Rune.IsValid(value))
            builder.Append(new Rune(value).ToString());
        else
            builder.Append((char)value);

        index += digits;
    }
}
