using ControlMenu.Data.Entities;
using ControlMenu.Services;
using ControlMenu.Tests.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlMenu.Tests.Services;

/// <summary>
/// A global setting has no module, and SQLite's unique index does not compare NULLs, so a real
/// database can hold two rows for one key. These tests run on a database built by the migrations;
/// the stricter index of the other test databases would hide the fault.
/// </summary>
public class ConfigurationServiceDuplicateTests
{
    private static ConfigurationService Service(IDbContextFactory<ControlMenu.Data.AppDbContext> factory) =>
        new(factory, new SecretStore(DataProtectionProvider.Create("ControlMenu-Tests")), NullLogger<ConfigurationService>.Instance);

    /// <summary>Two rows for the key among the global settings, and one in a module.</summary>
    private static void AddDoubles(FileBackedDbContextFactory factory, string key)
    {
        using var db = factory.CreateDbContext();
        db.Settings.AddRange(
            new Setting { Id = Guid.NewGuid(), Key = key, Value = "first" },
            new Setting { Id = Guid.NewGuid(), Key = key, Value = "second" },
            new Setting { Id = Guid.NewGuid(), Key = key, Value = "module", ModuleId = "cameras" });
        db.SaveChanges();
    }

    private static string[] GlobalValues(FileBackedDbContextFactory factory, string key)
    {
        using var db = factory.CreateDbContext();
        return [.. db.Settings.Where(s => s.Key == key && s.ModuleId == null).Select(s => s.Value)];
    }

    [Fact]
    public async Task DeleteSettingAsync_RemovesEveryRowOfTheKey()
    {
        using var factory = TestDbContextFactory.CreateMigratedFactory();
        AddDoubles(factory, "smtp-password");
        var service = Service(factory);

        await service.DeleteSettingAsync("smtp-password");

        Assert.Null(await service.GetSecretAsync("smtp-password"));
        Assert.Empty(GlobalValues(factory, "smtp-password"));
        Assert.Equal("module", await service.GetSettingAsync("smtp-password", "cameras"));
    }

    [Fact]
    public async Task SetSettingAsync_LeavesOneRowOfTheKey()
    {
        using var factory = TestDbContextFactory.CreateMigratedFactory();
        AddDoubles(factory, "theme");
        var service = Service(factory);

        await service.SetSettingAsync("theme", "dark");

        Assert.Equal(["dark"], GlobalValues(factory, "theme"));
        Assert.Equal("module", await service.GetSettingAsync("theme", "cameras"));
    }

    [Fact]
    public async Task SetSecretAsync_LeavesOneRowOfTheKey()
    {
        using var factory = TestDbContextFactory.CreateMigratedFactory();
        AddDoubles(factory, "smtp-password");
        var service = Service(factory);

        await service.SetSecretAsync("smtp-password", "new");

        Assert.Single(GlobalValues(factory, "smtp-password"));
        Assert.Equal("new", await service.GetSecretAsync("smtp-password"));
    }

    [Fact]
    public async Task TwoFirstSavesOfOneKey_InTheSameMoment_MakeOneRow()
    {
        // Two circuits, so two services. The second save is started when the first one has looked
        // for the key, found nothing and is about to insert it. SQLite works synchronously, so
        // without the lock the second save is complete when its call returns, and with the lock it
        // is waiting. Either way the order is fixed and nothing here depends on time.
        var hook = new BeforeFirstSave();
        using var factory = TestDbContextFactory.CreateMigratedFactory(hook);
        Task? second = null;
        hook.Action = () => second = Service(factory).SetSettingAsync("wsscrcpy-url", "second");

        await Service(factory).SetSettingAsync("wsscrcpy-url", "first");
        Assert.NotNull(second);
        await second;

        Assert.Equal(["second"], GlobalValues(factory, "wsscrcpy-url"));
    }

    private sealed class BeforeFirstSave : SaveChangesInterceptor
    {
        public Action? Action { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var action = Action;
            Action = null;
            action?.Invoke();
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
