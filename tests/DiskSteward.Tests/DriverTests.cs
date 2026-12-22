using DiskSteward.App.ViewModels;
using DiskSteward.Core;
using Microsoft.Win32;

namespace DiskSteward.Tests;

public sealed class DriverTests : IDisposable
{
    private readonly string _keyPath = $@"Software\winopt-tests\{Guid.NewGuid():N}";
    private readonly RegistryKey _machine;

    public DriverTests() => _machine = Registry.CurrentUser.CreateSubKey(_keyPath);

    public void Dispose()
    {
        _machine.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
    }

    private void Driver(string number, string version, string date, string id = @"PCI\VEN_1&DEV_2")
    {
        using var group = _machine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{a}");
        group.SetValue("Class", "Display");
        using var key = group.CreateSubKey(number);
        foreach (var (name, value) in new[] { ("DriverDesc", "Card"), ("DriverVersion", version), ("DriverDate", date), ("ProviderName", "Maker"), ("MatchingDeviceId", id) })
            key.SetValue(name, value);
    }

    private static DriverOffer Offer(string kind = "Video", bool license = true) =>
        new("1", "Maker Display Driver Update (2.0.0.1)", "Card", "Maker", kind, "2.0.0.1", null, 1, @"pci\ven_1&dev_2", license);

    [Fact]
    public void Installed_drivers_are_read_once_with_their_newest_version_and_matched_to_an_offer()
    {
        Driver("0000", "1.0", "1-5-2024");
        Driver("0001", "1.5", "11-20-2025");
        Driver("Properties", "9", "1-1-2026");

        var driver = Assert.Single(InstalledDrivers.Read(_machine));
        Assert.Equal(("Card", "Display", "1.5", new DateTime(2025, 11, 20)), (driver.Device, driver.Class, driver.Version, driver.Date));
        Assert.Equal(driver, InstalledDrivers.For(Offer(), [driver]));
        Assert.Null(InstalledDrivers.For(Offer() with { HardwareId = "" }, [driver with { HardwareId = "" }]));
    }

    [Theory]
    [InlineData("NVIDIA Display Driver Update (32.0.16.1771)", "32.0.16.1771")]
    [InlineData("Realtek - Net - 10.1.2", "10.1.2")]
    [InlineData("Some driver", "")]
    public void The_version_comes_from_the_title(string title, string version) => Assert.Equal(version, DriverUpdates.VersionIn(title));

    [Fact]
    public void Firmware_and_unaccepted_licenses_are_left_to_Windows()
    {
        Assert.True(Offer().CanInstall);
        Assert.False(Offer("Firmware").CanInstall);
        Assert.False(Offer(license: false).CanInstall);
    }

    [Fact]
    public void Installed_drivers_with_an_update_come_first_and_share_its_tick()
    {
        InstalledDriver Card(string device, string id) => new(device, "Display", "1.0", null, "Maker", id);
        var installed = new[] { Card("A", "x"), Card("B", @"PCI\VEN_1&DEV_2"), Card("C", "") };
        var offer = new DriverOfferRow(Offer(), installed[1]);

        Assert.All(DriverRow.Of(installed, [], wasChecked: false), r => Assert.Equal(DriverState.NotChecked, r.State));
        var rows = DriverRow.Of(installed, [offer], wasChecked: true);

        Assert.Equal([("B", DriverState.UpdateAvailable), ("A", DriverState.NoUpdate), ("C", DriverState.NoUpdate)], rows.Select(r => (r.Name, r.State)));
        rows[0].Offer!.IsSelected = true;
        Assert.True(offer.IsSelected);
    }
}
