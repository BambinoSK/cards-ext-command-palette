using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CardsExtension.Commands;
using CardsExtension.Models;
using CardsExtension.Services;
using CardsExtension.Settings;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace CardsExtension.Pages;

/// <summary>
/// Search page for finding cards across all lists on a board.
/// Uses GET /1/search?query=…&modelTypes=cards&idBoards={boardId} to scope
/// the search to the current board.
///
/// The page is a DynamicListPage - it calls the API in the
/// background when the user types, debounced by the host's search-text update.
/// Enter opens an open card in Trello; on the archived page Enter does nothing and Ctrl+Enter unarchives.
///
/// The search API returns both open and archived cards by default. The
/// searchArchived parameter is sent to the server as an is:open /
/// is:archived operator (and re-checked client-side as a safety net):
///   false → only open (non-archived) cards
///   true  → only archived (closed) cards
/// </summary>
internal sealed partial class SearchCardsPage : DynamicListPage, IDisposable
{
    private readonly CardsService _cardsService;
    private readonly CardsBoard _board;
    private readonly IReadOnlyList<CardsList> _listsOnBoard;
    private readonly bool _searchArchived;
    private List<CardsCard> _results = [];
    private string _errorMessage = string.Empty;
    private CancellationTokenSource? _searchCts;
    // Set by Dispose; guards UpdateSearchText and the running search task from
    // touching a disposed CTS (the host may still deliver search-text updates
    // briefly after the page is dropped).
    private volatile bool _disposed;

    private static readonly IconInfo CardsIcon = IconHelpers.FromRelativePaths(@"Assets\StoreLogo.png", @"Assets\StoreLogo.png");

    public SearchCardsPage(CardsService cardsService, CardsBoard board, IReadOnlyList<CardsList> listsOnBoard, bool searchArchived = false)
    {
        _cardsService = cardsService;
        _board = board;
        _listsOnBoard = listsOnBoard;
        _searchArchived = searchArchived;

        Icon = CardsIcon;
        Title = searchArchived
            ? $"Search archived cards on \"{board.Name}\""
            : $"Search cards on \"{board.Name}\"";
        Name = searchArchived ? "Search archived" : "Search cards";
        PlaceholderText = searchArchived
            ? "Type to search archived cards on this board…"
            : "Type to search cards on this board…";
    }

    public override void UpdateSearchText(string oldSearch, string newSearch)
    {
        // Cancel any in-flight search and start a new one. _disposed guards the
        // window where Dispose() has already cancelled-and-disposed the CTS but
        // this host-driven callback is still queued: calling .Cancel() on a
        // disposed CTS throws ObjectDisposedException.
        if (_disposed)
        {
            return;
        }

        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();

        var search = newSearch?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(search))
        {
            _results = [];
            _errorMessage = string.Empty;
            IsLoading = false;
            RaiseItemsChanged();
            return;
        }

        IsLoading = true;
        var ct = _searchCts.Token;

