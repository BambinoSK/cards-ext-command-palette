using System;
using System.Collections.Generic;
using System.Globalization;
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
/// ContentPage that hosts an Adaptive Card form for editing a card's title,
/// description, due date and labels together.
/// API: PUT /1/cards/{cardId} with { name, desc, idLabels, due } (single request)
/// </summary>
internal sealed partial class EditCardPage : ContentPage
{
    private readonly CardsService _cardsService;
    private readonly CardsCard _card;
    private readonly Action? _onCompleted;
    private IContent[] _content = [];
    private int _loading;
    // Set when a load finishes; the GetContent call that answers its RaiseItemsChanged consumes it.
    private int _loaded;

    public EditCardPage(CardsService cardsService, CardsCard card, Action? onCompleted = null)
    {
        _cardsService = cardsService;
        _card = card;
        _onCompleted = onCompleted;
        Icon = new IconInfo("\uE8AC"); // Rename
        Title = "Edit card";
        Name = "Edit card";
    }

    /// <summary>
    /// The host calls this when the page is opened and after the page's own RaiseItemsChanged.
    /// Every opening loads the card afresh, because card pages keep this page between openings.
    /// The form appears only once loaded, so nothing typed into it is lost to a re-render.
    /// </summary>
    public override IContent[] GetContent()
    {
        if (Interlocked.Exchange(ref _loaded, 0) == 1)
            return _content;

        if (Interlocked.Exchange(ref _loading, 1) == 0)
        {
            IsLoading = true;
            _ = Task.Run(LoadAsync);
        }

        return [];
    }

    private async Task LoadAsync()
    {
        // The caller's copy may be stale or partial (search results carry no desc or labels).
        var card = _card;
        List<CardsLabel>? boardLabels = null;
        string? labelsError = null;
        try
        {
            card = await _cardsService.GetCardAsync(_card.Id).ConfigureAwait(false) ?? _card;
            boardLabels = await _cardsService.GetBoardLabelsAsync(card.IdBoard).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            labelsError = ex.Message;
        }

        _content = [new EditCardForm(_cardsService, card, boardLabels, labelsError, _onCompleted)];
        IsLoading = false;
        Volatile.Write(ref _loaded, 1);
        Volatile.Write(ref _loading, 0);
        RaiseItemsChanged();
    }

    /// <summary>The label's name; its color instead when unnamed, or in brackets when another label has the same name.</summary>
    internal static string LabelTitle(CardsLabel label, bool nameIsShared)
    {
        var color = ColorText(label.Color);
        if (string.IsNullOrWhiteSpace(label.Name))
            return color.Length > 0 ? char.ToUpperInvariant(color[0]) + color[1..] : "No color";
        return nameIsShared && color.Length > 0 ? $"{label.Name} ({color})" : label.Name;
    }

    /// <summary>A Trello color id in the words Trello shows, e.g. "yellow_light" as "subtle yellow".</summary>
    private static string ColorText(string? color)
    {
        if (string.IsNullOrEmpty(color))
            return string.Empty;
        var parts = color.Split('_', 2);
        return parts.Length == 2 && parts[1] == "light" ? $"subtle {parts[0]}"
            : parts.Length == 2 && parts[1] == "dark" ? $"bold {parts[0]}"
            : color.Replace('_', ' ');
    }

    /// <summary>A colored circle emoji for a Trello label color; Adaptive Card button titles cannot paint colors.</summary>
    internal static string ColorDot(string? color) => (color?.Split('_')[0]) switch
    {
        "red" => "\U0001F534",
        "orange" => "\U0001F7E0",
        "yellow" => "\U0001F7E1",
        "green" or "lime" => "\U0001F7E2",
        "blue" or "sky" => "\U0001F535",
        "purple" or "pink" => "\U0001F7E3",
        "black" => "\U000026AB",
        _ => "\U000026AA",
    };

