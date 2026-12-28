using System.Text.Json;
using System.Text.RegularExpressions;

namespace ControlMenu.Services.Verification;

public static class UpstreamChecksum
{
    public static string? ExtractExpectedHash(ChecksumFormat format, string payload, string assetFileName)
        => format switch
        {
            ChecksumFormat.SqliteDownloadPage => SqlitePage(payload, assetFileName),
            ChecksumFormat.InTotoJsonl        => InToto(payload, assetFileName),
            ChecksumFormat.Sha256SumsFile     => Sha256Sums(payload, assetFileName),
            _ => null
        };

    private static string? SqlitePage(string html, string asset) =>
        SqliteProducts(html).FirstOrDefault(p => p.File == asset).Hash;

    /// <summary>
    /// The list for scripts that sqlite.org keeps in a comment of its download page, one line a file:
    /// <c>PRODUCT,3.55.0,2026/sqlite-tools-win-x64-3550000.zip,4676892,(SHA3-256)</c>. The path begins with
    /// the year of the release; a line with any other address is not taken.
    /// </summary>
    internal static IEnumerable<(string Path, string File, string Hash)> SqliteProducts(string html) =>
        Regex.Matches(html, @"^PRODUCT,[\d.]+,(\d{4}/([\w.\-]+)),\d+,([0-9a-fA-F]{64})\r?$", RegexOptions.Multiline)
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value.ToLowerInvariant()));

    /// <summary>
    /// One JSON object a line. ImageMagick publishes a sigstore bundle: the in-toto statement, which names
    /// each file with its hash, is Base64 in <c>dsseEnvelope.payload</c>. A line without an envelope is read
    /// as the bare statement. What cannot be read gives no hash. The signature of the bundle is not
    /// checked, so a match only says that the file is the one that the release's own list names.
    /// </summary>
    private static string? InToto(string jsonl, string asset)
    {
        foreach (var line in jsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                if (!doc.RootElement.TryGetProperty("dsseEnvelope", out var envelope))
                {
                    if (HashInStatement(doc.RootElement, asset) is { } bare) return bare;
                    continue;
                }

                if (Text(envelope, "payloadType") != "application/vnd.in-toto+json" || Text(envelope, "payload") is not { } payload)
                    continue;
                using var statement = JsonDocument.Parse(Convert.FromBase64String(payload));
                if (HashInStatement(statement.RootElement, asset) is { } hash) return hash;
            }
            catch (Exception ex) when (ex is JsonException or FormatException)
            {
                // Not JSON or not Base64: go on with the next line.
            }
        }
        return null;
    }

    private static string? HashInStatement(JsonElement statement, string asset)
    {
        if (statement.ValueKind != JsonValueKind.Object
            || !statement.TryGetProperty("subject", out var subjects) || subjects.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var subject in subjects.EnumerateArray())
        {
            if (Text(subject, "name") == asset && subject.TryGetProperty("digest", out var digest)
                && Text(digest, "sha256") is { } hash && Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z"))
                return hash.ToLowerInvariant();
        }
        return null;
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Sha256Sums(string text, string asset)
    {
        // "<hex>  <filename>" lines.
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = Regex.Match(line, @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
            if (m.Success && m.Groups[2].Value.Trim().EndsWith(asset, StringComparison.OrdinalIgnoreCase))
                return m.Groups[1].Value.ToLowerInvariant();
        }
        return null;
    }
}
