using Microsoft.AspNetCore.Components;

namespace Robalo.WebApplication.Components;

public partial class ThreadBadge
{
    private const uint ThreadColorCount = 8;

    [Parameter, EditorRequired]
    public required string ThreadId { get; set; }

    private char letter;
    private uint colorIndex;

    protected override void OnParametersSet()
    {
        uint hash = 0;
        foreach (var character in ThreadId)
        {
            hash = unchecked(hash * 31 + character);
        }

        // Use the higher bits for the letter so a palette change leaves it stable.
        letter = (char)('A' + (hash >> 8) % 26);
        colorIndex = hash % ThreadColorCount;
    }
}
