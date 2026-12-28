using System.Text;
using System.Text.Json.Nodes;
using ControlMenu.Services.Verification;

namespace ControlMenu.Tests.Services.Verification;

public class UpstreamChecksumTests
{
    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    // https://www.sqlite.org/download.html as it was on 2026-12-25, without its first script block (menus and search).
    private static string SqlitePage => Fixture("sqlite-download-2026-12-25.html");

    private const string SqliteFile = "sqlite-tools-win-x64-3550000.zip";
    private const string SqliteHash = "44f171f4e6a60b71f07863c30047862cf0a0d0dc980e9db2c11bb14ed447d890";

    private static string? HashOnPage(string page, string file = SqliteFile) =>
        UpstreamChecksum.ExtractExpectedHash(ChecksumFormat.SqliteDownloadPage, page, file);

    [Theory]
    [InlineData(SqliteFile, SqliteHash)]
    [InlineData("sqlite-tools-linux-x64-3550000.zip", "e719dd809f30c717a08802d24005ad1d37db02815622c0500ec175342c1b52f8")]
    [InlineData("sqlite-tools-win-x64-3530000.zip", null)]
    [InlineData("tools-win-x64-3550000.zip", null)]
    public void SqlitePage_GivesTheHashOfExactlyThisFile(string file, string? hash)
    {
        Assert.Equal(hash, HashOnPage(SqlitePage, file));
    }

    [Fact]
    public void SqlitePage_TheProductListDecides_NotTheTextForPeople()
    {
        var other = new string('a', 64);
        Assert.Equal(SqliteHash, HashOnPage(SqlitePage.Replace($"SHA3-256: {SqliteHash}", $"SHA3-256: {other}")));
        Assert.Equal(other, HashOnPage(SqlitePage.Replace($",{SqliteHash}", $",{other}")));
        Assert.Null(HashOnPage(SqlitePage.Replace("PRODUCT,", "")));
        Assert.Null(HashOnPage(SqlitePage.Replace($",{SqliteHash}", ",44f1")));
    }

    // The file as ImageMagick published it for 7.1.2-25: one line, a sigstore bundle around the statement.
    [Fact]
    public void InToto_ExtractsSha256ForNamedAsset()
    {
        var hash = UpstreamChecksum.ExtractExpectedHash(
            ChecksumFormat.InTotoJsonl,
            Fixture("imagemagick.intoto.jsonl"),
            "ImageMagick-7.1.2-25-portable-Q8-x64.7z");
        Assert.Equal("ff7c559f51bad365e3662f004aaed0e18c937d110f6e01183363602c07246e40", hash);
    }

    [Fact]
    public void UnknownAsset_ReturnsNull()
    {
        var hash = UpstreamChecksum.ExtractExpectedHash(
            ChecksumFormat.InTotoJsonl, Fixture("imagemagick.intoto.jsonl"), "not-present.7z");
        Assert.Null(hash);
    }

    private const string Q8 = "ImageMagick-7.1.2-25-portable-Q8-x64.7z";
    private const string Q8Hash = "ff7c559f51bad365e3662f004aaed0e18c937d110f6e01183363602c07246e40";

    private static string? HashOfQ8(string list) => UpstreamChecksum.ExtractExpectedHash(ChecksumFormat.InTotoJsonl, list, Q8);

    /// <summary>The published file with a change in its envelope or in the statement in it.</summary>
    private static string Published(Action<JsonNode>? inEnvelope = null, Func<string, string>? inStatement = null)
    {
        var bundle = JsonNode.Parse(Fixture("imagemagick.intoto.jsonl"))!;
        var envelope = bundle["dsseEnvelope"]!;
        if (inStatement is not null)
        {
            var statement = Encoding.UTF8.GetString(Convert.FromBase64String((string)envelope["payload"]!));
            var changed = inStatement(statement);
            Assert.NotEqual(statement, changed);
            envelope["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(changed));
        }
        inEnvelope?.Invoke(envelope);
        return bundle.ToJsonString();
    }

    [Fact]
    public void InToto_GivesTheHashInThePayload_AndNoOther()
    {
        // A changed list gives the changed hash, so the real download is refused and never taken as checked.
        var other = new string('a', 64);
        Assert.Equal(other, HashOfQ8(Published(inStatement: s => s.Replace(Q8Hash, other))));
    }

    private static readonly Dictionary<string, string> UnusableLists = new()
    {
        { "payload cut off", Published(e => e["payload"] = ((string)e["payload"]!)[..1001]) },
        { "payload that is not Base64", Published(e => e["payload"] = "%%%") },
        { "payload that is a number", Published(e => e["payload"] = 5) },
        { "no payload", Published(e => ((JsonObject)e).Remove("payload")) },
        { "another payload type", Published(e => e["payloadType"] = "application/json") },
        { "no payload type", Published(e => ((JsonObject)e).Remove("payloadType")) },
        { "statement that is not JSON", Published(inStatement: s => s[..500]) },
        { "statement that is a text", Published(inStatement: _ => "\"x\"") },
        { "subject that is no list", Published(inStatement: _ => "{\"subject\": 5}") },
        { "digest that is no hash", Published(inStatement: s => s.Replace(Q8Hash, "abc")) },
        { "digest that is a number", Published(inStatement: s => s.Replace($"\"{Q8Hash}\"", "5")) },
        { "envelope that is a text", "{\"dsseEnvelope\": \"x\"}" },
        { "line that is not JSON", "<html>not found</html>" },
        { "line that is a list", "[1, 2]" },
        { "nothing", "" },
    };

    public static TheoryData<string> Unusable => new(UnusableLists.Keys);

    [Theory]
    [MemberData(nameof(Unusable))]
    public void InToto_GivesNoHash_AndNoException_ForAListItCannotUse(string what)
    {
        Assert.Null(HashOfQ8(UnusableLists[what]));
    }

    [Fact]
    public void InToto_DoesNotTakeAnUnknownEnvelope_ForABareStatement()
    {
        var both = JsonNode.Parse(Published(e => e["payloadType"] = "application/json"))!;
        both["subject"] = JsonNode.Parse($$"""[{"name": "{{Q8}}", "digest": {"sha256": "{{Q8Hash}}" } }]""");
        Assert.Null(HashOfQ8(both.ToJsonString()));
    }

    [Fact]
    public void InToto_ReadsABareStatementToo_AndGoesOnAfterABrokenLine()
    {
        var bare = $$"""{"subject": [{"digest": 5}, {"name": 5}, {"name": "{{Q8}}", "digest": {"sha256": "{{Q8Hash.ToUpperInvariant()}}" } }]}""";
        Assert.Equal(Q8Hash, HashOfQ8(bare));
        Assert.Equal(Q8Hash, HashOfQ8("{broken\n" + bare));
        Assert.Equal(Q8Hash, HashOfQ8("{broken\n" + Published(e => e["signatures"] = new JsonArray())));
    }
}
