namespace ControlMenu.Services.Verification;

public enum VerificationTier { PinnedHash, UpstreamChecksum, Authenticode, Unverified }

/// <param name="ChecksumProblem">Why the checksum that the maker publishes could not be compared, as a sentence
/// for the user. Null if there was no such problem: the maker publishes none, or has none for this file.</param>
/// <param name="SignatureProblem">Why no signature was found, if one could not be read: the system's message, without
/// a period. Null if every file was read, and for a set that is refused.</param>
public record VerificationResult(bool Verified, VerificationTier Tier, string? Algorithm, string Detail, string? ChecksumProblem = null,
    string? SignatureProblem = null);
