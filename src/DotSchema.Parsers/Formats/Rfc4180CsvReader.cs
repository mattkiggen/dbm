using System.Text;
using DotSchema.Core.Abstractions;

namespace DotSchema.Parsers.Formats;

public sealed class Rfc4180CsvReader : ICsvReader
{
    public CsvData Read(string content, char separator = ',', char quoteChar = '"', string? commentLineStartsWith = "#")
    {
        if (string.IsNullOrEmpty(content))
        {
            return new CsvData([], []);
        }

        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (normalized.Length > 0 && normalized[0] == '\uFEFF')
        {
            normalized = normalized[1..];
        }

        var records = ParseRecords(normalized, separator, quoteChar, commentLineStartsWith);
        if (records.Count == 0)
        {
            return new CsvData([], []);
        }

        var headers = records[0].Select(static h => h ?? string.Empty).ToList();
        var rows = new List<IReadOnlyList<string?>>(Math.Max(0, records.Count - 1));

        for (var i = 1; i < records.Count; i++)
        {
            var record = records[i];
            if (record.Count < headers.Count)
            {
                var padded = new List<string?>(headers.Count);
                padded.AddRange(record);
                while (padded.Count < headers.Count)
                {
                    padded.Add(null);
                }

                rows.Add(padded);
            }
            else
            {
                rows.Add(record);
            }
        }

        return new CsvData(headers, rows);
    }

    private static List<List<string?>> ParseRecords(string content, char separator, char quoteChar, string? commentPrefix)
    {
        var records = new List<List<string?>>();
        var pos = 0;
        var hasCommentPrefix = !string.IsNullOrEmpty(commentPrefix);

        while (pos < content.Length)
        {
            // Skip empty lines
            if (content[pos] == '\n')
            {
                pos++;
                continue;
            }

            // Skip comment lines (only at start of a record)
            if (hasCommentPrefix && IsCommentLine(content, pos, commentPrefix!))
            {
                var nextNl = content.IndexOf('\n', pos);
                if (nextNl < 0)
                {
                    break;
                }

                pos = nextNl + 1;
                continue;
            }

            var row = new List<string?>();
            var lineHadContent = false;

            while (pos <= content.Length)
            {
                if (pos < content.Length && content[pos] == quoteChar)
                {
                    lineHadContent = true;
                    pos++; // skip opening quote
                    var sb = new StringBuilder();
                    while (pos < content.Length)
                    {
                        var c = content[pos++];
                        if (c == quoteChar)
                        {
                            if (pos < content.Length && content[pos] == quoteChar)
                            {
                                sb.Append(quoteChar);
                                pos++;
                            }
                            else
                            {
                                break;
                            }
                        }
                        else
                        {
                            sb.Append(c);
                        }
                    }

                    // Consume trailing characters before separator/newline if any
                    while (pos < content.Length && content[pos] != separator && content[pos] != '\n')
                    {
                        pos++;
                    }

                    row.Add(sb.ToString());
                }
                else
                {
                    var start = pos;
                    while (pos < content.Length && content[pos] != separator && content[pos] != '\n')
                    {
                        pos++;
                    }

                    var field = content[start..pos];
                    if (field.Length > 0)
                    {
                        lineHadContent = true;
                    }

                    row.Add(field);
                }

                if (pos < content.Length && content[pos] == separator)
                {
                    lineHadContent = true;
                    pos++;
                    if (pos == content.Length)
                    {
                        row.Add(string.Empty);
                        break;
                    }

                    continue;
                }

                if (pos < content.Length && content[pos] == '\n')
                {
                    pos++;
                }

                break;
            }

            if (lineHadContent && !(row.Count == 1 && string.IsNullOrWhiteSpace(row[0])))
            {
                records.Add(row);
            }
        }

        return records;
    }

    private static bool IsCommentLine(string content, int pos, string commentPrefix)
    {
        while (pos < content.Length && (content[pos] == ' ' || content[pos] == '\t'))
        {
            pos++;
        }

        return pos + commentPrefix.Length <= content.Length &&
               string.Compare(content, pos, commentPrefix, 0, commentPrefix.Length, StringComparison.Ordinal) == 0;
    }
}
