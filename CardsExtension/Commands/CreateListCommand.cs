using System;
using System.Threading;
using System.Threading.Tasks;
using CardsExtension.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace CardsExtension.Commands;

/// <summary>
/// Creates a list named after the search text at the right-hand end of a board.
/// Invoked from the ListsPage "Create list" row.
/// </summary>
internal sealed partial class CreateListCommand : InvokableCommand
{
    private readonly CardsService _cardsService;
    private readonly string _boardId;
    private readonly string _listName;
    private readonly Action? _onCompleted;

    public CreateListCommand(CardsService cardsService, string boardId, string listName, Action? onCompleted = null)
    {
        _cardsService = cardsService;
        _boardId = boardId;
        _listName = listName;
        _onCompleted = onCompleted;
        Name = "Create list";
        Icon = new IconInfo("\uE710"); // Add
    }

    public override CommandResult Invoke()
    {
        Task.Run(async () =>
        {
            try
            {
                await _cardsService.CreateListAsync(_boardId, _listName, "bottom", CancellationToken.None).ConfigureAwait(false);
                _onCompleted?.Invoke();

                var toast = new ToastStatusMessage(new StatusMessage { Message = $"List \"{_listName}\" created", State = MessageState.Success });
                toast.Show();
            }
            catch (Exception ex)
            {
                var toast = new ToastStatusMessage($"Failed to create list: {ex.Message}");
                toast.Show();
            }
        });

        return CommandResult.KeepOpen();
    }
}
