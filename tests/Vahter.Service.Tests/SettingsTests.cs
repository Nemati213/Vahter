using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Vahter.Core.Tests.Journal;

namespace Vahter.Service.Tests;

public sealed class SettingsTests : IDisposable
{
    private const string User = "S-1-5-21-1-2-3-1001";

    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Actions_are_off_until_someone_allows_them()
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Vahter");

        Assert.Equal(new ServiceSettings(User, data, ActionsEnabled: false), ServiceSettings.Parse(["--user", User]));
        Assert.Equal(
            new ServiceSettings(User, @"D:\Data", ActionsEnabled: true),
            ServiceSettings.Parse(["--allow-actions", "--data", @"D:\x\..\Data", "--user", User]));
        Assert.Equal("S-1-12-1-1-2-3-4", ServiceSettings.Parse(["--user", "S-1-12-1-1-2-3-4"]).UserSid);
    }

    [Theory]
    [InlineData]
    [InlineData("--user")]
    [InlineData("--user", "Иван")]
    [InlineData("--user", "S-1-1-0")]
    [InlineData("--user", "S-1-5-32-545")]
    [InlineData("--user", User, "--user", User)]
    [InlineData("--user", User, "--data", "Vahter")]
    [InlineData("--user", User, "--allow-everything")]
    public void Unclear_settings_are_refused(params string[] arguments) =>
        Assert.ThrowsAny<ArgumentException>(() => ServiceSettings.Parse(arguments));

    [Fact]
    public void New_folder_is_closed_to_others_and_accepted_again()
    {
        var path = _folder.PathTo("Vahter");
        DataFolder.Prepare(path);
        DataFolder.Prepare(path);

        var security = new DirectoryInfo(path).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected);
        Assert.Equal(3, security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Count);
    }

    [Theory]
    [InlineData(FileSystemRights.CreateFiles)]
    [InlineData(FileSystemRights.Delete)]
    [InlineData((FileSystemRights)0x40000000)]
    public void Folder_others_can_write_to_is_refused(FileSystemRights rights)
    {
        var path = _folder.PathTo("Vahter");
        DataFolder.Prepare(path);
        var folder = new DirectoryInfo(path);
        var descriptor = new RawSecurityDescriptor(folder.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access));
        descriptor.DiscretionaryAcl!.InsertAce(0, new CommonAce(
            AceFlags.ContainerInherit | AceFlags.ObjectInherit | AceFlags.InheritOnly,
            AceQualifier.AccessAllowed,
            (int)rights,
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            false,
            null));
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm(descriptor.GetSddlForm(AccessControlSections.Access), AccessControlSections.Access);
        folder.SetAccessControl(security);

        Assert.Throws<UnauthorizedAccessException>(() => DataFolder.Prepare(path));
    }

    [Fact]
    public void Link_to_another_folder_is_refused()
    {
        var target = _folder.PathTo("Target");
        var link = _folder.PathTo("Link");
        DataFolder.Prepare(target);
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { CreateNoWindow = true })!)
            mklink.WaitForExit();
        Assert.True(Directory.Exists(link));

        Assert.Throws<UnauthorizedAccessException>(() => DataFolder.Prepare(link));

        // Сама ссылка, а не то, на что она указывает
        Directory.Delete(link);
    }
}
