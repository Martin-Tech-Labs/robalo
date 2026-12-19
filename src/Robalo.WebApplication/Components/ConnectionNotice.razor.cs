using Microsoft.AspNetCore.Components;

namespace Robalo.WebApplication.Components;

public partial class ConnectionNotice
{
    [Parameter, EditorRequired]
    public required RenderFragment ChildContent { get; set; }
}
