using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Robalo.WebApplication.Components;

public partial class CopyMessageButton(IJSRuntime jsRuntime)
{
    [Parameter, EditorRequired]
    public required string Content { get; set; }

    private bool copied;
    private bool showOriginal;

    private async Task CopyAsync()
    {
        if (copied)
        {
            return;
        }

        try
        {
            await jsRuntime.InvokeVoidAsync("navigator.clipboard.writeText", Content);
        }
        catch (JSException)
        {
            showOriginal = true;
            return;
        }

        showOriginal = false;
        copied = true;
        StateHasChanged();
        await Task.Delay(1800);
        copied = false;
    }
}
