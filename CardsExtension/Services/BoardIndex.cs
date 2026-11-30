using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CardsExtension.Models;

namespace CardsExtension.Services;

/// <summary>
/// In-memory index of the member's open boards, their open lists and open
/// cards, used to answer the main Command Palette search. Loaded lazily and
/// refreshed in the background; matching never waits for the network.
/// </summary>
internal sealed class BoardIndex
{
    internal const int MinQueryLength = 2;

    private static readonly TimeSpan RefreshAfter = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReloadAfterChange = TimeSpan.FromSeconds(2);

    // One request per board on each refresh, spread out to stay clear of the API rate limit.
    private static readonly RequestPacer CardFetchPacer = new(capacity: 10, refillPerSecond: 2);

    /// <summary>A board (List and Card null), a list on that board (Card null), or a card on that list.</summary>
    internal sealed record Entry(CardsBoard Board, CardsList? List, CardsCard? Card = null)
    {
        public string Name => Card?.Name ?? List?.Name ?? Board.Name;

        /// <summary>Boards before lists before cards when the match is equally good.</summary>
        internal int KindOrder => Card is not null ? 2 : List is not null ? 1 : 0;
    }

    private readonly CardsService _cardsService;
    private IReadOnlyList<Entry> _entries = [];
    private long _nextLoadTicks;
    private int _loading;
    // Bumped by Clear so a load that was in flight at sign-out is discarded.
    private int _generation;
    // Bumped by MarkStale so a load that was in flight at the time does not count as fresh.
    private int _invalidations;
    private readonly Timer _reloadTimer;

    public BoardIndex(CardsService cardsService)
    {
        _cardsService = cardsService;
        _reloadTimer = new Timer(_ => EnsureFresh());
        _cardsService.DataChanged += OnDataChanged;
    }

    /// <summary>Raised on a background thread after a load changed the entries.</summary>
    public event Action? Updated;

    /// <summary>Starts a background load when the index is empty or stale; returns immediately.</summary>
    public void EnsureFresh()
    {
        if (DateTime.UtcNow.Ticks < Interlocked.Read(ref _nextLoadTicks))
            return;

        if (Interlocked.Exchange(ref _loading, 1) == 1)
            return;

        _ = LoadAsync();
    }

    /// <summary>Marks the index stale after a card changed, and starts a reload.</summary>
    public void Invalidate()
    {
        MarkStale();
        EnsureFresh();
    }

    private void MarkStale()
    {
        Interlocked.Increment(ref _invalidations);
        Interlocked.Exchange(ref _nextLoadTicks, 0);
    }

    /// <summary>
    /// Reloads shortly after the last change, so a burst of edits costs one reload. The reload
    /// cannot wait for the next search: the host shows fallback results that arrive after a
    /// query only once the query changes.
    /// </summary>
    private void OnDataChanged()
    {
        MarkStale();
        _reloadTimer.Change(ReloadAfterChange, Timeout.InfiniteTimeSpan);
    }

    public void Clear()
    {
        Interlocked.Increment(ref _generation);
        _entries = [];
        Interlocked.Exchange(ref _nextLoadTicks, 0);
        Updated?.Invoke();
    }

