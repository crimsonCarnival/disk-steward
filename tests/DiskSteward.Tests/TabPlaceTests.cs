using System.Windows.Controls;
using DiskSteward.App.ViewModels;
using DiskSteward.App.Views;

namespace DiskSteward.Tests;

public sealed class TabPlaceTests
{
    /// <summary>Page 0 is plain, page 1 has three tabs somewhere inside.</summary>
    private static TabControl Pages()
    {
        var inner = new TabControl { Items = { new TabItem(), new TabItem(), new TabItem() }, SelectedIndex = 0 };
        var page = new UserControl { Content = new DockPanel { Children = { new TextBlock(), inner } } };
        return new TabControl { Items = { new TabItem(), new TabItem { Content = page } }, SelectedIndex = 0 };
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("1.2", "1.2")]
    [InlineData("1", "1.0")]
    [InlineData("1.9", "1.0")] // The page is known, the tab in it is not.
    [InlineData("0.1", "0")]
    [InlineData("7", "0")]
    [InlineData("-1", "0")]
    [InlineData("", "0")]
    [InlineData("--preview", "0")]
    public async Task A_place_opens_again_and_nonsense_is_ignored(string place, string expected) =>
        Assert.Equal(expected, await Sta.Run(() =>
        {
            var pages = Pages();
            TabPlace.Open(pages, place);
            return TabPlace.Of(pages);
        }));
}
