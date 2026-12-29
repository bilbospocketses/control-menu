namespace ControlMenu.Modules.AndroidDevices.Services;

/// <summary>adb refused a command, or gave no answer in time. The message goes into the log: it never holds a PIN.</summary>
public sealed class AdbCommandException(string message) : Exception(message);
