using System.Text.RegularExpressions;

namespace ControlMenu.Modules.Jellyfin.Services;

/// <summary>What <see cref="ComposeParser"/> needs to know about one service.</summary>
internal sealed class ComposeService(string name)
{
    public string Name { get; } = name;
    public string? ContainerName { get; set; }
    public string? Image { get; set; }

    /// <summary>The host side of the <c>/config</c> mount.</summary>
    public string? ConfigHostPath { get; set; }

    /// <summary>There is or may be a <c>/config</c> mount, in a form that is not read here.</summary>
    public bool ConfigUnreadable { get; set; }

    /// <summary><c>extends</c> or <c>&lt;&lt;</c>: some of its settings stand somewhere else.</summary>
    public bool Inherits { get; set; }

    /// <summary>The keys seen so far; YAML allows each only once.</summary>
    public HashSet<string> Keys { get; } = [];

    public bool MountsConfig => ConfigHostPath is not null || ConfigUnreadable;

    public bool IsCalledJellyfin =>
        new[] { Name, ContainerName, Image }.Any(v => v?.Contains("jellyfin", StringComparison.OrdinalIgnoreCase) == true);
}

/// <summary>
/// Splits a compose file into its services by indentation, as YAML does: a service is a key one
/// level below <c>services</c>, and only the keys one level below it are its own. Every service
/// starts empty, so nothing of one can end up in the next.
/// </summary>
/// <remarks>
/// This is not a YAML reader. It knows the usual layout, and refuses with a
/// <see cref="FormatException"/> what it cannot place, because the container it finds is stopped.
/// </remarks>
internal static partial class ComposeServices
{
    public static IReadOnlyList<ComposeService> Read(IReadOnlyList<string> lines)
    {
        var services = new List<ComposeService>();
        ComposeService? service = null;
        string? property = null;         // the key of the service whose value is being read
        int? rootIndent = null, serviceIndent = null, propertyIndent = null;
        int? blockIndent = null;         // of the line that opened a text block (| or >)
        bool inServices = false, servicesSeen = false;

        for (var number = 1; number <= lines.Count; number++)
        {
            var raw = lines[number - 1];
            var indent = raw.Length - raw.TrimStart(' ').Length;

            if (blockIndent is { } block)
            {
                if (string.IsNullOrWhiteSpace(raw) || indent > block) continue;
                blockIndent = null;
            }

            var text = StripComment(raw).Trim();
            if (text.Length == 0) continue;
            FormatException Refuse(string why) => new($"line {number}: {why}");

            if (raw[indent] == '\t') throw Refuse("a tab is used for indentation");
            if (rootIndent is null && (text == "---" || text[0] == '%')) continue;
            if (text == "---" || text.StartsWith("--- ")) throw Refuse("a second document starts here");
            if (text == "...") continue;

            rootIndent ??= indent;
            if (indent < rootIndent) throw Refuse("the indentation does not fit");

            var isItem = text == "-" || text.StartsWith("- ");
            var item = isItem ? text[1..].Trim() : text;
            var isKey = TryReadKey(text, out var key, out var value);
            if (TextBlock().IsMatch(TryReadKey(item, out _, out var itemValue) ? itemValue : isItem ? item : ""))
                blockIndent = indent;

            if (indent == rootIndent)
            {
                // A list, or the end of a bracket, belongs to the key above it.
                if (!isKey && (inServices || text[0] is not ('-' or ']' or '}'))) throw Refuse("a key is expected");
                if (!isKey) continue;

                inServices = key == "services";
                service = null;
                property = null;
                if (!inServices) continue;
                if (servicesSeen) throw Refuse("a second \"services\"");
                if (!StartsBelow(value)) throw Refuse("the services have to follow on their own lines");
                servicesSeen = true;
                continue;
            }

            if (!inServices) continue;

            serviceIndent ??= indent;
            if (indent < serviceIndent) throw Refuse("the indentation does not fit");
            if (indent == serviceIndent)
            {
                if (!isKey || !StartsBelow(value)) throw Refuse("a service name with its settings below it is expected");
                if (services.Any(s => s.Name == key)) throw Refuse($"a second service \"{key}\"");
                service = new ComposeService(key);
                services.Add(service);
                property = null;
                propertyIndent = null;
                continue;
            }

            propertyIndent ??= indent;
            if (indent < propertyIndent) throw Refuse("the indentation does not fit");
            // A list may stand at the same indentation as its key.
            if (indent == propertyIndent && !isItem)
            {
                if (!isKey && text[0] is ']' or '}') continue;
                if (!isKey) throw Refuse("a key is expected");
                if (!service!.Keys.Add(key)) throw Refuse($"a second \"{key}\" in one service");
                property = key;
                ReadProperty(service, key, value);
                continue;
            }

            if (property is "container_name" or "image") throw Refuse($"the value of \"{property}\" has to stand on one line");
            if (property == "volumes") ReadVolume(service!, isItem, item);
        }

        return services;
    }

