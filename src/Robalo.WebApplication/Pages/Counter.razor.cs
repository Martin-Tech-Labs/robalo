using Microsoft.AspNetCore.Components;

namespace Robalo.WebApplication.Pages;

public partial class Counter
{
    [Parameter]
    public int IncrementAmount { get; set; } = 1;
    private void DecrementCount()
    {
        currentCount-=IncrementAmount;
    }
}