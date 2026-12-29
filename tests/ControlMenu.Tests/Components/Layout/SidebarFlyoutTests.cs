using Bunit;
using Bunit.TestDoubles;
using ControlMenu.Components.Layout;
using ControlMenu.Modules;
using ControlMenu.Modules.Cameras;
using ControlMenu.Modules.Cameras.Entities;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Services;
using ControlMenu.Tests.Modules.Cameras;
using ControlMenu.Tests.TestHelpers;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Moq;
using System.Runtime.CompilerServices;
using System.Reflection;

namespace ControlMenu.Tests.Components.Layout;

[Collection(CamerasModuleTests.CamerasInTheSidebar)]
public class SidebarFlyoutTests : BunitContext
{
    private readonly Mock<IDeviceTypeCache> _cache = new();
    private readonly Mock<ICameraService> _cameras = new();
    private readonly CameraNav _cameraNav;

    public SidebarFlyoutTests()
    {
        _cache.SetupAdd(c => c.CacheUpdated += It.IsAny<Action?>());
        _cache.SetupRemove(c => c.CacheUpdated -= It.IsAny<Action?>());
        _cache.Setup(c => c.RefreshAsync()).Returns(Task.CompletedTask);

        _cameraNav = new CameraNav(CamerasModuleTests.ScopeFactoryReturning(_cameras.Object), NullLogger<CameraNav>.Instance);

        Services.AddSingleton(_cache.Object);
        Services.AddSingleton(_cameraNav);
        Services.AddSingleton(Mock.Of<ICameraChangeNotifier>());
        Services.AddSingleton<IServiceProvider>(sp => sp);

        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<double>("controlMenu.getModuleIconRectTop", _ => true).SetResult(123.0);
        JSInterop.Setup<int>("controlMenu.subscribeFlyoutResize", _ => true).SetResult(1);
        JSInterop.SetupVoid("controlMenu.unsubscribeFlyoutResize", _ => true);
    }

    private void RegisterDiscovery(params IToolModule[] modules)
    {
        var discovery = MakeDiscovery(modules);
        var existing = Services.FirstOrDefault(d => d.ServiceType == typeof(ModuleDiscoveryService));
        if (existing is not null) Services.Remove(existing);
        Services.AddSingleton(discovery);
    }

    /// <summary>
    /// Bypass the reflection-based ModuleDiscoveryService constructor by using
    /// GetUninitializedObject + reflection to set the backing field directly.
    /// </summary>
    private static ModuleDiscoveryService MakeDiscovery(IEnumerable<IToolModule> modules)
    {
        var svc = (ModuleDiscoveryService)RuntimeHelpers.GetUninitializedObject(typeof(ModuleDiscoveryService));
        var field = typeof(ModuleDiscoveryService)
            .GetField("<Modules>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
        field.SetValue(svc, (IReadOnlyList<IToolModule>)modules.ToList());
        return svc;
    }

    [Fact]
    public async Task TheSidebar_ShowsTheNewName()
    {
        var name = "Porch";
        _cameras.Setup(c => c.GetAllAsync()).ReturnsAsync(() => [new Camera { Id = Guid.NewGuid(), Name = name, IpAddress = "1.1.1.1", Enabled = true }]);
        RegisterDiscovery(new CamerasModule());
        try
        {
            await _cameraNav.RefreshAsync();
            var cut = Render<Sidebar>();
            cut.WaitForAssertionOrHung(() => Assert.Contains("Porch", cut.Markup));

            name = "Garden";
            await _cameraNav.RefreshAsync();

            cut.WaitForAssertionOrHung(() => Assert.Contains("Garden", cut.Markup));
            Assert.DoesNotContain("Porch", cut.Markup);
        }
        finally
        {
            CamerasModule.EnabledCameras = new();
        }
    }

    private IRenderedComponent<Sidebar> WithOneModule()
    {
        RegisterDiscovery(MakeModule("test-mod-1", "Test Module One", "bi-gear", new NavEntry("Page A", "/test-mod-1/a", "bi-circle")));
        return Render<Sidebar>();
    }

    private static AngleSharp.Dom.IElement Head(IRenderedComponent<Sidebar> cut) => cut.Find("[data-flyout-anchor=\"test-mod-1\"]");

    private object?[] Focused() => [.. JSInterop.Invocations.Where(i => i.Identifier == "controlMenu.focusFlyoutAnchor").Select(i => i.Arguments[0])];

    // Without a mouse: only a real button is reached with Tab and pressed with Enter or Space.

    [Fact]
    public void AGroupHead_IsAButton_ThatSaysWhetherItIsOpen()
    {
        var cut = WithOneModule();
        Assert.Equal(("BUTTON", "true"), (Head(cut).NodeName, Head(cut).GetAttribute("aria-expanded")));
        Assert.Contains("Test Module One", Head(cut).TextContent);

        Head(cut).Click();

        Assert.Equal("false", Head(cut).GetAttribute("aria-expanded"));
    }

    [Fact]
    public void Collapsed_AGroupHeadAndTheSettingsLink_HaveNames()
    {
        var cut = WithOneModule();
        cut.Find(".sidebar-toggle").Click();

        Assert.Equal(("Test Module One", "false"), (Head(cut).GetAttribute("aria-label"), Head(cut).GetAttribute("aria-expanded")));
        Assert.Equal("Settings", cut.Find(".sidebar-footer a").GetAttribute("aria-label"));

        Head(cut).Click();

        Assert.Equal("true", Head(cut).GetAttribute("aria-expanded"));
    }

    [Theory]
    [InlineData("Escape")]
    [InlineData("a click beside it")]
    public void WhenTheFlyoutCloses_TheFocusGoesBackToItsHead(string way)
    {
        var cut = WithOneModule();
        cut.Find(".sidebar-toggle").Click();
        Head(cut).Click();
        Assert.Empty(Focused());

        if (way == "Escape") cut.Find(".sidebar-flyout").KeyDown("Escape");
        else cut.Find(".sidebar-flyout-backdrop").Click();

        Assert.Empty(cut.FindAll(".sidebar-flyout"));
        Assert.Equal(["test-mod-1"], Focused());
    }

    /// <summary>After an update the browser can still have the script of the version before, without this function.</summary>
    [Theory]
    [InlineData("Escape")]
    [InlineData("a click beside it")]
    [InlineData("another size of the window")]
    public async Task TheFlyoutCloses_AlsoWhenTheBrowserCannotMoveTheFocus(string way)
    {
        JSInterop.SetupVoid("controlMenu.focusFlyoutAnchor", _ => true).SetException(new JSException("focusFlyoutAnchor was undefined"));
        var cut = WithOneModule();
        cut.Find(".sidebar-toggle").Click();
        Head(cut).Click();
        Assert.Single(cut.FindAll(".sidebar-flyout"));

        var error = await Record.ExceptionAsync(() => way switch
        {
            "Escape" => cut.Find(".sidebar-flyout").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }),
            "a click beside it" => cut.Find(".sidebar-flyout-backdrop").ClickAsync(new MouseEventArgs()),
            _ => cut.InvokeAsync(cut.Instance.OnWindowResize),
        });

