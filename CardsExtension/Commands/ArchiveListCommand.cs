using System;
using System.Threading;
using System.Threading.Tasks;
using CardsExtension.Models;
using CardsExtension.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace CardsExtension.Commands;

/// <summary>
/// Archives a list and its cards after a confirmation dialog. This is the only way
/// to remove a list: Trello has no delete for lists, and an archived list can be
/// restored from the board's archive in Trello.
/// </summary>
internal sealed partial class ArchiveListCommand : InvokableCommand
{
    private readonly CardsService _cardsService;
    private readonly CardsList _list;
    private readonly Action? _onCompleted;

    public ArchiveListCommand(CardsService cardsService, CardsList list, Action? onCompleted = null)
    {
        _cardsService = cardsService;
        _list = list;
        _onCompleted = onCompleted;
        Name = "Archive list";
        Icon = new IconInfo("\uE74D"); // Delete/Archive
    }

    public override CommandResult Invoke()
    {
        return CommandResult.Confirm(new ConfirmationArgs
        {
            Title = $"Archive list \"{_list.Name}\"?",
            Description = "The list and all its cards are removed from the board. You can restore them from the board's archive in Trello.",
            PrimaryCommand = new AnonymousCommand(Archive) { Name = "Archive", Result = CommandResult.KeepOpen() },
            IsPrimaryCommandCritical = true,
        });
    }

    private void Archive()
    {
        Task.Run(async () =>
        {
            try
            {
                await _cardsService.ArchiveListAsync(_list.Id, CancellationToken.None).ConfigureAwait(false);
                _onCompleted?.Invoke();

                var toast = new ToastStatusMessage(new StatusMessage { Message = $"List \"{_list.Name}\" archived", State = MessageState.Success });
                toast.Show();
            }
            catch (Exception ex)
            {
                var toast = new ToastStatusMessage($"Failed to archive list: {ex.Message}");
                toast.Show();
            }
        });
    }
}
