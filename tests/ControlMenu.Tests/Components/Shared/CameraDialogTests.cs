using Bunit;
using ControlMenu.Components.Shared.Cameras;
using ControlMenu.Modules.Cameras.Entities;
using ControlMenu.Modules.Cameras.Network;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Tests.TestHelpers;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Components.Shared;

/// <summary>The two windows for a camera: "Edit camera" and "Add RTSP camera manually".</summary>
public class CameraDialogTests : BunitContext
{
    private const string PasswordAlone = "Enter the user name too, or leave both empty";

    private readonly Mock<ICameraService> _cameras = new();
    private readonly Mock<IRtspProbeClient> _rtsp = new();
    private readonly List<string> _asked = [];
    private readonly Camera _porch = new() { Id = Guid.NewGuid(), Name = "Porch", IpAddress = "10.0.0.5", Port = 554 };

    public CameraDialogTests()
    {
        JSInterop.SetupVoid("controlMenu.openModal", _ => true).SetVoidResult(); // a window opens
        _rtsp.Setup(r => r.DescribeAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Callback((string url, TimeSpan _, CancellationToken _) => _asked.Add(url))
            .ReturnsAsync(new RtspDescribeResult(true, 200, "OK", null));
        Services.AddSingleton(_cameras.Object);
        Services.AddSingleton(_rtsp.Object);
    }

    private static AngleSharp.Dom.IElement Field<T>(IRenderedComponent<T> cut, string label) where T : IComponent =>
        cut.FindAll("label.form-field").Single(l => l.QuerySelector("span")!.TextContent == label).QuerySelector("input")!;

    private IRenderedComponent<EditCameraModal> Edit((string, string)? login)
    {
        _cameras.Setup(c => c.GetCredentialsAsync(_porch.Id)).ReturnsAsync(login);
        return Render<EditCameraModal>(p => p.Add(m => m.Camera, _porch));
    }

    private IRenderedComponent<AddTcpCameraModal> AddWindow(string username, string password)
    {
        var cut = Render<AddTcpCameraModal>(p => p.Add(m => m.Ip, "10.0.0.5").Add(m => m.Port, 554));
        Field(cut, "Display name").Change("Porch");
        Field(cut, "Stream path").Change("/live/1");
        Field(cut, "Username").Change(username);
        Field(cut, "Password").Change(password);
        return cut;
    }

    private (string, string)[] Written() => [.. _cameras.Invocations.Where(i => i.Method.Name == nameof(ICameraService.SetCredentialsAsync))
        .Select(i => ((string)i.Arguments[1]!, (string)i.Arguments[2]!))];

    [Theory]
    [InlineData("older", "first", "", "", "", "")]          // cleared: the login goes
    [InlineData("older", "", "admin", "", "admin", "")]     // a user name with an empty password
    [InlineData("", "", "admin", "", "admin", "")]          // the camera had no login
    [InlineData("", "", "admin", "new", "admin", "new")]
    public void Edit_StoresWhatWasEntered(string before, string beforePassword, string username, string password, string expected, string expectedPassword)
    {
        var cut = Edit((before, beforePassword));
        Field(cut, "Username").Change(username);
        Field(cut, "Password").Change(password);

        cut.Find("button.btn-primary").Click();

        Assert.Equal([(expected, expectedPassword)], Written());
    }

    [Fact]
    public void Edit_OfACameraWithoutALogin_WritesNone()
    {
        var cut = Edit(("", ""));
        Field(cut, "Name").Change("Garden");

        cut.Find("button.btn-primary").Click();

        Assert.Empty(Written());
        _cameras.Verify(c => c.UpdateAsync(It.Is<Camera>(x => x.Name == "Garden")), Times.Once);
    }

    [Fact]
    public void Edit_RefusesAPasswordAlone()
    {
        var cut = Edit(("older", "first"));
        Field(cut, "Username").Change("");
        Field(cut, "Password").Change("new");

        cut.Find("button.btn-primary").Click();

        Assert.Contains(PasswordAlone, cut.Find(".error-banner").TextContent);
        Assert.Empty(Written());
        _cameras.Verify(c => c.UpdateAsync(It.IsAny<Camera>()), Times.Never);
    }

    [Fact]
    public void Add_RefusesAPasswordAlone()
    {
        var cut = AddWindow("", "new");

        cut.Find("button.btn-primary").Click();

        Assert.Contains(PasswordAlone, cut.Find(".error-banner").TextContent);
        Assert.Empty(_asked);
        _cameras.Verify(c => c.AddAsync(It.IsAny<Camera>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData("", "", "rtsp://10.0.0.5:554/live/1")]
    [InlineData("admin", "", "rtsp://admin:@10.0.0.5:554/live/1")]
    [InlineData("admin", "a b", "rtsp://admin:a%20b@10.0.0.5:554/live/1")]
    public void Add_AsksTheCameraInTheWayItsStreamIsAskedLater(string username, string password, string asked)
    {
        AddWindow(username, password).Find("button.btn-primary").Click();

        Assert.Equal([asked], _asked);
        _cameras.Verify(c => c.AddAsync(It.Is<Camera>(x => x.RtspStreamUrl == "rtsp://10.0.0.5:554/live/1"), username, password), Times.Once);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    public void Edit_RefusesAPortThatDoesNotExist(string port)
    {
        var cut = Edit(("admin", "secret"));
        Field(cut, "Port").Change(port);

        cut.Find("button.btn-primary").Click();

        Assert.Contains("Port must be between 1 and 65535", cut.Find(".error-banner").TextContent);
        Assert.Empty(Written());
        _cameras.Verify(c => c.UpdateAsync(It.IsAny<Camera>()), Times.Never);
    }

    [Fact]
    public void WhatWasTyped_StaysWhenThePageIsDrawnAgain()
    {
        var cut = AddWindow("", "");
        Field(cut, "IP").Change("10.0.0.77");
        Field(cut, "Port").Change("8554");

        cut.Render(p => p.Add(m => m.Ip, "10.0.0.5").Add(m => m.Port, 554));

        Assert.Equal(("10.0.0.77", "8554"), (Field(cut, "IP").GetAttribute("value"), Field(cut, "Port").GetAttribute("value")));
    }

    [Fact]
    public void APathWithoutASlash_GetsOne()
    {
        var cut = AddWindow("", "");
        Field(cut, "Stream path").Change("live/1");

        cut.Find("button.btn-primary").Click();

        Assert.Equal(["rtsp://10.0.0.5:554/live/1"], _asked);
        _cameras.Verify(c => c.AddAsync(It.Is<Camera>(x => x.RtspStreamUrl == "rtsp://10.0.0.5:554/live/1"), "", ""), Times.Once);
    }

    /// <summary>A scan finds an ONVIF camera at its web port. The port in the list is the one of the picture.</summary>
    [Theory]
    [InlineData("rtsp://10.0.0.5:8554/live", 8554)]
    [InlineData("rtsp://10.0.0.5/live", 554)]
    public void AnOnvifCamera_IsAddedWithThePortOfItsStream(string stream, int port)
    {
        const string service = "http://10.0.0.5:80/onvif/device_service";
        var onvif = new Mock<IOnvifClient>();
        onvif.Setup(o => o.GetProfilesAsync(service, "admin", "secret", It.IsAny<CancellationToken>())).ReturnsAsync([new OnvifProfile("main", "main")]);
        onvif.Setup(o => o.GetStreamUriAsync(service, "main", "admin", "secret", It.IsAny<CancellationToken>())).ReturnsAsync(stream);
        var scan = new Mock<ICameraScanService>();
        scan.SetupGet(s => s.Hits).Returns([new CameraScanHit("10.0.0.5", 80, true, null, null, service)]);
        _cameras.Setup(c => c.GetAllAsync()).ReturnsAsync([]);
        Services.AddSingleton(onvif.Object);
        Services.AddSingleton(scan.Object);
        Services.AddSingleton(Mock.Of<IHikvisionIsapiClient>());
        var cut = Render<DiscoveredCamerasPanel>();
        cut.Find("tbody input[placeholder=username]").Input("admin");
        cut.Find("tbody input[placeholder=password]").Input("secret");

        cut.Find("tbody button.btn-success").Click();

        _cameras.Verify(c => c.AddAsync(It.Is<Camera>(x => x.Port == port && x.RtspStreamUrl == stream), "admin", "secret"), Times.Once);
    }

    [Fact]
    public void BothWindows_SayThatACameraCanHaveNoLogin()
    {
        const string hint = "Leave empty for a camera without a login";
        Assert.Contains(hint, PageText.Of(Edit(null)));
        Assert.Contains(hint, PageText.Of(AddWindow("", "")));
    }
}
