using System.Net;
using System.Security.Cryptography;
using ControlMenu.Modules;
using ControlMenu.Services.Verification;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.Logging;

namespace ControlMenu.Tests.Services.Verification;

/// <summary>
/// Verifier-level T2 tests. Uses a fake <see cref="HttpMessageHandler"/> so no real network
/// access is needed — <c>HttpClient</c> itself fetches the payload, bypassing the file:// limitation.
/// </summary>
public class ArtifactVerifierChecksumTests
{
    // --- helpers ---

    private static string WriteTemp(byte[] bytes)
    {
        var p = Path.Combine(Path.GetTempPath(), "cm-t2-" + Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(p, bytes);
        return p;
    }

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>
    /// Returns an <see cref="HttpClient"/> whose only handler returns <paramref name="body"/>
    /// for any request.
    /// </summary>
    private static HttpClient FakeHttp(string body)
    {
        var handler = new FakeHttpHandler(body);
        return new HttpClient(handler);
    }

    private static ModuleDependency DepWithChecksum(ChecksumSource src, string host = "example.com") =>
        new()
        {
            Name = "t", ExecutableName = "t", VersionCommand = "t", VersionPattern = "(.+)",
            Checksum = src,
            AllowedHosts = [host]
        };

    // --- tests ---

    [Fact]
    public async Task T2_InToto_Match_Verified()
    {
        var bytes = "payload"u8.ToArray();
        var sha256 = Sha256Hex(bytes);

        // Artifact filename and checksum-URL basename deliberately DIFFER.
        // The in-toto subject matches the artifact name; the URL basename is the manifest name.
        // This proves the verifier uses Path.GetFileName(filePath), not the URL basename.
        var assetName = "mylib-1.0.0.7z";
        var jsonl = $"{{\"_type\":\"https://in-toto.io/Statement/v1\",\"subject\":[{{\"name\":\"{assetName}\",\"digest\":{{\"sha256\":\"{sha256}\"}}}}],\"predicateType\":\"https://slsa.dev/provenance/v1\",\"predicate\":{{}}}}";

        // Write artifact file named after the asset so Path.GetFileName(filePath) == assetName.
        var file = Path.Combine(Directory.CreateTempSubdirectory("cm-t2-").FullName, assetName);
        File.WriteAllBytes(file, bytes);
        try
        {
            // URL basename is "foo.intoto.jsonl" — intentionally NOT assetName.
            // If the verifier used the URL basename for the lookup, the subject match would fail.
            var url = "https://example.com/provenance/foo.intoto.jsonl";
            var src = new ChecksumSource(url, ChecksumFormat.InTotoJsonl, ChecksumAlgorithm.Sha256);

            var verifier = new ArtifactVerifier(new NullAuthenticodeInspector2(), FakeHttp(jsonl));
            var r = await verifier.VerifyAsync(file, DepWithChecksum(src), "1.0.0", default);

            Assert.True(r.Verified);
            Assert.Equal(VerificationTier.UpstreamChecksum, r.Tier);
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, recursive: true); }
    }

