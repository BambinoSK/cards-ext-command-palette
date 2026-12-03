// Behavior of pages and commands that can be driven without the Command
// Palette host: the test plays the host by calling GetItems() itself, and the
// REST API is the StubCardsHandler fake.

using System.Text.Json.Nodes;
using CardsExtension.Commands;
using CardsExtension.Models;
using CardsExtension.Pages;
using CardsExtension.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Xunit;

namespace CardsExtension.Tests;

public sealed class PageBehaviorTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static (CardsService Service, StubCardsHandler Handler) MakeService()
    {
        var handler = new StubCardsHandler();
        return (new CardsService(handler, _ => Task.FromResult("test-access-token")), handler);
    }

    // ── Move up / down ───────────────────────────────────────────────────────

    private static CardsCard Card(string id, double pos) => new() { Id = id, Pos = pos };

    // The page replaces its card list on reload; the command must use the list as it is when invoked.
    [Fact]
    public async Task MoveUp_PositionsAgainstTheListAsItIsWhenInvoked()
    {
        var (service, handler) = MakeService();
        handler.Stub("PUT", "/1/cards/b", (200, """{ "id": "b", "pos": 75 }"""));

        var b = Card("b", 200);
        IReadOnlyList<CardsCard> current = [Card("a", 100), b, Card("c", 300)];
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new MoveCardUpCommand(service, b, () => current, () => done.TrySetResult());

        // The page reloads: a new card X now sits at the top.
        current = [Card("x", 50), Card("a", 100), Card("b", 200), Card("c", 300)];

        command.Invoke();
        await done.Task.WaitAsync(Timeout);

        // One up from 3rd place = between X (50) and A (100).
        Assert.EndsWith("/1/cards/b?pos=75", Assert.Single(handler.Requests).Url);
        Assert.Equal(75, b.Pos);
    }

    [Fact]
    public async Task MoveDown_PositionsAgainstTheListAsItIsWhenInvoked()
    {
        var (service, handler) = MakeService();
        handler.Stub("PUT", "/1/cards/b", (200, """{ "id": "b", "pos": 350 }"""));

        var b = Card("b", 200);
        IReadOnlyList<CardsCard> current = [Card("a", 100), b, Card("c", 300)];
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new MoveCardDownCommand(service, b, () => current, () => done.TrySetResult());

        // The page reloads: a new card Y now sits at the bottom.
        current = [Card("a", 100), Card("b", 200), Card("c", 300), Card("y", 400)];

        command.Invoke();
        await done.Task.WaitAsync(Timeout);

        // One down from 2nd place = between C (300) and Y (400).
        Assert.EndsWith("/1/cards/b?pos=350", Assert.Single(handler.Requests).Url);
    }

    [Fact]
    public async Task MoveListUp_PositionsAgainstTheListsAsTheyAreWhenInvoked()
    {
        var (service, handler) = MakeService();
        handler.Stub("PUT", "/1/lists/b", (200, """{ "id": "b", "pos": 75 }"""));

        var b = new CardsList { Id = "b", Pos = 200 };
        IReadOnlyList<CardsList> current = [new CardsList { Id = "a", Pos = 100 }, b];
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new MoveListCommand(service, b, () => current, up: true, () => done.TrySetResult());

        // The page reloads: a new list X sits first, and B is a fresh object.
        var reloadedB = new CardsList { Id = "b", Pos = 200 };
        current = [new CardsList { Id = "x", Pos = 50 }, new CardsList { Id = "a", Pos = 100 }, reloadedB];

        command.Invoke();
        await done.Task.WaitAsync(Timeout);

        Assert.EndsWith("/1/lists/b?pos=75", Assert.Single(handler.Requests).Url);
        Assert.Equal(75, reloadedB.Pos);
    }

    [Fact]
    public async Task MoveListDown_FromSecondToLast_SendsBottom()
    {
        var (service, handler) = MakeService();
        handler.Stub("PUT", "/1/lists/b", (200, """{ "id": "b", "pos": 400 }"""));

        var b = new CardsList { Id = "b", Pos = 200 };
        IReadOnlyList<CardsList> current = [new CardsList { Id = "a", Pos = 100 }, b, new CardsList { Id = "c", Pos = 300 }];
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new MoveListCommand(service, b, () => current, up: false, () => done.TrySetResult());

        command.Invoke();
        await done.Task.WaitAsync(Timeout);

        Assert.EndsWith("/1/lists/b?pos=bottom", Assert.Single(handler.Requests).Url);
        Assert.Equal(400, b.Pos);
    }

    // ── Failed loads ─────────────────────────────────────────────────────────

    // A failed load re-renders the page; that render must show the error, not start another load.
    [Fact]
    public async Task CommentsPage_FailedLoad_ShowsTheErrorAndDoesNotReloadOnEveryRender()
    {
        var (service, handler) = MakeService(); // nothing stubbed: every request is a 404
        var page = new CardCommentsPage(service, new CardsCard { Id = "c1", Name = "Card" });
        var errorShown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Simulated host: fetch the items again whenever the page says they changed.
        page.ItemsChanged += (_, _) =>
        {
            if (CommentLoads(handler) >= 20)
            {
                return; // Safety cap so a regression fails the assert instead of spinning.
            }

            if (page.GetItems().Any(item => item.Title == "Failed to load comments"))
            {
                errorShown.TrySetResult();
            }
        };

        page.GetItems();
        await errorShown.Task.WaitAsync(Timeout);
        await Task.Delay(500); // Room for a reload loop to show itself.

        Assert.Equal(1, CommentLoads(handler));
    }

    [Fact]
    public async Task CommentsPage_ErrorRow_RetriesOnEnter()
    {
        var (service, handler) = MakeService();
        var page = new CardCommentsPage(service, new CardsCard { Id = "c1", Name = "Card" });
        var rendered = new SemaphoreSlim(0);
        page.ItemsChanged += (_, _) => rendered.Release();

        page.GetItems();
        FirstRow errorRow;
        do
        {
            Assert.True(await rendered.WaitAsync(Timeout));
            errorRow = Snapshot(page);
        }
        while (errorRow.Title != "Failed to load comments");

        // The API recovers; Enter on the error row loads again.
        handler.Stub("GET", "/1/cards/c1/actions", (200, "[]"));
        errorRow.Invoke();

        FirstRow row;
        do
        {
            Assert.True(await rendered.WaitAsync(Timeout));
            row = Snapshot(page);
        }
        while (row.Title == "Failed to load comments");

        Assert.Equal("No comments", row.Title);
        Assert.Equal(2, CommentLoads(handler));
    }

    private static int CommentLoads(StubCardsHandler handler)
    {
        lock (handler.Requests)
        {
            return handler.Requests.Count(r => r.Url.Contains("/1/cards/c1/actions", StringComparison.Ordinal));
        }
    }

    /// <summary>First row of a page plus a way to press Enter on it.</summary>
    private sealed record FirstRow(string Title, Action Invoke);

    private static FirstRow Snapshot(CardCommentsPage page)
    {
        var items = page.GetItems();
        if (items.Length == 0)
        {
            return new FirstRow(string.Empty, () => { });
        }

        var first = items[0];
        return new FirstRow(first.Title, () => ((IInvokableCommand)first.Command).Invoke(null));
    }

    // ── Move to… / Copy to… search box ───────────────────────────────────────

    private static readonly IReadOnlyList<CardsList> BoardLists =
    [
        new() { Id = "l1", Name = "Backlog" },
        new() { Id = "l2", Name = "In progress" },
        new() { Id = "l3", Name = "Done" },
    ];

    private static string Titles(IListPage page) => string.Join(" | ", page.GetItems().Select(i => i.Title));

    private static readonly CardsCard CardInBacklog = new() { Id = "c1", Name = "Card", IdList = "l1", IdBoard = "b1" };

    [Fact]
    public void MoveCardPage_FiltersTheListsBySearchText()
    {
        var (service, _) = MakeService();
        var page = new MoveCardPage(CardInBacklog, service, BoardLists, () => { });

        Assert.Equal("In progress | Done", Titles(page));

        page.SearchText = "PROG";
        Assert.Equal("In progress", Titles(page));

        page.SearchText = "zzz";
        Assert.Equal("No matching lists", Titles(page));
    }

    [Fact]
    public void CopyCardPage_FiltersTheListsBySearchText()
    {
        var (service, _) = MakeService();
        var page = new CopyCardPage(CardInBacklog, service, BoardLists, () => { });

        Assert.Equal("Backlog | In progress | Done", Titles(page));

        page.SearchText = "back";
        Assert.Equal("Backlog", Titles(page));

        page.SearchText = "zzz";
        Assert.Equal("No matching lists", Titles(page));
    }

    // ── Edit card labels ─────────────────────────────────────────────────────

    private const string BoardLabelsJson = """
        [
            { "id": "lb1", "name": "Bug", "color": "red" },
            { "id": "lb2", "name": "", "color": "green" },
            { "id": "lb3", "name": "Feature", "color": null }
        ]
        """;

    /// <summary>Opens the page the way the host does: GetContent, then GetContent again on ItemsChanged.</summary>
    private static async Task<FormContent?> LoadEditForm(EditCardPage page)
    {
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnItemsChanged(object sender, IItemsChangedEventArgs args) => loaded.TrySetResult();
        page.ItemsChanged += OnItemsChanged;
        Assert.Empty(page.GetContent()); // the form appears only once loaded
        await loaded.Task.WaitAsync(Timeout);
        page.ItemsChanged -= OnItemsChanged;
        return Assert.Single(page.GetContent()) as FormContent;
    }

    // Card pages keep one EditCardPage per card, so a reopened form must not keep the last session's state.
    [Fact]
    public async Task EditCard_Reopened_LoadsTheCardAfresh()
    {
        var (service, handler) = MakeService();
        handler.Stub("GET", "/1/cards/c1",
            (200, """{ "id": "c1", "name": "Card", "desc": "", "idBoard": "b1", "labels": [] }"""),
            (200, """{ "id": "c1", "name": "Card", "desc": "", "idBoard": "b1", "labels": [ { "id": "lb1" } ] }"""));
        handler.Stub("GET", "/1/boards/b1/labels", (200, BoardLabelsJson), (200, BoardLabelsJson));
        var page = new EditCardPage(service, CardInBacklog);

        var first = await LoadEditForm(page);
        ClickLabel(first!, "lb2", desc: "Unsaved draft");
        var second = await LoadEditForm(page);

        Assert.NotSame(first, second);
        var data = JsonNode.Parse(second!.DataJson)!;
        Assert.Equal("", (string?)data["currentDesc"]);
        Assert.StartsWith("\u2713 ", PillTitles(second)[0]); // lb1 (Bug), now on the card
        Assert.DoesNotContain("\u2713", PillTitles(second)[2]); // lb2 (Green), only in the dropped draft
    }

    private static string Inputs(string title, string desc) =>
        new JsonObject { ["CardTitle"] = title, ["CardDescription"] = desc }.ToJsonString();

    private static ICommandResult ClickLabel(FormContent form, string labelId, string title = "Card", string desc = "") =>
        form.SubmitForm(Inputs(title, desc), new JsonObject { ["action"] = "toggleLabel", ["labelId"] = labelId }.ToJsonString());

    private static void ClickSave(FormContent form, string title = "Card", string desc = "") =>
        form.SubmitForm(Inputs(title, desc), """{ "id": "EditCard" }""");

    private static string[] PillTitles(FormContent form)
    {
        var data = JsonNode.Parse(form.DataJson)!.AsObject();
        return [.. Enumerable.Range(0, 3).Select(i => (string)data[$"pillTitle{i}"]!)];
    }

    [Fact]
    public async Task EditCard_ShowsABoardLabelPillPerLabel_ByName_WithTheCardsLabelsMarked()
    {
        var (service, handler) = MakeService();
        // The card fetched fresh: the caller's copy (no labels) is stale.
        handler.Stub("GET", "/1/cards/c1", (200, """{ "id": "c1", "name": "Card", "desc": "", "idBoard": "b1", "labels": [ { "id": "lb3", "name": "Feature" } ] }"""));
        handler.Stub("GET", "/1/boards/b1/labels", (200, BoardLabelsJson));

        var form = await LoadEditForm(new EditCardPage(service, CardInBacklog));

        Assert.Equal(["\U0001F534 Bug", "\u2713 \U000026AA Feature", "\U0001F7E2 Green"], PillTitles(form!));
        var data = JsonNode.Parse(form!.DataJson)!;
        Assert.Equal(["default", "positive", "default"], Enumerable.Range(0, 3).Select(i => (string?)data[$"pillStyle{i}"]));
        var pills = JsonNode.Parse(form.TemplateJson)!["body"]!.AsArray()
            .Where(e => (string?)e!["type"] == "ActionSet")
            .SelectMany(e => e!["actions"]!.AsArray());
        Assert.Equal(["lb1", "lb3", "lb2"], pills.Select(a => (string?)a!["data"]!["labelId"]));
    }

    [Fact]
    public async Task EditCard_ClickingAPill_TogglesIt_AndKeepsWhatWasTyped()
    {
        var (service, handler) = MakeService();
        handler.Stub("GET", "/1/cards/c1", (200, """{ "id": "c1", "name": "Card", "desc": "", "idBoard": "b1", "labels": [] }"""));
        handler.Stub("GET", "/1/boards/b1/labels", (200, BoardLabelsJson));

        var form = await LoadEditForm(new EditCardPage(service, CardInBacklog));
        var result = ClickLabel(form!, "lb1", title: "Typed title", desc: "Typed desc");

        Assert.Equal(CommandResultKind.KeepOpen, result.Kind);
        Assert.StartsWith("\u2713 ", PillTitles(form!)[0]);
        var data = JsonNode.Parse(form!.DataJson)!;
        Assert.Equal("Typed title", (string?)data["currentTitle"]);
        Assert.Equal("Typed desc", (string?)data["currentDesc"]);

        ClickLabel(form, "lb1");
        Assert.DoesNotContain("\u2713", PillTitles(form)[0]);
        Assert.DoesNotContain(handler.Requests, r => r.Method == "PUT");
    }

    [Fact]
    public async Task EditCard_ChangedLabels_AreSentAsIdLabels_UnchangedTitleAndDescAreNot()
    {
        var (service, handler) = MakeService();
        handler.Stub("GET", "/1/cards/c1", (200, """{ "id": "c1", "name": "Card", "desc": "Text", "idBoard": "b1", "labels": [ { "id": "lb1" } ] }"""));
        handler.Stub("GET", "/1/boards/b1/labels", (200, BoardLabelsJson));
        handler.Stub("PUT", "/1/cards/c1", (200, "{}"));
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var form = await LoadEditForm(new EditCardPage(service, CardInBacklog, () => saved.TrySetResult()));
        ClickLabel(form!, "lb1", desc: "Text");
        ClickLabel(form!, "lb3", desc: "Text");
        ClickSave(form!, desc: "Text");
        await saved.Task.WaitAsync(Timeout);

        Assert.Equal("""{"idLabels":"lb3"}""", handler.Requests.Single(r => r.Method == "PUT").Body);
    }

    [Fact]
    public async Task EditCard_RemovingEveryLabel_ClearsTheLabels()
    {
        var (service, handler) = MakeService();
        handler.Stub("GET", "/1/cards/c1", (200, """{ "id": "c1", "name": "Card", "desc": "", "idBoard": "b1", "labels": [ { "id": "lb1" } ] }"""));
        handler.Stub("GET", "/1/boards/b1/labels", (200, BoardLabelsJson));
        handler.Stub("PUT", "/1/cards/c1", (200, "{}"));
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var form = await LoadEditForm(new EditCardPage(service, CardInBacklog, () => saved.TrySetResult()));
        ClickLabel(form!, "lb1");
        ClickSave(form!);
        await saved.Task.WaitAsync(Timeout);

        Assert.Equal("""{"idLabels":""}""", handler.Requests.Single(r => r.Method == "PUT").Body);
    }

    [Fact]
    public async Task EditCard_LabelsToggledBackToTheStart_SendsNothing()
    {
        var (service, handler) = MakeService();
        handler.Stub("GET", "/1/cards/c1", (200, """{ "id": "c1", "name": "Card", "desc": "", "idBoard": "b1", "labels": [ { "id": "lb1" } ] }"""));
        handler.Stub("GET", "/1/boards/b1/labels", (200, BoardLabelsJson));

        var form = await LoadEditForm(new EditCardPage(service, CardInBacklog));
        ClickLabel(form!, "lb2");
        ClickLabel(form!, "lb2");
        ClickSave(form!);

        Assert.DoesNotContain(handler.Requests, r => r.Method == "PUT");
    }

    [Fact]
    public async Task EditCard_LabelsFailToLoad_FormStillEditsTitle_AndLeavesLabelsAlone()
    {
        var (service, handler) = MakeService(); // GET card is not stubbed: it fails
        handler.Stub("PUT", "/1/cards/c1", (200, "{}"));
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var form = await LoadEditForm(new EditCardPage(service, CardInBacklog, () => saved.TrySetResult()));
        Assert.DoesNotContain("toggleLabel", form!.TemplateJson);
        Assert.Contains("Labels could not be loaded", form.TemplateJson);

        ClickSave(form, title: "Renamed");
        await saved.Task.WaitAsync(Timeout);

        Assert.Equal("""{"name":"Renamed"}""", handler.Requests.Single(r => r.Method == "PUT").Body);
    }

    // ── Edit card due date and new labels ────────────────────────────────────

    private static void ClickSave(FormContent form, JsonObject inputs) =>
        form.SubmitForm(inputs.ToJsonString(), """{ "id": "EditCard" }""");

    private static string UtcText(DateTime local) =>
        local.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task EditCard_ShowsTheDueDateInLocalTime()
    {
        var (service, handler) = MakeService();
        handler.Stub("GET", "/1/cards/c1", (200, """{ "id": "c1", "name": "Card", "desc": "", "idBoard": "b1", "labels": [], "due": "2026-12-05T14:30:00.000Z" }"""));
        handler.Stub("GET", "/1/boards/b1/labels", (200, BoardLabelsJson));

        var form = await LoadEditForm(new EditCardPage(service, CardInBacklog));

        var local = new DateTime(2026, 12, 5, 14, 30, 0, DateTimeKind.Utc).ToLocalTime();
        var data = JsonNode.Parse(form!.DataJson)!;
        Assert.Equal(local.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), (string?)data["currentDueDate"]);
        Assert.Equal(local.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), (string?)data["currentDueTime"]);
    }

    [Theory]
    [InlineData("2026-12-05", "09:15", "2026-12-05 09:15")]
    [InlineData("2026-12-05", "", "2026-12-05 12:00")]
    public async Task EditCard_ADueDate_IsSentInUtc(string date, string time, string expectedLocal)
    {
        var (service, handler) = MakeService();
        handler.Stub("GET", "/1/cards/c1", (200, """{ "id": "c1", "name": "Card", "desc": "", "idBoard": "b1", "labels": [] }"""));
        handler.Stub("GET", "/1/boards/b1/labels", (200, BoardLabelsJson));
        handler.Stub("PUT", "/1/cards/c1", (200, "{}"));
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var form = await LoadEditForm(new EditCardPage(service, CardInBacklog, () => saved.TrySetResult()));
        ClickSave(form!, new JsonObject { ["CardTitle"] = "Card", ["CardDescription"] = "", ["CardDueDate"] = date, ["CardDueTime"] = time });
        await saved.Task.WaitAsync(Timeout);

        var local = DateTime.ParseExact(expectedLocal, "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal($$"""{"due":"{{UtcText(local)}}"}""", handler.Requests.Single(r => r.Method == "PUT").Body);
    }

    [Fact]
    public async Task EditCard_ClearingTheDueDate_RemovesIt_AndAnUnchangedOneSendsNothing()
    {
        var (service, handler) = MakeService();
        var cardJson = """{ "id": "c1", "name": "Card", "desc": "", "idBoard": "b1", "labels": [], "due": "2026-12-05T14:30:00.000Z" }""";
        handler.Stub("GET", "/1/cards/c1", (200, cardJson), (200, cardJson));
        handler.Stub("GET", "/1/boards/b1/labels", (200, BoardLabelsJson), (200, BoardLabelsJson));
        handler.Stub("PUT", "/1/cards/c1", (200, "{}"));
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var page = new EditCardPage(service, CardInBacklog, () => saved.TrySetResult());

        var unchanged = await LoadEditForm(page);
        var data = JsonNode.Parse(unchanged!.DataJson)!;
        ClickSave(unchanged, new JsonObject { ["CardTitle"] = "Card", ["CardDescription"] = "", ["CardDueDate"] = (string?)data["currentDueDate"], ["CardDueTime"] = (string?)data["currentDueTime"] });
        Assert.DoesNotContain(handler.Requests, r => r.Method == "PUT");

        var cleared = await LoadEditForm(page);
        ClickSave(cleared!, new JsonObject { ["CardTitle"] = "Card", ["CardDescription"] = "", ["CardDueDate"] = "", ["CardDueTime"] = "" });
        await saved.Task.WaitAsync(Timeout);

        Assert.Equal("""{"due":null}""", handler.Requests.Single(r => r.Method == "PUT").Body);
    }

    [Fact]
    public async Task EditCard_TogglingAPill_KeepsTheDueDateThatWasTyped()
    {
        var (service, handler) = MakeService();
        handler.Stub("GET", "/1/cards/c1", (200, """{ "id": "c1", "name": "Card", "desc": "", "idBoard": "b1", "labels": [] }"""));
        handler.Stub("GET", "/1/boards/b1/labels", (200, BoardLabelsJson));

        var form = await LoadEditForm(new EditCardPage(service, CardInBacklog));
        var inputs = new JsonObject { ["CardTitle"] = "Card", ["CardDescription"] = "", ["CardDueDate"] = "2026-12-05", ["CardDueTime"] = "09:15" };
        form!.SubmitForm(inputs.ToJsonString(), new JsonObject { ["action"] = "toggleLabel", ["labelId"] = "lb1" }.ToJsonString());

        var data = JsonNode.Parse(form.DataJson)!;
        Assert.Equal("2026-12-05", (string?)data["currentDueDate"]);
        Assert.Equal("09:15", (string?)data["currentDueTime"]);
    }

    [Theory]
    [InlineData("", "10:00", true, false)]
    [InlineData("2026-12-05", "", true, true)]
    [InlineData("05.12.2026", "", false, false)]
    [InlineData("2026-12-05", "noon", false, false)]
    public void EditCard_TryReadDue(string date, string time, bool readable, bool hasDue)
    {
        Assert.Equal(readable, EditCardPage.TryReadDue(date, time, out var due));
        Assert.Equal(hasDue, due is not null);
    }

    // ── Create label ─────────────────────────────────────────────────────────

    private static readonly CardsBoard LabelBoard = new() { Id = "b1", Name = "Board" };

    private static FormContent LabelForm(CardsService service) =>
        (FormContent)new CreateLabelPage(service, LabelBoard).GetContent().Single();

    [Theory]
    [InlineData("  Docs ", "sky_dark", """{"name":"Docs","color":"sky_dark","idBoard":"b1"}""")]
    [InlineData("Plain", "none", """{"name":"Plain","color":null,"idBoard":"b1"}""")]
    public async Task CreateLabel_PostsTheTrimmedNameAndColor(string name, string color, string expectedBody)
    {
        var (service, handler) = MakeService();
        handler.Stub("POST", "/1/labels", (200, """{ "id": "lb9" }"""));

        var result = LabelForm(service).SubmitForm(new JsonObject { ["LabelName"] = name, ["LabelColor"] = color }.ToJsonString());
        var deadline = DateTime.UtcNow + Timeout;
        while (handler.Requests.Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        Assert.Equal(CommandResultKind.GoBack, result.Kind);
        Assert.Equal(expectedBody, Assert.Single(handler.Requests).Body);
    }

    [Fact]
    public void CreateLabel_ABlankName_KeepsTheFormOpen_AndSendsNothing()
    {
        var (service, handler) = MakeService();

        var result = LabelForm(service).SubmitForm(new JsonObject { ["LabelName"] = "  ", ["LabelColor"] = "green" }.ToJsonString());

        Assert.Equal(CommandResultKind.KeepOpen, result.Kind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void CreateLabel_OffersEveryTrelloColorInThreeShades_AndNoColor()
    {
        var choices = JsonNode.Parse(LabelForm(MakeService().Service).TemplateJson)!["body"]![2]!["choices"]!.AsArray();

        Assert.Equal(31, choices.Count);
        Assert.Contains(choices, c => (string?)c!["value"] == "pink_light");
        Assert.Contains(choices, c => (string?)c!["value"] == "black_dark");
        Assert.Equal("none", (string?)choices[^1]!["value"]);
    }

    // ── Rename list ──────────────────────────────────────────────────────────

    private static readonly CardsList Backlog = new() { Id = "l1", Name = "Backlog", IdBoard = "b1" };

    private static FormContent RenameForm(CardsService service, Action? onCompleted = null) =>
        (FormContent)new RenameListPage(service, Backlog, onCompleted).GetContent().Single();

    private static string RenameInputs(string name) => new JsonObject { ["ListName"] = name }.ToJsonString();

    [Fact]
    public async Task RenameList_SendsTheTrimmedName_ThenReloads()
    {
        var (service, handler) = MakeService();
        handler.Stub("PUT", "/1/lists/l1", (200, "{}"));
        var reloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var form = RenameForm(service, () => reloaded.TrySetResult());
        Assert.Equal("Backlog", (string?)JsonNode.Parse(form.DataJson)!["name"]);

        var result = form.SubmitForm(RenameInputs("  Icebox  "));
        await reloaded.Task.WaitAsync(Timeout);

        Assert.Equal(CommandResultKind.GoBack, result.Kind);
        Assert.Equal("""{"name":"Icebox"}""", Assert.Single(handler.Requests).Body);
    }

    [Theory]
    [InlineData("Backlog", CommandResultKind.GoBack)]
    [InlineData(" Backlog ", CommandResultKind.GoBack)]
    [InlineData("   ", CommandResultKind.KeepOpen)]
    public void RenameList_AnUnchangedOrBlankName_SendsNothing(string name, CommandResultKind expected)
    {
        var (service, handler) = MakeService();

        var result = RenameForm(service).SubmitForm(RenameInputs(name));

        Assert.Equal(expected, result.Kind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void RenameList_EachOpeningShowsTheListsName_NotAnEarlierDraft()
    {
        var (service, _) = MakeService();
        var page = new RenameListPage(service, Backlog);

        var first = (FormContent)page.GetContent().Single();
        var second = (FormContent)page.GetContent().Single();

        Assert.NotSame(first, second);
        Assert.Equal("Backlog", (string?)JsonNode.Parse(second.DataJson)!["name"]);
    }

    [Theory]
    [InlineData("Bug", "red", false, "Bug")]
    [InlineData("Bug", "red", true, "Bug (red)")]
    [InlineData("Bug", "yellow_light", true, "Bug (subtle yellow)")]
    [InlineData("", "red_dark", false, "Bold red")]
    [InlineData("", null, false, "No color")]
    public void EditCard_LabelTitle_ShowsTheColorOnlyWhenTheNameIsMissingOrShared(string name, string? color, bool shared, string expected)
    {
        Assert.Equal(expected, EditCardPage.LabelTitle(new CardsLabel { Name = name, Color = color }, shared));
    }
}
