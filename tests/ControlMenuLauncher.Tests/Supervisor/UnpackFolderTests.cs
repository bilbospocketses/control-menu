using ControlMenu.Launcher.Supervisor;
using Xunit;

namespace ControlMenu.Launcher.Tests.Supervisor;

/// <summary>Which access list counts as that of a program folder. Setting it: UnpackFolderTests.Windows.cs;
/// when it is set: <see cref="VelopackUpdateInstallerTests"/>.</summary>
public sealed partial class UnpackFolderTests
{
    private const string System = "S-1-5-18", Administrators = "S-1-5-32-544", Users = "S-1-5-32-545", Me = "S-1-5-21-1-2-3-1001";
    private const int Full = 0x1F01FF, ReadAndStart = 0x1200A9, Modify = 0x1301BF;

    private static AccessEntry Entry(string account, int rights) => new(account, Allows: true, rights, PassedOn: true, Inherited: false);

    private static List<AccessEntry> TheThree() => [Entry(System, Full), Entry(Administrators, Full), Entry(Users, ReadAndStart)];

    [Fact]
    public void TheThree_AreRight_InAnyOrder()
    {
        Assert.True(UnpackFolder.AreRight(TheThree()));
        Assert.True(UnpackFolder.AreRight(TheThree().AsEnumerable().Reverse().ToList()));
    }

    [Fact]
    public void AnythingElse_IsNotRight()
    {
        // The rights that the folder has by itself in the person's own folder.
        Assert.False(UnpackFolder.AreRight([Entry(System, Full), Entry(Administrators, Full), Entry(Me, Full)]));
        // One more, one less.
        Assert.False(UnpackFolder.AreRight([.. TheThree(), Entry(Me, Full)]));
        Assert.False(UnpackFolder.AreRight(TheThree()[..2]));
        // Users who may write.
        Assert.False(UnpackFolder.AreRight([Entry(System, Full), Entry(Administrators, Full), Entry(Users, Modify)]));

        for (var i = 0; i < 3; i++)
        {
            Assert.False(UnpackFolder.AreRight(With(i, entry => entry with { Allows = false })));
            Assert.False(UnpackFolder.AreRight(With(i, entry => entry with { Inherited = true })));
            Assert.False(UnpackFolder.AreRight(With(i, entry => entry with { PassedOn = false })));
            Assert.False(UnpackFolder.AreRight(With(i, entry => entry with { Rights = 0x120089 }))); // may only read
        }

        static List<AccessEntry> With(int index, Func<AccessEntry, AccessEntry> change)
        {
            var entries = TheThree();
            entries[index] = change(entries[index]);
            return entries;
        }
    }
}
