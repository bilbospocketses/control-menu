using ControlMenu.Services.Verification;

namespace ControlMenu.Tests.Services.Verification;

/// <summary>
/// The real inspector on real files: whether Windows still tells a file without a signature from one that
/// could not be read. Its texts depend on its language, so only that there is one is looked at.
/// </summary>
public sealed class WindowsAuthenticodeInspectorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cm-sig-").FullName;
    private readonly string _unsigned;

    public WindowsAuthenticodeInspectorTests()
    {
        // This test DLL is a real program file, and nobody signs it.
        _unsigned = Path.Combine(_dir, "unsigned.dll");
        File.Copy(typeof(WindowsAuthenticodeInspectorTests).Assembly.Location, _unsigned);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static void AssertCouldNotBeRead(AuthenticodeInfo info)
    {
        Assert.Equal((false, false, null), (info.IsSigned, info.IsTrusted, info.SubjectCn));
        Assert.False(string.IsNullOrWhiteSpace(info.ReadProblem));
    }

    [Fact]
    public void AProgramWithoutASignature_HasNoReadProblem()
    {
        Assert.Equal(new AuthenticodeInfo(false, false, null), new WindowsAuthenticodeInspector().Inspect(_unsigned));
    }

    [Fact]
    public void AProgramThatIsHeldOpen_HasOne()
    {
        using var held = new FileStream(_unsigned, FileMode.Open, FileAccess.Read, FileShare.None);

        AssertCouldNotBeRead(new WindowsAuthenticodeInspector().Inspect(_unsigned));
    }

    [Fact]
    public void AProgramThatIsNotThere_HasOne()
    {
        AssertCouldNotBeRead(new WindowsAuthenticodeInspector().Inspect(Path.Combine(_dir, "gone.dll")));
    }
}
