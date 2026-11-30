// Indexing and matching behind the main-search fallback items (BoardListFallbackItem).

using System.Threading.Tasks;
using CardsExtension.Models;
using CardsExtension.Pages;
using CardsExtension.Services;
using Xunit;

namespace CardsExtension.Tests;

public sealed class BoardIndexTests
{
    private static List<BoardIndex.Entry> Entries() => BoardIndex.BuildEntries(
    [
        new CardsBoard
        {
            Id = "b1",
            Name = "Work Projects",
            Lists =
            [
                new CardsList { Id = "l1", Name = "Backlog", IdBoard = "b1" },
                new CardsList { Id = "l2", Name = "Sprint backlog", IdBoard = "b1" },
                new CardsList { Id = "l3", Name = "Old", IdBoard = "b1", Closed = true },
            ],
        },
        new CardsBoard { Id = "b2", Name = "Archived board", Closed = true },
        new CardsBoard { Id = "b3", Name = "Personal" },
    ]);

    private static List<BoardIndex.Entry> EntriesWithCards() => BoardIndex.BuildEntries(
        [
            new CardsBoard
            {
                Id = "b1",
                Name = "Work Projects",
                Lists =
                [
                    new CardsList { Id = "l1", Name = "Backlog", IdBoard = "b1" },
                    new CardsList { Id = "l3", Name = "Old", IdBoard = "b1", Closed = true },
                ],
            },
        ],
        new Dictionary<string, IReadOnlyList<CardsCard>>
        {
            ["b1"] =
            [
                new CardsCard { Id = "c1", Name = "Fix backlog sorting", IdList = "l1", IdBoard = "b1", Pos = 200 },
                new CardsCard { Id = "c2", Name = "Backlog", IdList = "l1", IdBoard = "b1", Pos = 100 },
                new CardsCard { Id = "c3", Name = "Archived backlog card", IdList = "l1", IdBoard = "b1", Closed = true },
                new CardsCard { Id = "c4", Name = "Backlog on old list", IdList = "l3", IdBoard = "b1" },
            ],
        });

    private static string[] Names(IEnumerable<BoardIndex.Entry> matches) => matches.Select(m => m.Name).ToArray();

    [Fact]
    public void BuildEntries_SkipsClosedBoardsAndLists()
    {
        Assert.Equal(["Work Projects", "Backlog", "Sprint backlog", "Personal"], Names(Entries()));
    }

    [Fact]
    public void Match_RanksPrefixBeforeWordStartBeforeSubstring()
    {
        var matches = BoardIndex.Match(Entries(), "back", 10);

        Assert.Equal(["Backlog", "Sprint backlog"], Names(matches));
    }

    [Fact]
    public void Match_IsCaseInsensitive_AndFindsBoardsAndLists()
    {
        var matches = BoardIndex.Match(Entries(), "PROJ", 10);

        var board = Assert.Single(matches);
        Assert.Null(board.List);
        Assert.Equal("b1", board.Board.Id);
    }

    [Fact]
    public void Match_RespectsMax()
    {
        Assert.Equal(["Backlog"], Names(BoardIndex.Match(Entries(), "backlog", 1)));
    }

    [Fact]
    public void Match_IgnoresQueriesShorterThanTheMinimum()
    {
        Assert.Empty(BoardIndex.Match(Entries(), "b", 10));
    }

    [Fact]
    public void BuildEntries_AddsOpenCardsOnOpenLists()
    {
        var cards = EntriesWithCards().Where(e => e.Card is not null).ToList();

        Assert.Equal(["Fix backlog sorting", "Backlog"], Names(cards));
        Assert.All(cards, e => Assert.Equal("l1", e.List!.Id));
    }

    [Fact]
    public void Match_FindsCards_AndRanksListsAboveCardsOnEqualMatches()
    {
        var matches = BoardIndex.Match(EntriesWithCards(), "backlog", 10);

        Assert.Equal(["Backlog", "Backlog", "Fix backlog sorting"], Names(matches));
        Assert.Null(matches[0].Card);
        Assert.Equal("c2", matches[1].Card!.Id);
    }

    [Fact]
    public void CardsInList_OrdersByPosition()
    {
        var cards = BoardIndex.CardsInList(EntriesWithCards(), "l1");

        Assert.Equal(["c2", "c1"], cards.Select(c => c.Id).ToArray());
    }

