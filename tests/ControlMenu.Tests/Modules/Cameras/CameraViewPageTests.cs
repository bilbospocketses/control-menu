using Bunit;
using ControlMenu.Modules.Cameras.Entities;
using ControlMenu.Modules.Cameras.Pages;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Modules.Cameras;

/// <summary>What a person reads on the camera page when there is no picture, and what to do.</summary>
public class CameraViewPageTests : BunitContext
{
    private readonly Mock<IGo2RtcService> _go2Rtc = new();
    private bool _loginUnreadable;

    private IRenderedComponent<CameraView> RenderPage()
    {
        var id = Guid.NewGuid();
        var cameras = new Mock<ICameraService>();
        cameras.Setup(c => c.GetAsync(id)).ReturnsAsync(new Camera { Id = id, Name = "Porch", IpAddress = "192.168.1.10" });
        cameras.Setup(c => c.IsLoginUnreadableAsync(id)).ReturnsAsync(_loginUnreadable);
        Services.AddSingleton(cameras.Object);
        Services.AddSingleton(_go2Rtc.Object);
        Services.AddSingleton(new Mock<ICameraChangeNotifier>().Object);
        return Render<CameraView>(p => p.Add(c => c.CameraId, id.ToString("N")));
    }

    [Theory]
    [InlineData(Go2RtcProblem.None, "go2rtc is not running", "Check Settings > Dependencies")]
    [InlineData(Go2RtcProblem.TooOld, "older than version 1.9.12", "In Settings > Dependencies reset the install path of go2rtc to its default, then restart Control Menu")]
    [InlineData(Go2RtcProblem.VersionUnknown, "could not find out which version", "Close Control Menu, delete the go2rtc folder and start Control Menu again")]
    [InlineData(Go2RtcProblem.ReplacementFailed, "could not be replaced", "Restart this computer and start Control Menu again. If this message stays, close Control Menu, delete the go2rtc folder")]
    [InlineData(Go2RtcProblem.PortTaken, "Another program uses port 1984", "Close that program, then restart Control Menu")]
    [InlineData(Go2RtcProblem.ForeignFile, "because /tools/version.dll belongs to another Windows account", "If you do not know it, delete it, or have an administrator do it, and start Control Menu again")]
    public void SaysWhyThereIsNoPicture_AndWhatToDo(Go2RtcProblem problem, string why, string whatToDo)
    {
        _go2Rtc.Setup(g => g.IsRunning).Returns(false);
        _go2Rtc.Setup(g => g.Problem).Returns(problem);
        _go2Rtc.Setup(g => g.ForeignFile).Returns("/tools/version.dll");

        var page = RenderPage();

        var text = string.Join(' ', page.Find(".camera-not-configured").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(why, text);
        Assert.Contains(whatToDo, text);
        Assert.Empty(page.FindAll("iframe"));
    }

    [Fact]
    public void ALoginThatCannotBeRead_IsNamed_InsteadOfAnEmptyPicture()
    {
        _go2Rtc.Setup(g => g.IsRunning).Returns(true);
        _loginUnreadable = true;

        var page = RenderPage();

        var text = page.Find(".camera-not-configured").TextContent;
        Assert.Contains("The saved login cannot be read by this Windows account. Enter it again.", text);
        Assert.Contains("Settings > Cameras", text);
        Assert.Empty(page.FindAll("iframe"));
    }

    [Fact]
    public void ShowsThePicture_WhenGo2RtcRuns()
    {
        _go2Rtc.Setup(g => g.IsRunning).Returns(true);
        _go2Rtc.Setup(g => g.BaseUrl).Returns("http://127.0.0.1:1984");

        var src = RenderPage().Find("iframe").GetAttribute("src");

        Assert.StartsWith("http://127.0.0.1:1984/stream.html?src=camera-", src);
    }
}
