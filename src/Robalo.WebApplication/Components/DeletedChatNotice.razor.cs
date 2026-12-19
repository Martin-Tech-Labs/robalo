using Microsoft.AspNetCore.Components;

namespace Robalo.WebApplication.Components;

public partial class DeletedChatNotice : IDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private int secondsLeft = 10;

    [Parameter, EditorRequired]
    public required string Title { get; set; }

    [Parameter, EditorRequired]
    public EventCallback Dismissed { get; set; }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        var start = Environment.TickCount64;
        var token = lifetime.Token;
        try
        {
            for (var elapsed = 1; elapsed <= 10; elapsed++)
            {
                var delay = elapsed * 1000 - (Environment.TickCount64 - start);
                if (delay > 0)
                {
                    await Task.Delay((int)delay, token);
                }

                secondsLeft = 10 - elapsed;
                if (secondsLeft > 0)
                {
                    StateHasChanged();
                }
            }

            await Dismissed.InvokeAsync();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
