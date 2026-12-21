using System.Globalization;
using Microsoft.AspNetCore.Components;

namespace Robalo.WebApplication.Components;

public partial class RelativeTimestamp : IDisposable
{
    private string displayText = string.Empty;
    private string isoValue = string.Empty;
    private string title = string.Empty;
    private IDisposable? subscription;
    private DateTimeOffset subscribedValue;
    private bool disposed;

    [Inject]
    private RelativeTimeService RelativeTime { get; set; } = default!;

    [Parameter]
    public DateTimeOffset Value { get; set; }

    [Parameter]
    public string? Class { get; set; }

    protected override void OnInitialized() => Apply(Value);

    protected override void OnParametersSet()
    {
        if (subscription is not null && Value != subscribedValue)
        {
            subscription.Dispose();
            subscription = null;
            Apply(Value);
        }
    }

    public void Dispose()
    {
        disposed = true;
        subscription?.Dispose();
    }

    private void Apply(DateTimeOffset value)
    {
        subscribedValue = value;
        displayText = TimestampFormatter.Format(value, DateTimeOffset.UtcNow);
        isoValue = value.ToString("O", CultureInfo.InvariantCulture);
        title = TimestampFormatter.FormatFull(value);
        subscription = RelativeTime.Subscribe(value, OnTimeChanged);
    }

    private void OnTimeChanged(string text)
    {
        if (disposed)
        {
            return;
        }

        _ = InvokeAsync(() =>
        {
            if (disposed)
            {
                return;
            }

            displayText = text;
            StateHasChanged();
        });
    }
}
