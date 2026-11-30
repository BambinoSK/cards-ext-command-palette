using System.Threading;
using CardsExtension.Auth;
using CardsExtension.Services;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace CardsExtension.Pages;

/// <summary>
/// One row in the main Command Palette search: the board, list or card ranked
/// <c>rank</c> for the current query. The host hides a fallback whose Title is empty.
/// </summary>
internal sealed partial class BoardListFallbackItem : FallbackCommandItem
{
    internal const int Count = 3;

    private static readonly IconInfo BoardIcon = IconHelpers.FromRelativePaths(@"Assets\StoreLogo.png", @"Assets\StoreLogo.png");
    private static readonly IconInfo ListIcon = new("\uE8FD"); // BulletedList
    private static readonly IconInfo CardIcon = new("\uE739"); // Checkbox
    private static readonly IconInfo CompleteCardIcon = new("\uE73A"); // CheckboxComposite
    private static readonly IconInfo OverdueCardIcon = new("\uE814"); // Important

    private readonly CardsService _cardsService;
    private readonly BoardIndex _index;
    private readonly int _rank;
    private readonly string _id;
    private readonly Lock _lock = new();
    private string _query = string.Empty;
    private BoardIndex.Entry? _shown;

    public BoardListFallbackItem(CardsService cardsService, BoardIndex index, int rank)
        : base(
            new NoOpCommand { Id = FallbackId(rank) },
            rank == 0 ? "Trello boards, lists and cards" : $"Trello boards, lists and cards (match {rank + 1})",
            FallbackId(rank))
    {
        _cardsService = cardsService;
        _index = index;
        _rank = rank;
        _id = FallbackId(rank);
        Title = string.Empty;
        _index.Updated += Refresh;
    }

    /// <summary>
    /// The host keys this fallback's settings (such as Include in global results) by its current
    /// Command.Id, so every command it shows carries this id instead of its own.
    /// </summary>
    internal static string FallbackId(int rank) => $"{ExtensionIdentity.ProviderId}.fallback.boards.{rank}";

    public override void UpdateQuery(string query)
    {
        lock (_lock)
        {
            _query = query?.Trim() ?? string.Empty;
        }

        if (_rank == 0 && _query.Length >= BoardIndex.MinQueryLength && AuthService.Instance.IsAuthenticated)
        {
            _index.EnsureFresh();
        }

        Refresh();
    }

    private void Refresh()
    {
        lock (_lock)
        {
            var matches = AuthService.Instance.IsAuthenticated ? _index.Match(_query, _rank + 1) : [];
            Show(_rank < matches.Count ? matches[_rank] : null);
        }
    }

    internal void Show(BoardIndex.Entry? entry)
    {
        lock (_lock)
        {
            if (entry == _shown)
                return;

            _shown = entry;
            if (entry is null)
            {
                Title = string.Empty;
                Subtitle = string.Empty;
                Command = new NoOpCommand { Id = _id };
                return;
            }

            if (entry.Card is { } card)
            {
                Command = new CardActionsPage(card, _cardsService, entry.Board.Lists ?? [], _index.CardsInList(card.IdList), _index.Invalidate) { Id = _id };
                Icon = card.DueComplete ? CompleteCardIcon : card.IsOverdue ? OverdueCardIcon : CardIcon;
                Subtitle = $"Card in {entry.List!.Name} on {entry.Board.Name}";
            }
            else if (entry.List is null)
            {
                Command = new ListsPage(_cardsService, entry.Board) { Id = _id };
                Icon = BoardIcon;
                Subtitle = "Trello board";
            }
            else
            {
                Command = new CardsPage(_cardsService, entry.List, entry.Board.Lists ?? []) { Id = _id };
                Icon = ListIcon;
                Subtitle = $"List on {entry.Board.Name}";
            }

            Title = entry.Name;
        }
    }
}
