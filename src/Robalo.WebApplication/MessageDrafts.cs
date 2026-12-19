namespace Robalo.WebApplication;

public sealed class MessageDrafts
{
    private readonly Dictionary<string, string> drafts = new();

    public string Get(string chatId) => drafts.GetValueOrDefault(chatId, string.Empty);

    public void Set(string chatId, string text)
    {
        if (text.Length == 0)
        {
            drafts.Remove(chatId);
        }
        else
        {
            drafts[chatId] = text;
        }
    }

    public void Remove(string chatId) => drafts.Remove(chatId);
}
