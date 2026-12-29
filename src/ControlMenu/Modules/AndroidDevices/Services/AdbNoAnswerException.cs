namespace ControlMenu.Modules.AndroidDevices.Services;

/// <summary>Only for a restart: it can have been sent, because a device that restarts may not answer any more.</summary>
public sealed class AdbNoAnswerException() : Exception("adb gave no answer in time");
