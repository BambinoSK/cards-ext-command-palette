using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CardsExtension.Models;
using CardsExtension.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace CardsExtension.Pages;

/// <summary>
/// ContentPage that hosts an Adaptive Card form for renaming a list.
/// API: PUT /1/lists/{listId} with { name }
/// </summary>
internal sealed partial class RenameListPage : ContentPage
{
    private readonly CardsService _cardsService;
    private readonly CardsList _list;
    private readonly Action? _onCompleted;

    public RenameListPage(CardsService cardsService, CardsList list, Action? onCompleted = null)
    {
        _cardsService = cardsService;
        _list = list;
        _onCompleted = onCompleted;
        Icon = new IconInfo("\uE8AC"); // Rename
        Title = "Rename list";
        Name = "Rename list";
    }

    // A new form on every opening, so text left behind by a cancelled rename is not shown again.
    public override IContent[] GetContent() => [new RenameListForm(_cardsService, _list, _onCompleted)];

    // ── Inner FormContent ────────────────────────────────────────────────────

    private sealed partial class RenameListForm : FormContent
    {
        private readonly CardsService _cardsService;
        private readonly CardsList _list;
        private readonly Action? _onCompleted;

        public RenameListForm(CardsService cardsService, CardsList list, Action? onCompleted)
        {
            _cardsService = cardsService;
            _list = list;
            _onCompleted = onCompleted;

            TemplateJson = """
            {
                "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
                "type": "AdaptiveCard",
                "version": "1.6",
                "body": [
                    {
                        "type": "TextBlock",
                        "size": "medium",
                        "weight": "bolder",
                        "text": "Rename list \"${name}\"",
                        "horizontalAlignment": "center",
                        "wrap": true,
                        "style": "heading"
                    },
                    {
                        "type": "Input.Text",
                        "label": "Name",
                        "style": "text",
                        "id": "ListName",
                        "isRequired": true,
                        "errorMessage": "Name cannot be empty",
                        "placeholder": "Enter new list name",
                        "value": "${name}",
                        "maxLength": 16384
                    }
                ],
                "actions": [
                    {
                        "type": "Action.Submit",
                        "title": "Save",
                        "data": {
                            "id": "RenameList"
                        }
                    }
                ]
            }
            """;

            DataJson = new JsonObject { ["name"] = list.Name }.ToJsonString();
        }

        public override CommandResult SubmitForm(string payload)
        {
            var formInput = JsonNode.Parse(payload)?.AsObject();
            var newName = formInput?["ListName"]?.ToString().Trim() ?? string.Empty;

            if (newName.Length == 0)
                return CommandResult.KeepOpen();

            if (newName == _list.Name)
                return CommandResult.GoBack();

            _ = Task.Run(async () =>
            {
                try
                {
                    await _cardsService.RenameListAsync(_list.Id, newName, CancellationToken.None).ConfigureAwait(false);
                    _onCompleted?.Invoke();
                }
                catch (Exception ex)
                {
                    var toast = new ToastStatusMessage($"Failed to rename list: {ex.Message}");
                    toast.Show();
                }
            });

            return CommandResult.GoBack();
        }
    }
}
