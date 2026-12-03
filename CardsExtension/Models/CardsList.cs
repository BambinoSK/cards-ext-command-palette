using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace CardsExtension.Models;

/// <summary>
/// Lightweight snapshot of a list (column on a board).
/// Fields sourced from GET /1/boards/{boardId}/lists
/// Verified: id, name, idBoard, closed are always returned.
/// </summary>
internal sealed class CardsList
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("idBoard")]
    public string IdBoard { get; init; } = string.Empty;

    /// <summary>True when this list is archived.</summary>
    [JsonPropertyName("closed")]
    public bool Closed { get; init; }

    /// <summary>Position of the list on its board, left to right. Present on GET /1/boards/{id}/lists.</summary>
    [JsonPropertyName("pos")]
    public double Pos { get; set; }

    /// <summary>The list's open cards, ids only; present when GetListsAsync is asked for them.</summary>
    [JsonPropertyName("cards")]
    public List<CardsCard>? Cards { get; init; }
}
