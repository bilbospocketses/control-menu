using ControlMenu.Modules.Cameras.Network;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;

namespace ControlMenu.Tests.Modules.Cameras.Network;

/// <summary>
/// A camera must not be able to pass our requests on to another address. Uses the app's real
/// service registration, because that is where following redirects is switched off.
/// </summary>
public class CameraHttpRedirectTests
{
    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControlMenuServices(new TestPathResolver(
            Path.Combine(Path.GetTempPath(), "cm-redirect-" + Guid.NewGuid().ToString("N"))));
        return services.BuildServiceProvider();
    }

    private static LoopbackHttpServer RedirectTo(LoopbackHttpServer target, string status) =>
        new(status, $"Location: http://127.0.0.1:{target.Port}/capture\r\n");

    [Theory]
    [InlineData("302 Found")]
    [InlineData("307 Temporary Redirect")]
    [InlineData("308 Permanent Redirect")]
    public async Task Onvif_DoesNotFollowARedirect(string status)
    {
        using var other = new LoopbackHttpServer("200 OK", body:
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body/></s:Envelope>");
        using var camera = RedirectTo(other, status);
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var sut = scope.ServiceProvider.GetRequiredService<IOnvifClient>();

        var ex = await Record.ExceptionAsync(() => AsyncSignal.ArrivesAsync(sut.GetProfilesAsync(
            $"http://127.0.0.1:{camera.Port}/onvif/device_service", "admin", "secret", default)));

        Assert.Equal(0, other.Requests);
        Assert.Equal(1, camera.Requests);
        Assert.Contains("redirect", Assert.IsType<OnvifSoapFaultException>(ex).Message);
    }

    [Fact]
    public async Task HikvisionIsapi_DoesNotFollowARedirect()
    {
        using var other = new LoopbackHttpServer("200 OK", body: "<DeviceInfo><deviceName>Other</deviceName></DeviceInfo>");
        using var camera = RedirectTo(other, "307 Temporary Redirect");
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var sut = scope.ServiceProvider.GetRequiredService<IHikvisionIsapiClient>();

        var info = await AsyncSignal.ArrivesAsync(
            sut.GetDeviceInfoAsync("127.0.0.1", camera.Port, "admin", "secret", default));

        Assert.Equal(0, other.Requests);
        Assert.Equal(1, camera.Requests);
        Assert.Null(info);
    }
}