    internal async Task LoadAsync()
    {
        var generation = Volatile.Read(ref _generation);
        var invalidations = Volatile.Read(ref _invalidations);
        try
        {
            var boards = (await _cardsService.GetBoardsWithListsAsync(CancellationToken.None).ConfigureAwait(false))
                .Where(b => !b.Closed)
                .ToList();
            if (generation != Volatile.Read(ref _generation))
                return;

            var previousCards = CardsByBoard(_entries);

            // Boards and lists are searchable while the cards are still loading.
            _entries = BuildEntries(boards, previousCards);
            Updated?.Invoke();

            var cards = await LoadCardsAsync(boards, previousCards).ConfigureAwait(false);
            if (generation != Volatile.Read(ref _generation))
                return;

            _entries = BuildEntries(boards, cards);
            var next = invalidations == Volatile.Read(ref _invalidations) ? DateTime.UtcNow + RefreshAfter : DateTime.MinValue;
            Interlocked.Exchange(ref _nextLoadTicks, next.Ticks);
            Updated?.Invoke();
        }
        catch (Exception)
        {
            // Matching keeps serving the previous entries until a retry succeeds.
            Interlocked.Exchange(ref _nextLoadTicks, (DateTime.UtcNow + RetryAfterFailure).Ticks);
        }
        finally
        {
            Volatile.Write(ref _loading, 0);
            if (invalidations != Volatile.Read(ref _invalidations))
                _reloadTimer.Change(ReloadAfterChange, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task<Dictionary<string, IReadOnlyList<CardsCard>>> LoadCardsAsync(
        IReadOnlyList<CardsBoard> boards, IReadOnlyDictionary<string, IReadOnlyList<CardsCard>> previousCards)
    {
        var loads = boards.Select(async board =>
        {
            try
            {
                await CardFetchPacer.WaitAsync(1, CancellationToken.None).ConfigureAwait(false);
                IReadOnlyList<CardsCard> cards = await _cardsService.GetBoardCardsAsync(board.Id).ConfigureAwait(false);
                return (board.Id, Cards: cards);
            }
            catch (Exception)
            {
                // A board whose cards failed to load keeps the cards from the last good load.
                return (board.Id, Cards: previousCards.GetValueOrDefault(board.Id) ?? []);
            }
        });

        var results = await Task.WhenAll(loads).ConfigureAwait(false);
        return results.ToDictionary(r => r.Id, r => r.Cards);
    }

    private static Dictionary<string, IReadOnlyList<CardsCard>> CardsByBoard(IEnumerable<Entry> entries) =>
        entries
            .Where(e => e.Card is not null)
            .GroupBy(e => e.Board.Id)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<CardsCard>)g.Select(e => e.Card!).ToList());

    internal static List<Entry> BuildEntries(
        IEnumerable<CardsBoard> boards, IReadOnlyDictionary<string, IReadOnlyList<CardsCard>>? cardsByBoard = null)
    {
        var entries = new List<Entry>();
        foreach (var board in boards.Where(b => !b.Closed))
        {
            entries.Add(new Entry(board, null));
            var openLists = new Dictionary<string, CardsList>();
            foreach (var list in board.Lists ?? [])
            {
                if (list.Closed)
                    continue;

                openLists[list.Id] = list;
                entries.Add(new Entry(board, list));
            }

            if (cardsByBoard?.GetValueOrDefault(board.Id) is not { } cards)
                continue;

            // Cards on an archived list are hidden in Trello, so they are left out too.
            foreach (var card in cards)
            {
                if (!card.Closed && openLists.TryGetValue(card.IdList, out var list))
                    entries.Add(new Entry(board, list, card));
            }
        }

        return entries;
    }

    /// <summary>Open cards on a list, top to bottom, as last loaded.</summary>
    public IReadOnlyList<CardsCard> CardsInList(string listId) => CardsInList(_entries, listId);

    internal static IReadOnlyList<CardsCard> CardsInList(IReadOnlyList<Entry> entries, string listId) =>
        entries
            .Where(e => e.Card is not null && e.Card.IdList == listId)
            .Select(e => e.Card!)
            .OrderBy(c => c.Pos)
            .ToList();

    /// <summary>Best matches for the query, at most <paramref name="max"/>.</summary>
    public IReadOnlyList<Entry> Match(string query, int max) => Match(_entries, query, max);

    internal static IReadOnlyList<Entry> Match(IReadOnlyList<Entry> entries, string query, int max)
    {
        query = query?.Trim() ?? string.Empty;
        if (query.Length < MinQueryLength || entries.Count == 0)
            return [];

        return entries
            .Select(e => (Entry: e, Score: Score(e.Name, query)))
            .Where(m => m.Score >= 0)
            .OrderBy(m => m.Score)
            .ThenBy(m => m.Entry.KindOrder)
            .ThenBy(m => m.Entry.Name.Length)
            .Take(max)
            .Select(m => m.Entry)
            .ToList();
    }

    /// <summary>Lower is better: 0 exact, 1 prefix, 2 word prefix, 3 substring; -1 no match.</summary>
    private static int Score(string name, string query)
    {
        if (name.Equals(query, StringComparison.OrdinalIgnoreCase))
            return 0;
        if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            return 1;

        var index = name.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            return -1;

        while (index > 0)
        {
            if (!char.IsLetterOrDigit(name[index - 1]))
                return 2;
            index = name.IndexOf(query, index + 1, StringComparison.OrdinalIgnoreCase);
        }

        return 3;
    }
}
