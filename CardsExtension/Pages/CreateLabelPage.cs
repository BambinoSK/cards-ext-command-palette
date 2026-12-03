using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CardsExtension.Models;
using CardsExtension.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace CardsExtension.Pages;

/// <summary>
/// ContentPage that hosts an Adaptive Card form for creating a label on a board.
/// API: POST /1/labels with { name, color, idBoard }
/// </summary>
internal sealed partial class CreateLabelPage : ContentPage
{
    internal const string NoColor = "none";

    /// <summary>Every color Trello offers for a label, each in its subtle, plain and bold shade, then none.</summary>
    internal static readonly (string Value, string Title)[] Colors =
    [
        .. new[] { "green", "yellow", "orange", "red", "purple", "blue", "sky", "lime", "pink", "black" }
            .SelectMany(c => new[] { ($"{c}_light", $"Subtle {c}"), (c, Capitalize(c)), ($"{c}_dark", $"Bold {c}") }),
        (NoColor, "No color"),
    ];

    private readonly CardsService _cardsService;
    private readonly CardsBoard _board;

    public CreateLabelPage(CardsService cardsService, CardsBoard board)
    {
        _cardsService = cardsService;
        _board = board;
        Icon = new IconInfo("\uE8EC"); // Tag
        Title = "Create label";
        Name = "Create label";
    }

    // A new form on every opening, so text left behind by a cancelled form is not shown again.
    public override IContent[] GetContent() => [new CreateLabelForm(_cardsService, _board)];

    private static string Capitalize(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    // ── Inner FormContent ────────────────────────────────────────────────────

    private sealed partial class CreateLabelForm : FormContent
    {
        private readonly CardsService _cardsService;
        private readonly CardsBoard _board;

        public CreateLabelForm(CardsService cardsService, CardsBoard board)
        {
            _cardsService = cardsService;
            _board = board;

            var template = JsonNode.Parse("""
            {
                "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
                "type": "AdaptiveCard",
                "version": "1.6",
                "body": [
                    {
                        "type": "TextBlock",
                        "size": "medium",
                        "weight": "bolder",
                        "text": "Create label on \"${board}\"",
                        "horizontalAlignment": "center",
                        "wrap": true,
                        "style": "heading"
                    },
                    {
                        "type": "Input.Text",
                        "label": "Name",
                        "style": "text",
                        "id": "LabelName",
                        "isRequired": true,
                        "errorMessage": "Name cannot be empty",
                        "placeholder": "Enter label name",
                        "maxLength": 16384
                    },
                    {
                        "type": "Input.ChoiceSet",
                        "label": "Color",
                        "id": "LabelColor",
                        "style": "compact",
                        "value": "green"
                    }
                ],
                "actions": [
                    {
                        "type": "Action.Submit",
                        "title": "Save",
                        "data": {
                            "id": "CreateLabel"
                        }
                    }
                ]
            }
            """)!;

            template["body"]![2]!["choices"] = new JsonArray([.. Colors.Select(c => (JsonNode)new JsonObject
            {
                ["title"] = $"{EditCardPage.ColorDot(c.Value == NoColor ? null : c.Value)} {c.Title}",
                ["value"] = c.Value,
            })]);

            TemplateJson = template.ToJsonString();
            DataJson = new JsonObject { ["board"] = board.Name }.ToJsonString();
        }

        public override CommandResult SubmitForm(string payload)
        {
            var formInput = JsonNode.Parse(payload)?.AsObject();
            var name = formInput?["LabelName"]?.ToString().Trim() ?? string.Empty;
            if (name.Length == 0)
                return CommandResult.KeepOpen();

            var value = formInput?["LabelColor"]?.ToString();
            var color = string.IsNullOrEmpty(value) || value == NoColor ? null : value;

            _ = Task.Run(async () =>
            {
                try
                {
                    await _cardsService.CreateLabelAsync(_board.Id, name, color, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    var toast = new ToastStatusMessage($"Failed to create label: {ex.Message}");
                    toast.Show();
                }
            });

            return CommandResult.GoBack();
        }
    }
}
