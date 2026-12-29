using System.Security.Cryptography;
using System.Text.Json;
using ControlMenu.Modules;

namespace ControlMenu.Services.Verification;

public sealed class ArtifactVerifier(IAuthenticodeInspector authenticode, HttpClient http, ILogger<ArtifactVerifier>? logger = null)
    : IArtifactVerifier
{
    /// <summary>Not every system can compute SHA-3. Tests hand in one that cannot.</summary>
    internal bool HasSha3 { get; init; } = SHA3_256.IsSupported;

    // Stored for T2 (http) and T3 (authenticode) added in Tasks 4-5.
    private readonly IAuthenticodeInspector _authenticode = authenticode;
    private readonly HttpClient _http = http;

    public async Task<VerificationResult> VerifyAsync(
        string filePath, ModuleDependency dep, string version, CancellationToken ct)
    {
        // T1 - pinned hash
        if (dep.KnownHashes.TryGetValue(version, out var expected))
        {
            var actual = await HashHexAsync(filePath, ChecksumAlgorithm.Sha256, ct);
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
                ? new VerificationResult(true, VerificationTier.PinnedHash, "SHA-256", $"pinned {version}")
                : new VerificationResult(false, VerificationTier.PinnedHash, "SHA-256",
                    $"pinned hash mismatch (expected {expected}, got {actual})");
        }

        // T2 - upstream checksum
        string? problem = null;
        if (dep.Checksum is { } src && dep.AllowedHosts.Length > 0)
        {
            try
            {
                if (src.Algorithm == ChecksumAlgorithm.Sha3_256 && !HasSha3)
                {
                    // Cannot verify this tier -> fall through.
                    problem = "This system cannot check the kind of checksum the maker publishes.";
                    logger?.LogWarning("The checksum of {Tool} {Version} was not checked: this system has no SHA-3", dep.Name, version);
                }
                else
                {
                    var url = src.UrlOrTemplate.Replace("{version}", version);
                    var payload = await _http.GetStringAsync(url, ct);
                    // Use the artifact filename (the temp file is named after the asset) as the
                    // lookup key. The checksum-source URL's basename is a manifest/page name,
                    // NOT the artifact name, and never matches in-toto subjects or sums entries.
                    var expectedHash = UpstreamChecksum.ExtractExpectedHash(src.Format, payload, Path.GetFileName(filePath));
                    if (expectedHash is not null)
                    {
                        var actual = await HashHexAsync(filePath, src.Algorithm, ct);
                        return string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase)
                            ? new VerificationResult(true, VerificationTier.UpstreamChecksum, src.Algorithm.ToString(), "upstream checksum match")
                            : new VerificationResult(false, VerificationTier.UpstreamChecksum, src.Algorithm.ToString(),
                                $"upstream checksum mismatch (expected {expectedHash}, got {actual})");
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException
                                           or TaskCanceledException
                                           or JsonException
                                           or FormatException
                                           or UriFormatException
                                           or InvalidOperationException)
            {
                // Checksum source unreachable, URL malformed, or payload unparseable
                // -> fall through (do not hard-fail on a transient or config fault)
                problem = $"Control Menu could not read the maker's list of checksums: {ex.Message.TrimEnd('.')}.";
                logger?.LogWarning(ex, "The list of checksums of {Tool} {Version} could not be read", dep.Name, version);
            }
        }

        return new VerificationResult(false, VerificationTier.Unverified, null,
            "no cryptographic tier available", problem);
    }

    // T3 - Authenticode signer pin. Not in VerifyAsync: an archive has no signature.
    public VerificationResult VerifySignatures(IReadOnlyList<string> programs, ModuleDependency dep)
    {
        var found = programs.Select(p => (Name: Path.GetFileName(p), Info: _authenticode.Inspect(p))).ToList();
        var unread = found.Where(p => p.Info.ReadProblem is not null).ToList();
        foreach (var (name, info) in unread)
            logger?.LogWarning("The signature of {File} of {Tool} could not be read: {Problem}", name, dep.Name, info.ReadProblem);

        if (found.All(p => !p.Info.IsSigned))
            return new VerificationResult(false, VerificationTier.Unverified, null, "no program is signed",
                SignatureProblem: unread.FirstOrDefault().Info?.ReadProblem);

        var wrong = found
            .Where(p => !(p.Info is { IsSigned: true, IsTrusted: true }
                && string.Equals(p.Info.SubjectCn, dep.ExpectedSigner, StringComparison.OrdinalIgnoreCase)))
            .Select(p => $"{p.Name} (signed={p.Info.IsSigned}, trusted={p.Info.IsTrusted}, subject={p.Info.SubjectCn})")
            .ToList();
        return wrong.Count == 0
            ? new VerificationResult(true, VerificationTier.Authenticode, "Authenticode", $"signed by {dep.ExpectedSigner}")
            : new VerificationResult(false, VerificationTier.Authenticode, "Authenticode",
                $"no valid signature of {dep.ExpectedSigner}: {string.Join(", ", wrong)}");
    }

    private static async Task<string> HashHexAsync(string path, ChecksumAlgorithm algo, CancellationToken ct)
    {
        await using var fs = File.OpenRead(path);
        byte[] hash = algo switch
        {
            ChecksumAlgorithm.Sha3_256 => await SHA3_256.HashDataAsync(fs, ct),
            _                          => await SHA256.HashDataAsync(fs, ct)
        };
        return Convert.ToHexStringLower(hash);
    }
}