    private static void ReadProperty(ComposeService service, string key, string value)
    {
        switch (key)
        {
            case "container_name":
                service.ContainerName = ReadScalar(value);
                break;
            case "image":
                service.Image = ReadScalar(value);
                break;
            case "extends" or "<<":
                service.Inherits = true;
                break;
            case "volumes" when !StartsBelow(value):
                // A list in brackets that is complete and does not name the folder is harmless.
                service.ConfigUnreadable = !value.EndsWith(']') || value.Contains("/config") || value.Contains('*');
                break;
        }
    }

    private static void ReadVolume(ComposeService service, bool isItem, string item)
    {
        if (TryReadKey(item, out var key, out var value))
        {
            // The long form: type, source and target, each on a line of its own.
            if (key is "target" or "dst" or "destination" && IsConfigFolder(ReadScalar(value))) service.ConfigUnreadable = true;
            return;
        }

        if (!isItem || item.StartsWith('{') || item.StartsWith('*'))
        {
            if (item.Contains("/config") || item.StartsWith('*')) service.ConfigUnreadable = true;
            return;
        }

        var mount = ReadScalar(item) ?? "";
        var separator = FindMountSeparator(mount);
        // Behind the container side there can be options like :ro, :rw
        if (!IsConfigFolder(separator > 0 ? mount[(separator + 1)..].Split(':')[0] : mount)) return;

        if (separator > 0 && service.ConfigHostPath is null) service.ConfigHostPath = mount[..separator];
        else service.ConfigUnreadable = true; // a second mount, or one without a host side
    }

    private static bool IsConfigFolder(string? path) => path?.TrimEnd('/') == "/config";

    /// <summary>True when a key has no value on its own line, apart from an anchor's name.</summary>
    private static bool StartsBelow(string value) => value.Length == 0 || Anchor().IsMatch(value);

    /// <summary>
    /// Splits <c>key: value</c>. The colon needs a space or the end of the line behind it, so
    /// <c>C:/media:/media</c> is no key.
    /// </summary>
    private static bool TryReadKey(string text, out string key, out string value)
    {
        key = value = "";
        if (text.Length == 0) return false;

        var start = 0; // where the colon can be
        if (text[0] is '"' or '\'')
        {
            var end = text.IndexOf(text[0], 1);
            if (end < 0) return false;
            key = text[1..end];
            start = end + 1;
            if (key.Contains('\\') || !text[start..].TrimStart().StartsWith(':')) return false;
        }
        else if ("[]{}&*!|>%@`,".Contains(text[0]) || text[0] is '-' or '?' && (text.Length == 1 || text[1] == ' '))
        {
            return false;
        }

        for (var i = start; i < text.Length; i++)
        {
            if (text[i] != ':' || (i + 1 < text.Length && text[i + 1] is not (' ' or '\t'))) continue;
            if (start == 0) key = text[..i].TrimEnd();
            value = text[(i + 1)..].Trim();
            return key.Length > 0;
        }
        return false;
    }

    /// <summary>Cuts off a comment: a <c>#</c> outside quotes, at the beginning or behind a space.</summary>
    private static string StripComment(string line)
    {
        var quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            var startsWord = i == 0 || line[i - 1] is ' ' or '\t';
            if (quote != '\0')
            {
                if (quote == '"' && c == '\\') i++;
                else if (c == quote) quote = '\0';
            }
            else if (c == '#' && startsWord)
            {
                return line[..i];
            }
            else if (c is '"' or '\'' && (startsWord || line[i - 1] is '[' or '{' or ','))
            {
                quote = c;
            }
        }
        return line;
    }

    /// <summary>
    /// A value without the quotes around it; null when it is empty. Anything behind the closing
    /// quote is left in place, so that the check of the value refuses it.
    /// </summary>
    private static string? ReadScalar(string value)
    {
        if (value is "" or "~" or "null") return null;
        if (value.Length > 1 && value[0] is '"' or '\'' && value.IndexOf(value[0], 1) == value.Length - 1) value = value[1..^1];
        return value.Length == 0 ? null : value;
    }

    private static int FindMountSeparator(string mount)
    {
        // Find the colon that separates host:container (not the Windows drive letter colon)
        for (int i = 1; i < mount.Length - 1; i++)
        {
            if (mount[i] == ':' && mount[i + 1] == '/')
            {
                // Skip Windows drive letter (e.g., C:/)
                if (i == 1 && char.IsLetter(mount[0]))
                    continue;
                return i;
            }
        }
        // No ":<path>" found — don't use LastIndexOf as it matches option colons (:ro, :rw)
        return -1;
    }

    [GeneratedRegex(@"\A&\S+\z")]
    private static partial Regex Anchor();

    [GeneratedRegex(@"\A([&!]\S*\s+)*[|>][-+0-9]*\z")]
    private static partial Regex TextBlock();
}
