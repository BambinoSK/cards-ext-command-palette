// Context-menu shortcuts: within one menu no two commands share a chord, none takes the
// host's Enter or Ctrl+Enter, and every command after the first (which has Ctrl+Enter) has one.

using CardsExtension.Models;
using CardsExtension.Pages;
using CardsExtension.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;
using Xunit;

namespace CardsExtension.Tests;

public sealed class ShortcutTests
{
    private static readonly CardsList Backlog = new() { Id = "l1", Name = "Backlog", IdBoard = "b1" };
    private static readonly CardsBoard Board = new() { Id = "b1", Name = "Board" };

    private static CardsService Service() => new(new StubCardsHandler(), _ => Task.FromResult("test-access-token"));

    private static CardsCard Card(bool complete) =>
        new() { Id = "c1", Name = "Card", IdList = "l1", ShortUrl = "https://trello.com/c/abc", DueComplete = complete };

    private static void AssertShortcuts(IEnumerable<IContextItem> menu)
    {
        var commands = menu.OfType<CommandContextItem>().ToList();
        var chords = commands.Skip(1).Select(c => (c.Title, Chord: c.RequestedShortcut)).ToList();

        Assert.All(chords, c => Assert.True(c.Chord.Vkey != 0, $"\"{c.Title}\" has no shortcut"));
        Assert.All(commands, c => Assert.False(
            c.RequestedShortcut.Vkey == (int)VirtualKey.Enter && c.RequestedShortcut.Modifiers is VirtualKeyModifiers.None or VirtualKeyModifiers.Control,
            $"\"{c.Title}\" takes a host shortcut"));
        var taken = commands.Where(c => c.RequestedShortcut.Vkey != 0).GroupBy(c => (c.RequestedShortcut.Modifiers, c.RequestedShortcut.Vkey));
        Assert.All(taken, g => Assert.True(g.Count() == 1, $"{string.Join(", ", g.Select(c => c.Title))} share a shortcut"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CardMenu(bool complete) =>
        AssertShortcuts(new CardsPage(Service(), Backlog, [Backlog]).BuildMoreCommands(Card(complete)));

    [Fact]
    public void ListMenu() =>
        AssertShortcuts(new ListsPage(Service(), Board).GetListItem(Backlog, 0).MoreCommands);

    [Theory]
    [InlineData(1, "1", "1 card")]
    [InlineData(12, "12", "12 cards")]
    public void ListRow_TagsTheCardCount(int count, string text, string toolTip)
    {
        var list = new CardsList { Id = "l1", Name = "Backlog", Cards = [.. Enumerable.Range(0, count).Select(i => new CardsCard { Id = $"c{i}" })] };

        var tag = Assert.Single(new ListsPage(Service(), Board).GetListItem(list, 0).Tags);

        Assert.Equal(text, tag.Text);
        Assert.Equal(toolTip, tag.ToolTip);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SearchResultMenu(bool archived) =>
        AssertShortcuts(new SearchCardsPage(Service(), Board, [Backlog], archived).BuildMoreCommands(Card(false)));

    [Fact]
    public void CommentMenu() =>
        AssertShortcuts(new CardCommentsPage(Service(), Card(false)).BuildCommentMoreCommands(new CardsComment { Id = "a1", Data = new CardsCommentData { Text = "Hi" } }));
}
