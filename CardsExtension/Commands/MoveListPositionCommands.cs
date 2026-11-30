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
/// Moves a list one place up (left on the board) or down (right).
/// The target pos comes from <see cref="MovePosition"/>.
/// </summary>
internal sealed partial class MoveListCommand : InvokableCommand
{
    private readonly CardsService _cardsService;
    private readonly CardsList _list;
    // A provider because the page replaces its lists on reload while this command stays cached.
    private readonly Func<IReadOnlyList<CardsList>> _getLists;
    private readonly bool _up;
    private readonly Action? _onCompleted;

    public MoveListCommand(CardsService cardsService, CardsList list, Func<IReadOnlyList<CardsList>> getLists, bool up, Action? onCompleted = null)
    {
        _cardsService = cardsService;
        _list = list;
        _getLists = getLists;
        _up = up;
        _onCompleted = onCompleted;
        Name = up ? "Move up" : "Move down";
        Icon = new IconInfo(up ? "\uE74A" : "\uE74B"); // Up / Down
    }

    public override CommandResult Invoke()
    {
        var sorted = _getLists().OrderBy(l => l.Pos).ToList();
        var index = sorted.FindIndex(l => l.Id == _list.Id);
        if (index < 0)
            return CommandResult.KeepOpen();

        var positions = sorted.Select(l => l.Pos).ToList();
        var (newPos, estimate) = _up ? MovePosition.Up(positions, index) : MovePosition.Down(positions, index);

        Task.Run(async () =>
        {
            try
            {
                var serverPos = await _cardsService.UpdateListPositionAsync(_list.Id, newPos, CancellationToken.None).ConfigureAwait(false);
                sorted[index].Pos = double.IsNaN(serverPos) ? estimate : serverPos;
                _onCompleted?.Invoke();
            }
            catch (Exception ex)
            {
                var toast = new ToastStatusMessage($"Failed to move list: {ex.Message}");
                toast.Show();
            }
        });

        return CommandResult.KeepOpen();
    }
}
