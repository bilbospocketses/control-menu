using System.Text.Json;
using ControlMenu.Modules.Imaging.Pages;
using Microsoft.JSInterop;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// The browser's part of the imaging pages: its dialogs to open and to save a file. It answers in
/// JSON, as a browser does, because most of the pages keep the type of the answer to themselves,
/// and bUnit's own stand-in needs that type.
/// </summary>
internal sealed class StandInBrowser : IJSRuntime
{
    /// <summary>Whether it has the dialogs, as Chrome and Edge do. Without them the pages have a path field.</summary>
    public bool HasDialogs { get; init; }

    /// <summary>What the next "open" dialog gives; null is a canceled one.</summary>
    public (string Name, byte[] Bytes)? Picked { get; set; }

    /// <summary>What the last "save" dialog wrote.</summary>
    public byte[]? Saved { get; private set; }

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, default, args);

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        object? answer = identifier switch
        {
            "hasFileSystemAccess" => HasDialogs,
            "filePickerOpen" => Picked is { } file ? new FilePickerResult(file.Name, Convert.ToBase64String(file.Bytes)) : null,
            "filePickerSave" or "filePickerSaveAs" => Save((string)args![0]!, (string)args[1]!),
            "getElementRect" => new ElementRect(16, 16, 16, 16),
            _ => null,
        };
        return ValueTask.FromResult(JsonSerializer.Deserialize<TValue>(JsonSerializer.Serialize(answer))!);
    }

    private string Save(string name, string base64)
    {
        Saved = Convert.FromBase64String(base64);
        return name;
    }
}