    [Fact]
    public async Task LoadAsync_IndexesTheOpenCardsOfEveryBoard()
    {
        var handler = new StubCardsHandler();
        handler.Stub("GET", "/1/members/me/boards", (200, BoardsJson));
        handler.Stub("GET", "/1/boards/b1/cards", (200, """[ { "id": "c1", "name": "Fix login", "idList": "l1", "idBoard": "b1" } ]"""));
        var index = new BoardIndex(new CardsService(handler, _ => Task.FromResult("token")));

        await index.LoadAsync();

        var card = Assert.Single(index.Match("login", 3));
        Assert.Equal("c1", card.Card!.Id);
        Assert.Equal("To Do", card.List!.Name);
        Assert.Contains(handler.Requests, r => r.Url.Contains("/1/boards/b1/cards?filter=open"));
    }

    [Fact]
    public async Task LoadAsync_KeepsTheLastCards_WhenABoardsCardsFailToLoad()
    {
        var handler = new StubCardsHandler();
        handler.Stub("GET", "/1/members/me/boards", (200, BoardsJson), (200, BoardsJson));
        handler.Stub("GET", "/1/boards/b1/cards", (200, """[ { "id": "c1", "name": "Fix login", "idList": "l1", "idBoard": "b1" } ]"""), (500, null));
        var index = new BoardIndex(new CardsService(handler, _ => Task.FromResult("token")));

        await index.LoadAsync();
        await index.LoadAsync();

        Assert.Equal(2, handler.Requests.Count(r => r.Url.Contains("/1/boards/b1/cards")));
        Assert.Equal("c1", Assert.Single(index.Match("login", 3)).Card!.Id);
    }

    private static int BoardLoads(StubCardsHandler handler)
    {
        lock (handler.Requests)
        {
            return handler.Requests.Count(r => r.Url.Contains("/1/members/me/boards"));
        }
    }

    private static async Task WaitForBoardLoads(StubCardsHandler handler, int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (BoardLoads(handler) < count)
        {
            Assert.True(DateTime.UtcNow < deadline, $"expected {count} board loads, saw {BoardLoads(handler)}");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task AWriteThroughTheService_ReloadsTheIndexShortlyAfter()
    {
        var handler = new StubCardsHandler();
        handler.Stub("GET", "/1/members/me/boards", (200, BoardsJson), (200, BoardsJson));
        handler.Stub("GET", "/1/boards/b1/cards", (200, "[]"), (200, "[]"));
        handler.Stub("PUT", "/1/lists/l1", (200, "{}"));
        var service = new CardsService(handler, _ => Task.FromResult("token"));
        var index = new BoardIndex(service);
        index.EnsureFresh();
        await WaitForBoardLoads(handler, 1);
        await Task.Delay(200); // let the first load finish and set its refresh time

        index.EnsureFresh(); // fresh: no reload
        await Task.Delay(200);
        Assert.Equal(1, BoardLoads(handler));

        await service.ArchiveListAsync("l1");
        await WaitForBoardLoads(handler, 2);
    }

    [Fact]
    public async Task DataChanged_IsRaisedBySuccessfulWritesOnly_NotByReadsCommentsOrFailures()
    {
        var handler = new StubCardsHandler();
        handler.Stub("PUT", "/1/cards/c1", (200, "{}"), (500, null));
        handler.Stub("POST", "/1/cards/c1/actions/comments", (200, "{}"));
        handler.Stub("GET", "/1/boards/b1/labels", (200, "[]"));
        var service = new CardsService(handler, _ => Task.FromResult("token"));
        var changes = 0;
        service.DataChanged += () => changes++;

        await service.ArchiveCardAsync("c1");
        Assert.Equal(1, changes);

        await Assert.ThrowsAnyAsync<Exception>(() => service.ArchiveCardAsync("c1"));
        await service.AddCommentAsync("c1", "hello");
        await service.GetBoardLabelsAsync("b1");
        Assert.Equal(1, changes);
    }

    private const string BoardsJson = """
        [ { "id": "b1", "name": "Personal", "closed": false,
            "lists": [ { "id": "l1", "name": "To Do", "idBoard": "b1", "closed": false } ] } ]
        """;

    // The host keys a fallback's settings (Include in global results) by its Command.Id.
    [Fact]
    public void FallbackItem_KeepsItsIdWhateverItShows()
    {
        var service = new CardsService(new StubCardsHandler(), _ => Task.FromResult("token"));
        var item = new BoardListFallbackItem(service, new BoardIndex(service), rank: 1);
        var expected = BoardListFallbackItem.FallbackId(1);
        var entries = EntriesWithCards();

        Assert.Equal(expected, item.Command!.Id);
        foreach (var entry in new[] { entries.First(e => e.KindOrder == 0), entries.First(e => e.KindOrder == 1), entries.First(e => e.KindOrder == 2), null })
        {
            item.Show(entry);
            Assert.Equal(expected, item.Command!.Id);
        }
    }
}
