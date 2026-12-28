using ControlMenu.Modules;

namespace ControlMenu.Services.Verification;

public interface IArtifactVerifier
{
    /// <summary>Looks at the download itself: the known hash, else the one that its maker publishes.</summary>
    Task<VerificationResult> VerifyAsync(
        string filePath, ModuleDependency dep, string version, CancellationToken ct);

    /// <summary>
    /// Looks at the programs of an unpacked download whose hash is not known, before one of them runs.
    /// Each must be signed by <see cref="ModuleDependency.ExpectedSigner"/>: a program loads its DLLs at
    /// its first start. <see cref="VerificationTier.Unverified"/> only if none is signed at all.
    /// </summary>
    VerificationResult VerifySignatures(IReadOnlyList<string> programs, ModuleDependency dep);
}
