using Bunit;
using ControlMenu.Components.Shared.Scanner;
using ControlMenu.Modules.AndroidDevices.Services;
using ControlMenu.Services;
using ControlMenu.Services.Network;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Components.Shared;

/// <summary>A device that was found, before it is added. Its MAC can come after the row is shown.</summary>
public class DiscoveredPanelRowTests : BunitContext
{
    private static readonly DiscoveredDevice WithoutMac = new("Pixel", "192.168.1.7", 5555, null, "mdns");

    public DiscoveredPanelRowTests()
    {
        Services.AddSingleton(Mock.Of<IAdbService>());
        Services.AddSingleton(Mock.Of<IConfigurationService>());
    }

    private IRenderedComponent<DiscoveredPanelRow> Row()
    {
        var cut = Render<DiscoveredPanelRow>(p => p.Add(r => r.Source, WithoutMac).Add(r => r.Registered, []));
        cut.Find("input[placeholder='Device name']").Change("My phone");
        Assert.True(Add(cut).HasAttribute("disabled"));
        return cut;
    }

    private static AngleSharp.Dom.IElement Mac(IRenderedComponent<DiscoveredPanelRow> cut) => cut.Find("input[placeholder='aa-bb-cc-dd-ee-ff']");
    private static AngleSharp.Dom.IElement Add(IRenderedComponent<DiscoveredPanelRow> cut) => cut.Find("button.btn-success");

    private static void MacComes(IRenderedComponent<DiscoveredPanelRow> cut) =>
        cut.Render(p => p.Add(r => r.Source, WithoutMac with { Mac = "aa-bb-cc-dd-ee-ff" }));

    [Fact]
    public void AMacThatComesLater_FillsTheEmptyField()
    {
        var cut = Row();

        MacComes(cut);

        Assert.Equal("aa-bb-cc-dd-ee-ff", Mac(cut).GetAttribute("value"));
        Assert.False(Add(cut).HasAttribute("disabled"));
    }

    [Fact]
    public void AMacTheUserTyped_Stays()
    {
        var cut = Row();
        Mac(cut).Change("11-22-33-44-55-66");

        MacComes(cut);

        Assert.Equal("11-22-33-44-55-66", Mac(cut).GetAttribute("value"));
    }
}
