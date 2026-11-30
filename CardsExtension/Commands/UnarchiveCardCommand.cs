using System;
using System.Threading;
using System.Threading.Tasks;
using CardsExtension.Models;
using CardsExtension.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace CardsExtension.Commands;

/// <summary>
/// Unarchives a card via PUT /1/cards/{cardId}?closed=false.
/// </summary>
internal sealed partial class UnarchiveCardCommand : InvokableCommand
{
    private readonly CardsService _cardsService;
    private readonly CardsCard _card;
    private readonly Action? _onCompleted;

    public UnarchiveCardCommand(CardsService cardsService, CardsCard card, Action? onCompleted = null)
    {
        _cardsService = cardsService;
        _card = card;
        _onCompleted = onCompleted;
        Name = "Unarchive card";
        Icon = new IconInfo("\uE777"); // UpdateRestore
    }

    public override CommandResult Invoke()
    {
        Task.Run(async () =>
        {
            try
            {
                await _cardsService.UnarchiveCardAsync(_card.Id, CancellationToken.None).ConfigureAwait(false);
                _onCompleted?.Invoke();
                new ToastStatusMessage($"Unarchived \"{_card.Name}\"").Show();
            }
            catch (Exception ex)
            {
                new ToastStatusMessage($"Failed to unarchive card: {ex.Message}").Show();
            }
        });

        return CommandResult.KeepOpen();
    }
}