    /// <summary>
    /// The due date the form's fields describe, in local time; null when the date is empty.
    /// A date without a time is due at noon. False when the fields cannot be read.
    /// </summary>
    internal static bool TryReadDue(string? date, string? time, out DateTimeOffset? due)
    {
        due = null;
        if (string.IsNullOrWhiteSpace(date))
            return true;
        if (!DateTime.TryParseExact(date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return false;

        var timeOfDay = new TimeSpan(12, 0, 0);
        if (!string.IsNullOrWhiteSpace(time)
            && !TimeSpan.TryParseExact(time.Trim(), [@"hh\:mm", @"hh\:mm\:ss"], CultureInfo.InvariantCulture, out timeOfDay))
            return false;

        due = new DateTimeOffset(DateTime.SpecifyKind(day + timeOfDay, DateTimeKind.Local));
        return true;
    }

    // ── Inner FormContent ────────────────────────────────────────────────────

    /// <summary>
    /// Adaptive Card form with Title (required), Description (optional, clearable
    /// to empty), Due date and time, and Labels: one pill button per board label,
    /// clicked to toggle.
    /// On Save, PUTs the changed fields in one request and navigates back.
    /// </summary>
    private sealed partial class EditCardForm : FormContent
    {
        // The host's action set shows a limited number of buttons per row; more go to an overflow menu.
        private const int PillsPerRow = 5;
        private const string ToggleLabelAction = "toggleLabel";

        private readonly CardsService _cardsService;
        private readonly CardsCard _card;
        private readonly Action? _onCompleted;
        private readonly List<(string Id, string Title)> _pills = [];
        // Null when the board's labels could not be loaded: labels are then left untouched.
        private readonly HashSet<string>? _initialLabelIds;
        private readonly HashSet<string> _selectedLabelIds = [];
        private readonly DateTime? _initialDueLocal;
        private string _title;
        private string _desc;
        private string _dueDate = string.Empty;
        private string _dueTime = string.Empty;

        public EditCardForm(CardsService cardsService, CardsCard card, IReadOnlyList<CardsLabel>? boardLabels, string? labelsError, Action? onCompleted)
        {
            _cardsService = cardsService;
            _card = card;
            _onCompleted = onCompleted;
            _title = card.Name;
            _desc = card.Desc;
            if (card.TryGetDueUtc(out var dueUtc))
            {
                // Minutes only: the form cannot show seconds, so they must not count as a change.
                var local = dueUtc.ToLocalTime();
                _initialDueLocal = local.AddTicks(-(local.Ticks % TimeSpan.TicksPerMinute));
                _dueDate = _initialDueLocal.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                _dueTime = _initialDueLocal.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
            }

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
                        "text": "Edit card \"${title}\"",
                        "horizontalAlignment": "center",
                        "wrap": true,
                        "style": "heading"
                    },
                    {
                        "type": "Input.Text",
                        "label": "Title",
                        "style": "text",
                        "id": "CardTitle",
                        "isRequired": true,
                        "errorMessage": "Title cannot be empty",
                        "placeholder": "Enter new card title",
                        "value": "${currentTitle}",
                        "isMultiline": true,
                        "maxLength": 16384
                    },
                    {
                        "type": "Input.Text",
                        "label": "Description",
                        "style": "text",
                        "id": "CardDescription",
                        "placeholder": "Describe this card (optional)",
                        "value": "${currentDesc}",
                        "isMultiline": true,
                        "maxLength": 16384
                    },
                    {
                        "type": "ColumnSet",
                        "columns": [
                            {
                                "type": "Column",
                                "width": "stretch",
                                "items": [
                                    {
                                        "type": "Input.Date",
                                        "label": "Due date",
                                        "id": "CardDueDate",
                                        "value": "${currentDueDate}"
                                    }
                                ]
                            },
                            {
                                "type": "Column",
                                "width": "stretch",
                                "items": [
                                    {
                                        "type": "Input.Time",
                                        "label": "Due time",
                                        "id": "CardDueTime",
                                        "value": "${currentDueTime}"
                                    }
                                ]
                            }
                        ]
                    },
                    {
                        "type": "TextBlock",
                        "text": "Labels",
                        "spacing": "Medium"
                    }
                ],
                "actions": [
                    {
                        "type": "Action.Submit",
                        "title": "Save",
                        "data": {
                            "id": "EditCard"
                        }
                    }
                ]
            }
            """)!;

            var body = template["body"]!.AsArray();
            if (boardLabels is null)
            {
                body.Add(Note($"Labels could not be loaded: {labelsError}"));
            }
            else if (boardLabels.Count == 0)
            {
                body.Add(Note("This board has no labels."));
            }
            else
            {
                // Labels the card has but the board list lacks stay as pills, so saving cannot drop them.
                var labels = boardLabels.Concat(card.Labels.Where(l => boardLabels.All(b => b.Id != l.Id))).ToList();
                var sharedNames = labels.GroupBy(l => l.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                    .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // Sorted by name: the API orders labels by use, which shifts as cards are labelled.
                _pills.AddRange(labels
                    .Select(l => (l.Id, Title: $"{ColorDot(l.Color)} {LabelTitle(l, sharedNames.Contains(l.Name.Trim()))}"))
                    .OrderBy(p => p.Title[(p.Title.IndexOf(' ') + 1)..], StringComparer.CurrentCultureIgnoreCase));
                _initialLabelIds = [.. card.Labels.Select(l => l.Id)];
                _selectedLabelIds.UnionWith(_initialLabelIds);

                // Pill titles and styles are bound to DataJson, so a toggle only rewrites the data.
                for (var row = 0; row < _pills.Count; row += PillsPerRow)
                {
                    body.Add(new JsonObject
                    {
                        ["type"] = "ActionSet",
                        ["spacing"] = "Small",
                        ["actions"] = new JsonArray([.. Enumerable.Range(row, Math.Min(PillsPerRow, _pills.Count - row))
                            .Select(i => (JsonNode)new JsonObject
                            {
                                ["type"] = "Action.Submit",
                                ["title"] = $"${{pillTitle{i}}}",
                                ["style"] = $"${{pillStyle{i}}}",
                                ["data"] = new JsonObject { ["action"] = ToggleLabelAction, ["labelId"] = _pills[i].Id },
                            })]),
                    });
                }
            }

            TemplateJson = template.ToJsonString();
            DataJson = BuildData();
        }

        private string BuildData()
        {
            var data = new JsonObject
            {
                ["title"] = _card.Name,
                ["currentTitle"] = _title,
                ["currentDesc"] = _desc,
                ["currentDueDate"] = _dueDate,
                ["currentDueTime"] = _dueTime,
            };
            for (var i = 0; i < _pills.Count; i++)
            {
                var selected = _selectedLabelIds.Contains(_pills[i].Id);
                data[$"pillTitle{i}"] = selected ? $"\u2713 {_pills[i].Title}" : _pills[i].Title;
                data[$"pillStyle{i}"] = selected ? "positive" : "default";
            }

            return data.ToJsonString();
        }

        public override CommandResult SubmitForm(string inputs, string data)
        {
            var formInput = JsonNode.Parse(inputs)?.AsObject();
            _title = formInput?["CardTitle"]?.ToString() ?? string.Empty;
            _desc = formInput?["CardDescription"]?.ToString() ?? string.Empty;
            _dueDate = formInput?["CardDueDate"]?.ToString() ?? string.Empty;
            _dueTime = formInput?["CardDueTime"]?.ToString() ?? string.Empty;

            var action = string.IsNullOrWhiteSpace(data) ? null : JsonNode.Parse(data)?.AsObject();
            if ((string?)action?["action"] == ToggleLabelAction && (string?)action["labelId"] is { } labelId)
            {
                if (!_selectedLabelIds.Remove(labelId))
                    _selectedLabelIds.Add(labelId);

                // Re-rendering keeps what was typed: the current inputs are written back as the bound values.
                DataJson = BuildData();
                return CommandResult.KeepOpen();
            }

            return Save();
        }

        private CommandResult Save()
        {
            if (string.IsNullOrWhiteSpace(_title) || !TryReadDue(_dueDate, _dueTime, out var due))
                return CommandResult.KeepOpen();

            // Send only changed fields (null = untouched); the form's copy of the card may be stale.
            // Line endings are normalized for the comparison only: the multiline input may return "\r\n".
            var titleToSend = _title != _card.Name ? _title : null;
            // Description is intentionally allowed to be empty - this clears the
            // description. The empty string is a valid, intentional value.
            var descToSend = NormalizeNewlines(_desc) != NormalizeNewlines(_card.Desc) ? _desc : null;
            DueChange? dueToSend = due?.LocalDateTime != _initialDueLocal ? new DueChange(due) : null;

            List<string>? labelsToSend = _initialLabelIds is not null && !_initialLabelIds.SetEquals(_selectedLabelIds)
                ? [.. _selectedLabelIds]
                : null;

            if (titleToSend is null && descToSend is null && labelsToSend is null && dueToSend is null)
                return CommandResult.GoBack();

            _ = Task.Run(async () =>
            {
                try
                {
                    await _cardsService.UpdateCardAsync(_card.Id, titleToSend, descToSend, labelsToSend, dueToSend, CancellationToken.None).ConfigureAwait(false);
                    _onCompleted?.Invoke();
                }
                catch (Exception ex)
                {
                    var toast = new ToastStatusMessage($"Failed to edit card: {ex.Message}");
                    toast.Show();
                }
            });

            return CommandResult.GoBack();
        }

        private static JsonObject Note(string text) => new()
        {
            ["type"] = "TextBlock",
            ["text"] = text,
            ["wrap"] = true,
            ["isSubtle"] = true,
        };

        private static string NormalizeNewlines(string? text) =>
            (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
    }
}
