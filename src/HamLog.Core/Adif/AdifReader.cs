using System.Text;

namespace HamLog.Core.Adif;

public sealed class AdifDocument
{
    public AdifRecord Header { get; internal set; } = new();

    public List<AdifRecord> Records { get; } = [];

    public List<string> Warnings { get; } = [];
}

public sealed class AdifRecord
{
    public Dictionary<string, string> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? Get(string name) =>
        Fields.TryGetValue(name, out var value) ? value : null;

    public string? this[string name] => Get(name);

    public bool TryGet(string name, out string value) => Fields.TryGetValue(name, out value!);

    public void Set(string name, string value) => Fields[name.Trim().ToUpperInvariant()] = value;
}

public static class AdifReader
{
    /// <summary>
    /// Reads an ADIF file. UTF-8 is used when valid, otherwise the file is read as Latin-1 so
    /// older logs with accented characters still import cleanly.
    /// </summary>
    public static AdifDocument ReadFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return Read(DecodeText(bytes));
    }

    public static AdifDocument Read(string text)
    {
        var document = new AdifDocument();
        var pending = new AdifRecord();
        var inHeader = true;
        var index = 0;
        var warningCount = 0;

        void Warn(string message)
        {
            if (warningCount++ >= 100) return;
            document.Warnings.Add(message);
        }

        void FinishRecord()
        {
            if (pending.Fields.Count == 0) return;

            if (inHeader)
            {
                // A file without an <EOH>. Move any header-only fields out of the first record.
                var headerTags = new[] { "ADIF_VER", "CREATED_BY", "PROGRAMID", "PROGRAMVERSION", "CREATED_TIMESTAMP" };
                foreach (var tag in headerTags)
                {
                    if (pending.Fields.TryGetValue(tag, out var value))
                    {
                        document.Header.Fields[tag] = value;
                        pending.Fields.Remove(tag);
                    }
                }

                inHeader = false;
            }

            if (pending.Fields.Count > 0)
            {
                document.Records.Add(pending);
            }

            pending = new AdifRecord();
        }

        while (index < text.Length)
        {
            if (text[index] != '<')
            {
                index++;
                continue;
            }

            var close = text.IndexOf('>', index + 1);
            if (close < 0)
            {
                Warn("Unterminated ADIF tag near the end of the file.");
                break;
            }

            var spec = text[(index + 1)..close].Trim();
            index = close + 1;

            if (spec.Equals("EOH", StringComparison.OrdinalIgnoreCase))
            {
                document.Header = pending;
                pending = new AdifRecord();
                inHeader = false;
                continue;
            }

            if (spec.Equals("EOR", StringComparison.OrdinalIgnoreCase))
            {
                FinishRecord();
                continue;
            }

            if (spec.Length == 0)
            {
                continue;
            }

            var parts = spec.Split(':');
            var name = parts[0].Trim().ToUpperInvariant();
            if (name.Length == 0 || !name.All(c => char.IsLetterOrDigit(c) || c == '_'))
            {
                Warn($"Ignored malformed tag '<{spec}>'.");
                continue;
            }

            int? declaredLength = null;
            if (parts.Length > 1 && int.TryParse(parts[1], out var parsedLength) && parsedLength >= 0)
            {
                declaredLength = parsedLength;
            }
            else if (parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]))
            {
                Warn($"Invalid length in tag '<{spec}>'; reading to the next tag.");
            }

            string value;
            if (declaredLength.HasValue)
            {
                var start = index;
                var end = AdvanceCodePoints(text, index, declaredLength.Value, out var complete);
                if (!complete)
                {
                    Warn($"Field '{name}' length {declaredLength.Value} exceeds the remaining data; truncated.");

                    // The length is malformed. Stop at the next tag so the terminator is not
                    // swallowed into the field value.
                    var nextTag = text.IndexOf('<', start);
                    end = nextTag >= 0 ? nextTag : text.Length;
                }

                value = text[start..end];
                index = end;
            }
            else
            {
                var next = text.IndexOf('<', index);
                if (next < 0) next = text.Length;
                value = text[index..next].Trim();
                index = next;
            }

            pending.Fields[name] = value;
        }

        if (pending.Fields.Count > 0)
        {
            if (inHeader && pending.Fields.ContainsKey("CALL"))
            {
                FinishRecord();
            }
            else if (inHeader)
            {
                document.Header = pending;
            }
            else
            {
                document.Records.Add(pending);
            }
        }

        return document;
    }

    public static int CountCodePoints(string value)
    {
        var count = 0;
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) i++;
            count++;
        }

        return count;
    }

    private static int AdvanceCodePoints(string text, int start, int count, out bool complete)
    {
        var position = start;
        complete = true;
        for (var i = 0; i < count; i++)
        {
            if (position >= text.Length)
            {
                complete = false;
                break;
            }

            if (char.IsHighSurrogate(text[position]) &&
                position + 1 < text.Length &&
                char.IsLowSurrogate(text[position + 1]))
            {
                position += 2;
            }
            else
            {
                position++;
            }
        }

        return position;
    }

    private static string DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2).TrimStart('\uFEFF');
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2).TrimStart('\uFEFF');
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes).TrimStart('\uFEFF');
        }
    }
}
