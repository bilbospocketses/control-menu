using System.Security.Cryptography;
using ControlMenu.Modules;
using ControlMenu.Services.Verification;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.Logging;

namespace ControlMenu.Tests.Services.Verification;

public class ArtifactVerifierAuthenticodeTests
{
    private sealed class FakeInspector(AuthenticodeInfo info) : IAuthenticodeInspector
    {
        public AuthenticodeInfo Inspect(string filePath) => info;
    }
    private static string TempFile()
    {
        var p = Path.Combine(Path.GetTempPath(), "cm-sig-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(p, "x");
        return p;
    }
    private static ModuleDependency AdbDep() => new()
    {
        Name = "adb", ExecutableName = "adb", VersionCommand = "adb", VersionPattern = "(.+)",
        ExpectedSigner = "CN=Google LLC", AllowedHosts = ["dl.google.com"]
    };

    [Fact]
    public void ValidGoogleSignature_Verified()
    {
        var file = TempFile();
        try
        {
            var v = new ArtifactVerifier(new FakeInspector(new(true, true, "CN=Google LLC")), new HttpClient());
            var r = v.VerifySignatures([file], AdbDep());
            Assert.True(r.Verified);
            Assert.Equal(VerificationTier.Authenticode, r.Tier);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void WrongSigner_HardFail()
    {
        var file = TempFile();
        try
        {
            var v = new ArtifactVerifier(new FakeInspector(new(true, true, "CN=Evil Corp")), new HttpClient());
            var r = v.VerifySignatures([file], AdbDep());
            Assert.False(r.Verified);
            Assert.Equal(VerificationTier.Authenticode, r.Tier);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Unsigned_FallsThroughToUnverified()
    {
        var file = TempFile();
        try
        {
            var v = new ArtifactVerifier(new FakeInspector(new(false, false, null)), new HttpClient());
            var r = v.VerifySignatures([file], AdbDep());
            Assert.Equal(VerificationTier.Unverified, r.Tier);
        }
        finally { File.Delete(file); }
    }

    /// <summary>Gives each file what stands for its name; any other file is signed by Google.</summary>
    private sealed class InspectorByName(Dictionary<string, AuthenticodeInfo> infos) : IAuthenticodeInspector
    {
        public AuthenticodeInfo Inspect(string filePath) =>
            infos.GetValueOrDefault(Path.GetFileName(filePath), new(true, true, "CN=Google LLC"));
    }

    private static readonly AuthenticodeInfo NoSignature = new(false, false, null);
    private static readonly AuthenticodeInfo InUse = new(false, false, null, "The file is in use");

    private static (VerificationResult Result, List<string> Warnings) Verify(params (string Name, AuthenticodeInfo Info)[] files)
    {
        var log = new ListLogger<ArtifactVerifier>();
        var inspector = new InspectorByName(files.ToDictionary(f => f.Name, f => f.Info));
        var result = new ArtifactVerifier(inspector, new HttpClient(), log)
            .VerifySignatures(files.Select(f => Path.Combine("new", f.Name)).ToList(), AdbDep());
        return (result, log.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Text).ToList());
    }

    [Fact]
    public void IfNoProgramHasASignature_ThereIsNoProblemToName()
    {
        var (result, warnings) = Verify(("adb.exe", NoSignature), ("a.dll", NoSignature));

        Assert.Equal(new VerificationResult(false, VerificationTier.Unverified, null, "no program is signed"), result);
        Assert.Empty(warnings);
    }

    [Fact]
    public void IfASignatureCouldNotBeRead_TheVerdictIsTheSame_AndTheCauseIsNamedAndLogged()
    {
        var (result, warnings) = Verify(("adb.exe", NoSignature), ("a.dll", InUse));

        Assert.Equal(new VerificationResult(false, VerificationTier.Unverified, null, "no program is signed",
            SignatureProblem: "The file is in use"), result);
        Assert.Equal(["The signature of a.dll of adb could not be read: The file is in use"], warnings);
    }

    [Fact]
    public void IfSeveralCouldNotBeRead_TheFirstCauseIsNamed_AndEachIsLogged()
    {
        var (result, warnings) = Verify(("adb.exe", InUse), ("a.dll", new(false, false, null, "The file is gone")));

        Assert.Equal("The file is in use", result.SignatureProblem);
        Assert.Equal(["The signature of adb.exe of adb could not be read: The file is in use",
            "The signature of a.dll of adb could not be read: The file is gone"], warnings);
    }

    [Fact]
    public void IfOnlySomeCouldNotBeRead_TheSetIsRefusedAsBefore_AndTheCauseIsLogged()
    {
        var (result, warnings) = Verify(("adb.exe", new(true, true, "CN=Google LLC")), ("a.dll", InUse));

        Assert.Equal(new VerificationResult(false, VerificationTier.Authenticode, "Authenticode",
            "no valid signature of CN=Google LLC: a.dll (signed=False, trusted=False, subject=)"), result);
        Assert.Equal(["The signature of a.dll of adb could not be read: The file is in use"], warnings);
    }

    // What Windows said on 2026-12-29 (.NET 10.0.14). The messages are given here, because each system has its own.
    [Theory]
    [InlineData(0x80092009, "Cannot find the requested object.", null)] // no signature, or a broken one
    [InlineData(0x80070020, "The process cannot access the file because it is being used by another process.",
        "The process cannot access the file because it is being used by another process")]
    [InlineData(0x80070002, "The system cannot find the file specified.", "The system cannot find the file specified")]
    public void OnlyTheNumberForNoSignature_IsNoReadProblem(uint number, string message, string? problem)
    {
        var ex = new CryptographicException(message) { HResult = unchecked((int)number) };

        Assert.Equal(problem, WindowsAuthenticodeInspector.ReadProblemOf(ex));
    }

    [Fact]
    public void AnExceptionOfAnotherKind_IsAReadProblem_WhateverItsNumber()
    {
        var ex = new IOException("The disk is gone.", unchecked((int)0x80092009));

        Assert.Equal("The disk is gone", WindowsAuthenticodeInspector.ReadProblemOf(ex));
    }

    // IsTrustedResult — offline-tolerant revocation policy (no cert/network needed).
    [Theory]
    [InlineData(0,                       true,  "S_OK")]
    [InlineData(unchecked((int)0x800B010E), true,  "CERT_E_REVOCATION_FAILURE")]
    [InlineData(unchecked((int)0x80092013), true,  "CRYPT_E_REVOCATION_OFFLINE")]
    [InlineData(unchecked((int)0x800B010C), false, "CERT_E_REVOKED")]
    [InlineData(unchecked((int)0x80096010), false, "TRUST_E_BAD_DIGEST")]
    [InlineData(unchecked((int)0x80004005), false, "E_FAIL (arbitrary non-zero)")]
    public void IsTrustedResult_PolicyTable(int hr, bool expected, string label)
    {
        _ = label; // for test name readability only
        Assert.Equal(expected, WindowsAuthenticodeInspector.IsTrustedResult(hr));
    }

    // Empirical coverage of the real WindowsAuthenticodeInspector P/Invoke path.
    [Fact]
    public void RealInspector_UnsignedFile_IsSignedFalse()
    {
        if (!OperatingSystem.IsWindows())
        {
            // Non-Windows: inspector short-circuits; still returns IsSigned=false.
            var inspector = new WindowsAuthenticodeInspector();
            var p = Path.Combine(Path.GetTempPath(), "cm-sig-nonsig-" + Guid.NewGuid().ToString("N") + ".dll");
            File.WriteAllBytes(p, [0x4D, 0x5A, 0x00, 0x00]); // MZ header, unsigned
            try
            {
                var info = inspector.Inspect(p);
                Assert.False(info.IsSigned);
            }
            finally { File.Delete(p); }
            return;
        }

        // Windows: write random bytes — no embedded Authenticode sig → IsSigned must be false.
        var path = Path.Combine(Path.GetTempPath(), "cm-sig-rnd-" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllBytes(path, new byte[512]);
        try
        {
            var info = new WindowsAuthenticodeInspector().Inspect(path);
            Assert.False(info.IsSigned);
        }
        finally { File.Delete(path); }
    }
}