        Assert.Null(error);
        Assert.Equal(["test-mod-1"], Focused()); // it was asked to
        Assert.Empty(cut.FindAll(".sidebar-flyout"));
    }

    /// <summary>The menu is collapsed and its flyout asked for; the browser has not answered the last question yet.</summary>
    private async Task<(IRenderedComponent<Sidebar> Cut, JSRuntimeInvocationHandler<int> Answer)> WhileItOpensForTheFirstTimeAsync()
    {
        var top = JSInterop.Setup<double>("controlMenu.getModuleIconRectTop", _ => true);
        var answer = JSInterop.Setup<int>("controlMenu.subscribeFlyoutResize", _ => true);
        var cut = WithOneModule();
        cut.Find(".sidebar-toggle").Click();
        Head(cut).Click(); // draws the menu once while it waits for the first answer
        Assert.Single(top.Invocations);
        await cut.InvokeAsync(() => top.SetResult(123.0));
        await cut.InvokeAsync(() => { }); // what that answer set off has run
        Assert.Single(answer.Invocations);
        return (cut, answer);
    }

    [Fact]
    public async Task TheFirstFlyout_HasTheFocus_AlsoWhenTheBrowserIsSlow()
    {
        var (cut, answer) = await WhileItOpensForTheFirstTimeAsync();
        Assert.Empty(cut.FindAll(".sidebar-flyout"));
        // Its reference stands only in the first drawing that has it.
        var drawn = new List<string?>();
        cut.OnMarkupUpdated += (_, _) => drawn.AddRange(cut.FindAll(".sidebar-flyout").Select(f => f.GetAttribute("blazor:elementreference")));

        // In the app this call comes when the browser has confirmed a drawing: here that of the click, late.
        await cut.InvokeAsync(((IHandleAfterRender)cut.Instance).OnAfterRenderAsync);
        await cut.InvokeAsync(() => answer.SetResult(1));

        cut.WaitForStateOrHung(() => drawn.Count > 0);
        await cut.InvokeAsync(() => { }); // the drawing's own OnAfterRenderAsync has run
        Assert.Equal(drawn[0], Assert.IsType<ElementReference>(JSInterop.VerifyFocusAsyncInvoke().Arguments[0]).Id);
        Assert.Single(cut.FindAll(".sidebar-flyout"));
    }

    [Fact]
    public async Task AMenuThatIsOpenedMeanwhile_GetsNoFlyout()
    {
        var (cut, answer) = await WhileItOpensForTheFirstTimeAsync();
        cut.Find(".sidebar-toggle").Click();

        await cut.InvokeAsync(() => answer.SetResult(1));
        await cut.InvokeAsync(cut.Instance.OnWindowResize); // closes a flyout, and moves the focus

        Assert.Empty(cut.FindAll(".sidebar-flyout"));
        Assert.Empty(Focused());
    }

    [Fact]
    public void Collapsed_ClickIcon_OpensFlyoutForModule()
    {
        RegisterDiscovery(
            MakeModule("test-mod-1", "Test Module One", "bi-gear",
                new NavEntry("Page A", "/test-mod-1/a", "bi-circle")),
            MakeModule("test-mod-2", "Test Module Two", "bi-box",
                new NavEntry("Page B", "/test-mod-2/b", "bi-square")));

        var cut = Render<Sidebar>();
        cut.Find(".sidebar-toggle").Click();

        cut.Find("[data-flyout-anchor=\"test-mod-1\"]").Click();

        var flyout = cut.Find(".sidebar-flyout");
        Assert.NotNull(flyout);
        Assert.Contains("Test Module One", flyout.TextContent);
        Assert.Contains("Page A", flyout.TextContent);
    }

    [Fact]
    public void Collapsed_ClickDifferentIcon_SwapsActiveFlyout()
    {
        RegisterDiscovery(
            MakeModule("test-mod-1", "Test Module One", "bi-gear",
                new NavEntry("Page A", "/test-mod-1/a", "bi-circle")),
            MakeModule("test-mod-2", "Test Module Two", "bi-box",
                new NavEntry("Page B", "/test-mod-2/b", "bi-square")));

        var cut = Render<Sidebar>();
        cut.Find(".sidebar-toggle").Click();

        cut.Find("[data-flyout-anchor=\"test-mod-1\"]").Click();
        Assert.Contains("Test Module One", cut.Find(".sidebar-flyout-header").TextContent);

        cut.Find("[data-flyout-anchor=\"test-mod-2\"]").Click();
        Assert.Contains("Test Module Two", cut.Find(".sidebar-flyout-header").TextContent);

        Assert.Single(cut.FindAll(".sidebar-flyout"));
    }

    [Fact]
    public void Collapsed_ClickBackdrop_ClosesFlyout()
    {
        RegisterDiscovery(
            MakeModule("test-mod-1", "Test Module One", "bi-gear",
                new NavEntry("Page A", "/test-mod-1/a", "bi-circle")));

        var cut = Render<Sidebar>();
        cut.Find(".sidebar-toggle").Click();
        cut.Find("[data-flyout-anchor=\"test-mod-1\"]").Click();

        Assert.NotEmpty(cut.FindAll(".sidebar-flyout"));

        cut.Find(".sidebar-flyout-backdrop").Click();

        Assert.Empty(cut.FindAll(".sidebar-flyout"));
    }

    [Fact]
    public void NotCollapsed_ClickIcon_DoesNotOpenFlyout()
    {
        RegisterDiscovery(
            MakeModule("test-mod-1", "Test Module One", "bi-gear",
                new NavEntry("Page A", "/test-mod-1/a", "bi-circle")));

        var cut = Render<Sidebar>();
        // Sidebar starts expanded — clicking the group header toggles expansion, not flyout.
        cut.Find("[data-flyout-anchor=\"test-mod-1\"]").Click();

        Assert.Empty(cut.FindAll(".sidebar-flyout"));
    }

    [Fact]
    public void Collapsed_EmptyModule_ClickIcon_NoFlyout()
    {
        RegisterDiscovery(
            MakeModule("empty-mod", "Empty", "bi-x"));  // no nav entries

        var cut = Render<Sidebar>();
        cut.Find(".sidebar-toggle").Click();
        cut.Find("[data-flyout-anchor=\"empty-mod\"]").Click();

        Assert.Empty(cut.FindAll(".sidebar-flyout"));
    }

    // ---------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------

    private static IToolModule MakeModule(string id, string displayName, string icon,
        params NavEntry[] entries)
    {
        return new InlineModule(id, displayName, icon, entries);
    }

    private sealed class InlineModule : IToolModule
    {
        private readonly NavEntry[] _entries;

        public InlineModule(string id, string displayName, string icon, NavEntry[] entries)
        {
            Id = id;
            DisplayName = displayName;
            Icon = icon;
            _entries = entries;
        }

        public string Id { get; }
        public string DisplayName { get; }
        public string Icon { get; }
        public int SortOrder => 0;
        public IEnumerable<ModuleDependency> Dependencies => [];
        public IEnumerable<ConfigRequirement> ConfigRequirements => [];
        public IEnumerable<NavEntry> GetNavEntries() => _entries;
        public IEnumerable<BackgroundJobDefinition> GetBackgroundJobs() => [];
    }
}
