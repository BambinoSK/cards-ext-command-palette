using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CardsExtension.Auth;
using CardsExtension.Commands;
using CardsExtension.Models;
using CardsExtension.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace CardsExtension.Pages;

/// <summary>
/// Shows all open lists (columns) on a board.
/// Selecting a list navigates to CardsPage for that list. Typing a name that
/// is not an existing list offers to create it; each list's Ctrl+K menu renames
/// it, moves it up or down and archives it.
///
/// Each CardsPage is given a stable Id = "cards.list.{listId}" so that
/// Command Palette's built-in Pin mechanism can resolve it via
/// CardsExtensionCommandsProvider.GetCommandItem(id).
/// The user right-clicks a list → pins it → it appears in the global
/// "Pinned" section at the top of Command Palette (same as the host-level
/// pinned entries in the Command Palette home screen).
/// </summary>
internal sealed partial class ListsPage : DynamicListPage
{
    private readonly CardsService _cardsService;
    private readonly CardsBoard _board;
    private List<CardsList> _lists = [];
    private string _errorMessage = string.Empty;
    // 30s - same threshold and rationale as CardsPage.StaleThreshold: the first
    // GetItems() (lazy load, since the ctor no longer fetches) and revisits
    // after a pause both refresh, without reloading during normal browsing.
    private DateTime _lastLoadTime = DateTime.MinValue;
    private static readonly TimeSpan StaleThreshold = TimeSpan.FromSeconds(30);
    // CardsService.DataVersion at the last load: a write since then (such as a card added) reloads the card counts.
    private int _loadedDataVersion;
    private bool _watchingWrites;

    // The host's IncrementalRefresh sentinel: re-render without moving the selection.
    private const int KeepSelection = -2;

    private readonly ConcurrentDictionary<string, (ListItem Item, int Version)> _itemCache = new();
    // Bumped by every load, so cached rows rebuild their commands against the new lists.
    private int _listsVersion;

    private static readonly IconInfo CardsIcon = IconHelpers.FromRelativePaths(@"Assets\StoreLogo.png", @"Assets\StoreLogo.png");

    public ListsPage(CardsService cardsService, CardsBoard board)
    {
        _cardsService = cardsService;
        _board = board;

        Icon = CardsIcon;
        Title = board.Name;
        Name = "Open";
        PlaceholderText = "Search lists or type name to create…";
        ShowDetails = false;

        // Deliberately NO LoadListsInBackground() here: BoardListPage.GetItems
        // constructs one ListsPage per board on every render, so a ctor load
        // fired one API call per board per search keystroke. The stale-check in
        // GetItems() (reached only when the user actually navigates here)
        // triggers the first load and refreshes on revisit after 30s.
    }

    public override void UpdateSearchText(string oldSearch, string newSearch)
    {
        RaiseItemsChanged();
    }

