using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CardsExtension.Helpers;
using CardsExtension.Models;
using CardsExtension.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace CardsExtension.Commands;

/// <summary>
/// Moves a card up (toward the top) by exactly one position within its list.
/// The target pos comes from <see cref="MovePosition"/>.
/// </summary>
internal sealed partial class MoveCardUpCommand : InvokableCommand
{
    private readonly CardsService _cardsService;
    private readonly CardsCard _card;
    // A provider because the page replaces its card list on reload while this command stays cached.
    private readonly Func<IReadOnlyList<CardsCard>> _getOrderedCards;
    private readonly Action? _onCompleted;

    public MoveCardUpCommand(CardsService cardsService, CardsCard card, Func<IReadOnlyList<CardsCard>> getOrderedCards, Action? onCompleted = null)
    {
        _cardsService = cardsService;
        _card = card;
        _getOrderedCards = getOrderedCards;
        _onCompleted = onCompleted;
        Name = "Move up";
        Icon = new IconInfo("\uE74A"); // Up icon
    }

    public override CommandResult Invoke()
    {
        // Sort cards by pos ascending (top → bottom) to ensure correct adjacency.
        // The API may not return cards in pos order, so we sort here.
        var sortedCards = _getOrderedCards().OrderBy(c => c.Pos).ToList();

        // Find the current card's index; the card above is at index-1.
        var currentIndex = -1;
        for (var i = 0; i < sortedCards.Count; i++)
        {
            if (sortedCards[i].Id == _card.Id)
            {
                currentIndex = i;
                break;
            }
        }

        if (currentIndex < 0)
        {
            // Card not found in the list - nothing to do.
            return CommandResult.KeepOpen();
        }

        var (newPos, newPosNumeric) = MovePosition.Up(sortedCards.Select(c => c.Pos).ToList(), currentIndex);

        Task.Run(async () =>
        {
            try
            {
                var serverPos = await _cardsService.UpdateCardPositionAsync(_card.Id, newPos, CancellationToken.None).ConfigureAwait(false);

                // Apply the SERVER-assigned pos (from the PUT response) - it is
                // the ground truth for the real order. NaN means the
                // response body had no parseable pos; fall back to the locally
                // computed value.
                _card.Pos = double.IsNaN(serverPos) ? newPosNumeric : serverPos;
                _onCompleted?.Invoke();
            }
            catch (Exception ex)
            {
                // Show a toast so the user knows the move failed (e.g. rate limit).
                var toast = new ToastStatusMessage($"Failed to move card: {ex.Message}");
                toast.Show();
            }
        });

        return CommandResult.KeepOpen();
    }
}

/// <summary>
/// Moves a card down (toward the bottom) by exactly one position within its list.
/// The target pos comes from <see cref="MovePosition"/>.
/// </summary>
internal sealed partial class MoveCardDownCommand : InvokableCommand
{
    private readonly CardsService _cardsService;
    private readonly CardsCard _card;
    // A provider because the page replaces its card list on reload while this command stays cached.
    private readonly Func<IReadOnlyList<CardsCard>> _getOrderedCards;
    private readonly Action? _onCompleted;

    public MoveCardDownCommand(CardsService cardsService, CardsCard card, Func<IReadOnlyList<CardsCard>> getOrderedCards, Action? onCompleted = null)
    {
        _cardsService = cardsService;
        _card = card;
        _getOrderedCards = getOrderedCards;
        _onCompleted = onCompleted;
        Name = "Move down";
        Icon = new IconInfo("\uE74B"); // Down icon
    }

    public override CommandResult Invoke()
    {
        // Sort cards by pos ascending (top → bottom) to ensure correct adjacency.
        // The API may not return cards in pos order, so we sort here.
        var sortedCards = _getOrderedCards().OrderBy(c => c.Pos).ToList();

        // Find the current card's index; the card below is at index+1.
        var currentIndex = -1;
        for (var i = 0; i < sortedCards.Count; i++)
        {
            if (sortedCards[i].Id == _card.Id)
            {
                currentIndex = i;
                break;
            }
        }

        if (currentIndex < 0)
        {
            // Card not found in the list - nothing to do.
            return CommandResult.KeepOpen();
        }

        var (newPos, newPosNumeric) = MovePosition.Down(sortedCards.Select(c => c.Pos).ToList(), currentIndex);

        Task.Run(async () =>
        {
            try
            {
                var serverPos = await _cardsService.UpdateCardPositionAsync(_card.Id, newPos, CancellationToken.None).ConfigureAwait(false);

                // Apply the SERVER-assigned pos (from the PUT response) - it is
                // the ground truth for the real API order. NaN means the
                // response body had no parseable pos; fall back to the locally
                // computed value.
                _card.Pos = double.IsNaN(serverPos) ? newPosNumeric : serverPos;
                _onCompleted?.Invoke();
            }
            catch (Exception ex)
            {
                // Show a toast so the user knows the move failed (e.g. rate limit).
                var toast = new ToastStatusMessage($"Failed to move card: {ex.Message}");
                toast.Show();
            }
        });

        return CommandResult.KeepOpen();
    }
}
