namespace Robalo.WebApplication;

internal sealed class ChatMessageCache
{
    private const int ChatLimit = 10;
    private const long SizeLimit = 16 * 1024 * 1024;
    private readonly List<History> recent = [];

    internal sealed class History(string id)
    {
        private readonly Dictionary<string, MessageResponse> messages = new();

        public string Id => id;
        public IEnumerable<MessageResponse> Messages => messages.Values;
        public Uri? PreviousHref { get; set; }
        public required MessageResponse Checkpoint { get; set; }
        public long EstimatedBytes { get; private set; }

        public void Add(MessageResponse message)
        {
            if (messages.TryAdd(message.MessageId, message))
            {
                // Approximate UTF-16 content plus metadata, links and dictionary overhead.
                EstimatedBytes += 2L * message.Content.Length + 512;
            }
        }
    }

    public History? Open(string id)
    {
        var index = recent.FindIndex(chat => chat.Id == id);
        if (index < 0)
        {
            return null;
        }

        var history = recent[index];
        recent.RemoveAt(index);
        recent.Insert(0, history);
        return history;
    }

    public void Remove(string id) => recent.RemoveAll(chat => chat.Id == id);

    public void SaveInitialPage(string id, MessagePageResult page)
    {
        if (page.Messages.Length == 0)
        {
            return;
        }

        Remove(id);
        var history = new History(id) { Checkpoint = page.Messages[^1] };
        recent.Insert(0, history);
        AddPage(history, page);
    }

    public void SaveOlderPage(string id, MessagePageResult page)
    {
        if (recent.Find(chat => chat.Id == id) is { } history)
        {
            AddPage(history, page);
        }
    }

    private void AddPage(History history, MessagePageResult page)
    {
        history.PreviousHref = page.PreviousHref;
        foreach (var message in page.Messages)
        {
            history.Add(message);
        }

        Trim(history);
    }

    public void Append(string id, MessageResponse message, bool fromThreadStream = false)
    {
        var history = recent.Find(chat => chat.Id == id);
        if (history is null)
        {
            return;
        }

        history.Add(message);
        // Only the ordered per-chat stream confirms that no intervening messages were missed.
        if (fromThreadStream && message.MessageNumber > history.Checkpoint.MessageNumber)
        {
            history.Checkpoint = message;
        }

        Trim(history);
    }

    private void Trim(History updated)
    {
        // Evict whole histories so the older-page link always matches the retained messages.
        if (updated.EstimatedBytes > SizeLimit)
        {
            recent.Remove(updated);
        }

        while (recent.Count > ChatLimit || recent.Sum(chat => chat.EstimatedBytes) > SizeLimit)
        {
            recent.RemoveAt(recent.Count - 1);
        }
    }
}