    public override IListItem[] GetItems()
    {
        // Auto-sign-out may have fired while this page was open (revoked
        // refresh token) - show the signed-out state, not the raw API error.
        if (!AuthService.Instance.IsAuthenticated)
        {
            return
            [
                new ListItem(new NoOpCommand())
                {
                    Title = "Trello is not connected",
                    Subtitle = "Access was revoked or expired - go back to Cards and sign in",
                    Icon = CardsIcon,
                },
            ];
        }

        // Lazy load + stale refresh: _lastLoadTime starts at DateTime.MinValue,
        // so the FIRST GetItems() (user actually navigated here) triggers the
        // load; revisits after 30s pick up external changes.
        // Runs before the error check so a failed load is retried after StaleThreshold.
        if (!IsLoading && (DateTime.UtcNow - _lastLoadTime > StaleThreshold || _cardsService.DataVersion != _loadedDataVersion))
        {
            LoadListsInBackground();
        }

        if (!string.IsNullOrEmpty(_errorMessage))
        {
            return
            [
                new ListItem(new AnonymousCommand(RetryLoad) { Name = "Retry", Result = CommandResult.KeepOpen() })
                {
                    Title = "Failed to load lists",
                    Subtitle = _errorMessage,
                    Icon = CardsIcon,
                },
            ];
        }

        if (_lists.Count == 0 && !IsLoading)
        {
            return
            [
                new ListItem(new NoOpCommand())
                {
                    Title = "No lists found",
                    Subtitle = "This board has no open lists",
                    Icon = new IconInfo("\uE8FD"),
                },
            ];
        }

        var search = SearchText?.Trim() ?? string.Empty;
        var items = new List<IListItem>();

        if (!string.IsNullOrWhiteSpace(search))
        {
            items.Add(new ListItem(new CreateListCommand(_cardsService, _board.Id, search, OnListCreated))
            {
                Title = $"Create list \"{search}\"",
                Subtitle = $"Add new list to \"{_board.Name}\"",
                Icon = new IconInfo("\uE710"), // Add
            });
        }

        var version = Volatile.Read(ref _listsVersion);
        foreach (var list in _lists)
        {
            if (!string.IsNullOrEmpty(search) && !list.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                continue;

            items.Add(GetListItem(list, version));
        }

        return [.. items];
    }

    /// <summary>
    /// The row for a list. The host keeps the selection on a row only while the same
    /// ListItem instance comes back, so rows are reused across renders (a Move up / down
    /// reorders them) and only their commands are rebuilt after each reload.
    /// </summary>
    internal ListItem GetListItem(CardsList list, int version)
    {
        var found = _itemCache.TryGetValue(list.Id, out var cached);
        if (found && cached.Version == version)
            return cached.Item;

        var item = found ? cached.Item : new ListItem(new NoOpCommand());

        // Each CardsPage gets a stable Id so the Command Palette host's built-in
        // Pin mechanism can call GetCommandItem(id) to restore the pinned entry.
        // Id encodes list name and board name so GetCommandItem can display them
        // correctly. Names are URL-encoded so a name containing '|' cannot
        // corrupt the id|name|board split.
        // Format: "cards.list.{listId}|{listName}|{boardName}"
        var cardsPage = new CardsPage(_cardsService, list, _lists);
        cardsPage.Id = $"cards.list.{list.Id}|{CardsExtensionCommandsProvider.EncodeIdName(list.Name)}|{CardsExtensionCommandsProvider.EncodeIdName(_board.Name)}";

        // "Search cards" actions - appear in the More (Ctrl+K) menu.
        // Two separate pages: one for open cards, one for archived cards.
        // Both use GET /1/search?query=…&idBoards={boardId} with an
        // is:open / is:archived operator in the query.
        var searchCardsPage = new SearchCardsPage(_cardsService, _board, _lists, searchArchived: false);
        var searchArchivedCardsPage = new SearchCardsPage(_cardsService, _board, _lists, searchArchived: true);

        item.Command = cardsPage;
        item.Title = list.Name;
        item.Icon = new IconInfo("\uE8FD"); // BulletedList
        item.Tags = list.Cards is { } cards ? [CardCountTag(cards.Count)] : [];
        item.MoreCommands =
        [
            new CommandContextItem(searchCardsPage)
            {
                Title = "Search cards on this board",
                Icon = new IconInfo("\uE721"), // Search icon
                RequestedShortcut = KeyChordHelpers.FromModifiers(ctrl: true, vkey: VirtualKey.F),
            },
            new CommandContextItem(searchArchivedCardsPage)
            {
                Title = "Search archived cards on this board",
                Icon = new IconInfo("\uE74D"), // Delete/Archive icon
                RequestedShortcut = KeyChordHelpers.FromModifiers(ctrl: true, shift: true, vkey: VirtualKey.F),
            },
            new Separator(),
            new CommandContextItem(new RenameListPage(_cardsService, list, LoadListsInBackground))
            {
                Title = "Rename list",
                RequestedShortcut = KeyChordHelpers.FromModifiers(ctrl: true, vkey: VirtualKey.E),
            },
            new CommandContextItem(new MoveListCommand(_cardsService, list, () => _lists, up: true, OnListMoved))
            {
                Title = "Move up",
                RequestedShortcut = KeyChordHelpers.FromModifiers(ctrl: true, vkey: VirtualKey.Up),
            },
            new CommandContextItem(new MoveListCommand(_cardsService, list, () => _lists, up: false, OnListMoved))
            {
                Title = "Move down",
                RequestedShortcut = KeyChordHelpers.FromModifiers(ctrl: true, vkey: VirtualKey.Down),
            },
            new Separator(),
            new CommandContextItem(new CreateLabelPage(_cardsService, _board))
            {
                Title = "Create label on this board",
                RequestedShortcut = KeyChordHelpers.FromModifiers(ctrl: true, vkey: VirtualKey.L),
            },
            new Separator(),
            new CommandContextItem(new ArchiveListCommand(_cardsService, list, LoadListsInBackground))
            {
                Title = "Archive list",
                IsCritical = true,
                RequestedShortcut = KeyChordHelpers.FromModifiers(ctrl: true, shift: true, vkey: VirtualKey.Delete),
            },
        ];

        _itemCache[list.Id] = (item, version);
        return item;
    }

    private static Tag CardCountTag(int count) => new(count.ToString(CultureInfo.InvariantCulture))
    {
        ToolTip = count == 1 ? "1 card" : $"{count.ToString(CultureInfo.InvariantCulture)} cards",
    };

    private void OnListCreated()
    {
        // The DynamicListPage.SearchText setter does not notify the host, so the search box is synced explicitly.
        SearchText = string.Empty;
        OnPropertyChanged(nameof(SearchText));
        LoadListsInBackground();
    }

    private void OnListMoved()
    {
        _lists = [.. _lists.OrderBy(l => l.Pos)];
        RaiseItemsChanged(KeepSelection);
    }

    private void RetryLoad()
    {
        if (!IsLoading)
        {
            LoadListsInBackground();
        }
    }

    // The host calls GetItems again on ItemsChanged only while it holds the page, so a write
    // reloads the shown page and the one under a CardsPage. Weak, so a dropped page can be collected.
    private static void WatchWrites(CardsService service, ListsPage page)
    {
        var weak = new WeakReference<ListsPage>(page);
        Action? onWrite = null;
        onWrite = () =>
        {
            if (weak.TryGetTarget(out var target))
                target.RaiseItemsChanged(KeepSelection);
            else
                service.DataChanged -= onWrite;
        };
        service.DataChanged += onWrite;
    }

    private void LoadListsInBackground()
    {
        if (!_watchingWrites)
        {
            _watchingWrites = true;
            WatchWrites(_cardsService, this);
        }

        IsLoading = true;
        // _errorMessage is cleared on success only, so the error row stays while a retry runs.

        var dataVersion = _cardsService.DataVersion;
        Task.Run(async () =>
        {
            try
            {
                var lists = await _cardsService.GetListsAsync(_board.Id, CancellationToken.None, withCardIds: true).ConfigureAwait(false);
                _lists = [.. lists.OrderBy(l => l.Pos)];
                Interlocked.Increment(ref _listsVersion);
                foreach (var goneId in _itemCache.Keys.Where(id => !lists.Any(l => l.Id == id)))
                {
                    _itemCache.TryRemove(goneId, out _);
                }

                _errorMessage = string.Empty;
            }
            catch (Exception ex)
            {
                _lists = [];
                _errorMessage = $"{ex.GetType().Name}: {ex.Message}";
            }
            finally
            {
                // Also set on failure: the stale check retries only after StaleThreshold.
                _lastLoadTime = DateTime.UtcNow;
                _loadedDataVersion = dataVersion;
                IsLoading = false;
                RaiseItemsChanged();
            }
        });
    }
}
