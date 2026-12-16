using System.Text.Json;
using Microsoft.AspNetCore.Components;

namespace Robalo.WebApplication.Components;

public partial class ChatWindow(ControllerClient controller) : IDisposable
{
    private const int MessageLimit = 25;
    private readonly CancellationTokenSource lifetime = new();
    private MessageResponse[]? messages;
    private string? loadError;

    [Parameter, EditorRequired]
    public required ThreadListItem Thread { get; set; }

    protected override Task OnInitializedAsync() => LoadMessagesAsync();

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }

    private async Task LoadMessagesAsync()
    {
        loadError = null;
        var cancellationToken = lifetime.Token;
        try
        {
            messages = await controller.GetLatestMessagesAsync(Thread.MessagesHref, MessageLimit, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            loadError = ControllerClient.FormatError(exception);
        }
    }

    private static (string Label, string Style) GetMessagePresentation(string eventType) => eventType switch
    {
        "UserMessageAdded" or "UserMessageCopied" => ("User", "chat-message-user"),
        "AssistantMessageAdded" or "AssistantMessageCopied" => ("Assistant", "chat-message-assistant"),
        "SummaryMessageAdded" or "SummaryMessageCopied" => ("Summary", "chat-message-summary"),
        _ => ("Message", "chat-message-assistant")
    };
}