    [Fact]
    public async Task T2_InToto_Mismatch_HardFail()
    {
        var bytes = "payload"u8.ToArray();
        var wrongHash = Sha256Hex("different"u8.ToArray());

        var assetName = "mylib-1.0.0-mismatch.7z";
        var jsonl = $"{{\"_type\":\"https://in-toto.io/Statement/v1\",\"subject\":[{{\"name\":\"{assetName}\",\"digest\":{{\"sha256\":\"{wrongHash}\"}}}}],\"predicateType\":\"https://slsa.dev/provenance/v1\",\"predicate\":{{}}}}";

        var file = Path.Combine(Directory.CreateTempSubdirectory("cm-t2-").FullName, assetName);
        File.WriteAllBytes(file, bytes);
        try
        {
            // URL basename differs from artifact name — lookup must still resolve via artifact name.
            var url = "https://example.com/provenance/foo-mismatch.intoto.jsonl";
            var src = new ChecksumSource(url, ChecksumFormat.InTotoJsonl, ChecksumAlgorithm.Sha256);

            var verifier = new ArtifactVerifier(new NullAuthenticodeInspector2(), FakeHttp(jsonl));
            var r = await verifier.VerifyAsync(file, DepWithChecksum(src), "1.0.0", default);

            // A found-but-mismatched checksum is a hard fail — must NOT fall through to Unverified.
            Assert.False(r.Verified);
            Assert.Equal(VerificationTier.UpstreamChecksum, r.Tier);
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, recursive: true); }
    }

    [Fact]
    public async Task T2_NetworkError_FallsThrough_ToUnverified()
    {
        var file = WriteTemp("payload"u8.ToArray());
        try
        {
            var src = new ChecksumSource("https://example.com/checksums.jsonl", ChecksumFormat.InTotoJsonl, ChecksumAlgorithm.Sha256);

            var verifier = new ArtifactVerifier(new NullAuthenticodeInspector2(), FakeHttp(null!));
            var r = await verifier.VerifyAsync(file, DepWithChecksum(src), "1.0.0", default);

            // Network error must fall through; T3/Unverified is the next result (no T3 yet → Unverified).
            Assert.Equal(VerificationTier.Unverified, r.Tier);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task T2_NoChecksumConfigured_FallsThrough_ToUnverified()
    {
        var file = WriteTemp("payload"u8.ToArray());
        try
        {
            var dep = new ModuleDependency
            {
                Name = "t", ExecutableName = "t", VersionCommand = "t", VersionPattern = "(.+)"
                // no Checksum, no AllowedHosts
            };

            var verifier = new ArtifactVerifier(new NullAuthenticodeInspector2(), new HttpClient());
            var r = await verifier.VerifyAsync(file, dep, "1.0.0", default);

            Assert.False(r.Verified);
            Assert.Equal(VerificationTier.Unverified, r.Tier);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task T2_MalformedPayload_FallsThrough_ToUnverified()
    {
        // HTTP 200 but non-JSON body — JsonDocument.Parse will throw JsonException.
        // T2 must fall through to Unverified rather than propagating the exception.
        var file = WriteTemp("payload"u8.ToArray());
        try
        {
            var src = new ChecksumSource("https://example.com/checksums.jsonl", ChecksumFormat.InTotoJsonl, ChecksumAlgorithm.Sha256);

            var verifier = new ArtifactVerifier(new NullAuthenticodeInspector2(), FakeHttp("not json at all"));
            var r = await verifier.VerifyAsync(file, DepWithChecksum(src), "1.0.0", default);

            Assert.Equal(VerificationTier.Unverified, r.Tier);
        }
        finally { File.Delete(file); }
    }

    private const string NotRead = "Control Menu could not read the maker's list of checksums: ";

    /// <summary>"No checksum found" is only true if the list was read. The verdict is the same each time.</summary>
    [Theory]
    [InlineData("0000  another-file.zip\n", ChecksumFormat.Sha256SumsFile, null)]
    [InlineData(null, ChecksumFormat.Sha256SumsFile, NotRead + "simulated network failure.")]
    [InlineData("not json at all", ChecksumFormat.InTotoJsonl, null)] // it arrived, and holds nothing for this file
    public async Task WithoutAChecksum_TheReasonIsTheTrueOne_AndIsLogged(string? list, ChecksumFormat format, string? problem)
    {
        var file = WriteTemp("payload"u8.ToArray());
        try
        {
            var log = new ListLogger<ArtifactVerifier>();
            var src = new ChecksumSource("https://example.com/list", format, ChecksumAlgorithm.Sha256);

            var r = await new ArtifactVerifier(new NullAuthenticodeInspector2(), FakeHttp(list!), log).VerifyAsync(file, DepWithChecksum(src), "1.0.0", default);

            Assert.Equal((false, VerificationTier.Unverified), (r.Verified, r.Tier));
            if (problem is null) Assert.Null(r.ChecksumProblem);
            else Assert.StartsWith(problem, r.ChecksumProblem);
            Assert.Equal(problem is null ? 0 : 1, log.Entries.Count(e => e.Level == LogLevel.Warning && e.Error is not null));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task ASystemThatCannotCheckTheKind_SaysSo_AndAsksForNoList()
    {
        var file = WriteTemp("payload"u8.ToArray());
        try
        {
            var src = new ChecksumSource("https://example.com/list", ChecksumFormat.Sha256SumsFile, ChecksumAlgorithm.Sha3_256);
            var verifier = new ArtifactVerifier(new NullAuthenticodeInspector2(), FakeHttp(null!)) { HasSha3 = false };

            var r = await verifier.VerifyAsync(file, DepWithChecksum(src), "1.0.0", default);

            Assert.Equal((false, VerificationTier.Unverified), (r.Verified, r.Tier));
            Assert.Equal("This system cannot check the kind of checksum the maker publishes.", r.ChecksumProblem);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task T2_Sha256Sums_Match_Verified()
    {
        var bytes = "payload-sha256sums"u8.ToArray();
        var sha256 = Sha256Hex(bytes);
        var assetName = "myapp-2.0.0.zip";

        // SHA256SUMS format: "<hex>  <filename>"
        var sumsBody = $"{sha256}  {assetName}\n";

        var file = Path.Combine(Directory.CreateTempSubdirectory("cm-t2-").FullName, assetName);
        File.WriteAllBytes(file, bytes);
        try
        {
            var url = $"https://example.com/releases/{assetName}.SHA256SUMS";
            var src = new ChecksumSource(url, ChecksumFormat.Sha256SumsFile, ChecksumAlgorithm.Sha256);

            var verifier = new ArtifactVerifier(new NullAuthenticodeInspector2(), FakeHttp(sumsBody));
            var r = await verifier.VerifyAsync(file, DepWithChecksum(src), "2.0.0", default);

            Assert.True(r.Verified);
            Assert.Equal(VerificationTier.UpstreamChecksum, r.Tier);
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, recursive: true); }
    }
}

// Minimal inspector that reports "not signed" so T3 always falls through in these tests.
file sealed class NullAuthenticodeInspector2 : IAuthenticodeInspector
{
    public AuthenticodeInfo Inspect(string filePath) => new(false, false, null);
}

/// <summary>
/// Returns a fixed body string for any GET. Throws <see cref="HttpRequestException"/> when body
/// is null, simulating a network error.
/// </summary>
file sealed class FakeHttpHandler(string? body) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (body is null)
            throw new HttpRequestException("simulated network failure");

        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        };
        return Task.FromResult(response);
    }
}
