namespace ControlMenu.Services.Verification;

/// <param name="ReadProblem">Why the signature could not be read: the system's message. Null for a signed file,
/// for one without a signature, and on every system but Windows.</param>
public record AuthenticodeInfo(bool IsSigned, bool IsTrusted, string? SubjectCn, string? ReadProblem = null);

public interface IAuthenticodeInspector
{
    /// <summary>Read Authenticode state for a file. Non-Windows / unsigned -> IsSigned=false.</summary>
    AuthenticodeInfo Inspect(string filePath);
}