        Task.Run(async () =>
        {
            try
            {
                // Small delay to debounce rapid typing - avoids hammering the API.
                await Task.Delay(200, ct).ConfigureAwait(false);
                var cards = await _cardsService.SearchCardsOnBoardAsync(search, _board.Id, _searchArchived, ct).ConfigureAwait(false);
                // The open/archived restriction is applied by the server
                // (is:open / is:archived operator); this client-side filter is
                // only a safety net in case the operator is ever ignored.
                _results = _searchArchived
                    ? cards.Where(c => c.Closed).ToList()
                    : cards.Where(c => !c.Closed).ToList();
                _errorMessage = string.Empty;
            }
            catch (OperationCanceledException)
            {
                // Search was superseded by a newer one - do nothing.
                return;
            }
            catch (Exception ex)
            {
                _results = [];
                _errorMessage = $"{ex.GetType().Name}: {ex.Message}";
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    IsLoading = false;
                    RaiseItemsChanged();
                }
            }
        }, ct);
    }

    public override IListItem[] GetItems()
    {
        ShowDetails = CardsSettingsManager.Instance.AutoShowDetails;

        if (!string.IsNullOrEmpty(_errorMessage))
        {
            return
            [
                new ListItem(new NoOpCommand())
                {
                    Title = "Search failed",
                    Subtitle = _errorMessage,
                    Icon = new IconInfo("\uE783"), // Error icon
                },
            ];
        }

        if (_results.Count == 0 && !IsLoading)
        {
            var search = SearchText?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(search))
            {
                return
                [
                    new ListItem(new NoOpCommand())
                    {
                        Title = "Start typing to search",
                        Subtitle = _searchArchived
                            ? $"Search archived cards across all lists on \"{_board.Name}\""
                            : $"Search across all lists on \"{_board.Name}\"",
                        Icon = new IconInfo("\uE721"), // Search icon
                    },
                ];
            }

            return
            [
                new ListItem(new NoOpCommand())
                {
                    Title = "No cards found",
                    Subtitle = _searchArchived
                        ? $"No archived cards match \"{search}\" on this board"
                        : $"No cards match \"{search}\" on this board",
                    Icon = new IconInfo("\uE721"),
                },
            ];
        }

        var items = new List<IListItem>();

        foreach (var card in _results)
        {
            // Archived cards get a distinct icon (Delete/Archive) regardless of due state.
            var icon = _searchArchived
                ? new IconInfo("\uE74D") // Delete/Archive icon
                : card.DueComplete
                    ? new IconInfo("\uE73A") // CheckboxComposite - due date completed
                    : card.IsOverdue
                        ? new IconInfo("\uE814") // Important - overdue
                        : new IconInfo("\uE739"); // Checkbox - normal card

            var subtitle = string.IsNullOrEmpty(card.DueDisplay)
                ? string.Empty
                : card.DueDisplay;

            // Archived cards: Enter does nothing, matching the normal card list.
            ICommand command = !_searchArchived && !string.IsNullOrEmpty(card.ShortUrl)
                ? new OpenUrlCommand(card.ShortUrl) { Name = "Open in Trello", Icon = new IconInfo("\uE774") }
                : new NoOpCommand();

            items.Add(new ListItem(command)
            {
                Title = card.Name,
                Subtitle = subtitle,
                Icon = icon,
                Tags = CardsPage.BuildTags(card, 2),
                Details = BuildDetails(card),
                MoreCommands = BuildMoreCommands(card),
            });
        }

        return [.. items];
    }

    private Details BuildDetails(CardsCard card)
    {
        var metaElements = new List<DetailsElement>();

        var listName = _listsOnBoard.FirstOrDefault(l => l.Id == card.IdList)?.Name;
        if (!string.IsNullOrEmpty(listName))
        {
            metaElements.Add(new DetailsElement
            {
                Key = "List",
                Data = new DetailsLink() { Text = listName },
            });
        }

        if (!string.IsNullOrEmpty(card.DueDisplayWithTime))
        {
            metaElements.Add(new DetailsElement
            {
                Key = "Due",
                Data = new DetailsLink() { Text = card.DueDisplayWithTime },
            });
        }

        if (card.Labels is { Count: > 0 })
        {
            metaElements.Add(new DetailsElement
            {
                Key = "Labels",
                Data = new DetailsTags() { Tags = CardsPage.BuildTags(card, card.Labels.Count) },
            });
        }

        if (!string.IsNullOrEmpty(card.ShortUrl))
        {
            metaElements.Add(new DetailsElement
            {
                Key = string.Empty,
                Data = new DetailsCommands
                {
                    Commands =
                    [
                        new OpenUrlCommand(card.ShortUrl)
                        {
                            Name = "Open in Trello",
                            Icon = new IconInfo("\uE774"), // Globe
                        },
                    ],
                },
            });
        }

        return new Details
        {
            Title = card.Name,
            Body = card.Desc ?? string.Empty,
            Metadata = [.. metaElements],
        };
    }

    /// <summary>
    /// The first entry is the Ctrl+Enter action: Unarchive on the archived page.
    /// </summary>
    internal IContextItem[] BuildMoreCommands(CardsCard card)
    {
        var cmds = new List<IContextItem>();

        if (_searchArchived)
        {
            cmds.Add(new CommandContextItem(new UnarchiveCardCommand(_cardsService, card, () => OnCardUnarchived(card)))
            {
                Title = "Unarchive card",
            });

            if (!string.IsNullOrEmpty(card.ShortUrl))
            {
                cmds.Add(new CommandContextItem(new OpenUrlCommand(card.ShortUrl))
                {
                    Title = "Open in Trello",
                    Icon = new IconInfo("\uE774"), // Globe
                    RequestedShortcut = KeyChordHelpers.FromModifiers(ctrl: true, vkey: VirtualKey.O),
                });
            }
        }

        if (!string.IsNullOrEmpty(card.ShortUrl))
        {
            cmds.Add(new CommandContextItem(new CopyTextCommand(card.ShortUrl))
            {
                Title = "Copy card URL",
                RequestedShortcut = KeyChordHelpers.FromModifiers(ctrl: true, shift: true, vkey: VirtualKey.C),
            });
        }

        return [.. cmds];
    }

    private void OnCardUnarchived(CardsCard card)
    {
        _results = _results.Where(c => c.Id != card.Id).ToList();
        RaiseItemsChanged();
    }

    /// <summary>
    /// Disposes the cancellation token source. Called by the host when the page is cleaned up.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
