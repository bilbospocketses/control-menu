using ControlMenu.Data.Enums;

namespace ControlMenu.Services;

public enum UpdateOutcome { Installed, Failed, NeedsUnverifiedConfirmation }

public record UpdateResult(
    bool Success,
    string? NewVersion,
    string? ErrorMessage,
    StaleUrlAction? UrlAction,
    UpdateOutcome Outcome = UpdateOutcome.Installed,
    string? ConfirmTool = null,
    string? ConfirmVersion = null,
    string? ConfirmHost = null,
    string? ConfirmMissingSigner = null, // who signs this tool, although this download is not signed
    bool ConfirmChecksumPublished = false, // the maker publishes checksums, but none was found for this download
    string? ConfirmChecksumProblem = null, // or this is why it could not be compared
    string? ConfirmSignatureProblem = null); // why the signature could not be read, if that is why none was found
