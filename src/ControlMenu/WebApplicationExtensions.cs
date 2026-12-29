using ControlMenu.Common.Paths;
using ControlMenu.Modules.Imaging.Services;
using Microsoft.Extensions.FileProviders;

namespace ControlMenu;

/// <summary>
/// The web side of the app: what it needs to serve its pages, and the order it serves them in.
/// Taken out of Program.cs so that a test can start a host with exactly this and ask it for a page
/// (see StartedHostTests), as ServiceCollectionExtensions does for the services.
/// </summary>
public static class WebApplicationExtensions
{
    public static IServiceCollection AddControlMenuPages(this IServiceCollection services)
    {
        // Blazor Server
        services.AddRazorComponents()
            .AddInteractiveServerComponents()
            .AddHubOptions(options =>
            {
                // Icon Converter ships image bytes (base64) over the SignalR circuit;
                // default 32KB cap rejects anything but a tiny image. The file picker refuses files over
                // 24 MB (largestPickedFile in file-picker.js), which are 32,000,000 bytes as base64.
                options.MaximumReceiveMessageSize = 32 * 1024 * 1024; // 32 MB
            });
        return services;
    }

    /// <summary>Call once, before the host starts to listen.</summary>
    public static WebApplication UseControlMenuPages(this WebApplication app)
    {
        var pageCopies = PreparePageCopies(WebCopy.FolderIn(app.Services.GetRequiredService<IDataPathResolver>()), app.Logger);

        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Error");
        }

        // An address of its own, which goes nowhere else: only the page copies are served there, and
        // not what an older version left in wwwroot/temp.
        app.Map(new PathString(WebCopy.Address), copies =>
        {
            if (pageCopies is not null)
                copies.UseStaticFiles(new StaticFileOptions { FileProvider = pageCopies });
        });
        app.UseStaticFiles();
        app.UseAntiforgery();
        app.MapRazorComponents<Components.App>()
            .AddInteractiveServerRenderMode();
        return app;
    }

    /// <summary>
    /// Makes the folder of the page copies if it is missing, and empties it. Null if there is none:
    /// then the imaging pages work without previews and say so.
    /// </summary>
    private static PhysicalFileProvider? PreparePageCopies(string path, ILogger logger)
    {
        try
        {
            var folder = Directory.CreateDirectory(path);
            DeleteLeftoverPictures(folder, logger);
            return new PhysicalFileProvider(folder.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The imaging pages have no previews, because their folder cannot be made: {Folder}", path);
            return null;
        }
    }

    /// <summary>
    /// The imaging pages delete their pictures when the page is left. After a hard end (a killed
    /// process, Windows shutting down) nobody does, so whatever lies there when the app starts
    /// belongs to no page. Only the files of that one folder go.
    /// </summary>
    private static void DeleteLeftoverPictures(DirectoryInfo folder, ILogger logger)
    {
        try
        {
            foreach (var file in folder.GetFiles())
            {
                try
                {
                    file.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(ex, "Could not delete a picture left by an earlier run: {File}", file.FullName);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not look for pictures left by an earlier run in {Folder}", folder.FullName);
        }
    }
}
