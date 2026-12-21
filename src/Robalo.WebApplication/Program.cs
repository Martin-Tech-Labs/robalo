using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Robalo.WebApplication;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var controllerUrl = builder.Configuration["ControllerUrl"];
if (string.IsNullOrWhiteSpace(controllerUrl))
{
    controllerUrl = "../";
}

Uri? controllerUri;
if (!Uri.TryCreate(controllerUrl, UriKind.Absolute, out controllerUri))
{
    if (!Uri.TryCreate(builder.HostEnvironment.BaseAddress, UriKind.Absolute, out var appBaseUri) ||
        !Uri.TryCreate(appBaseUri, controllerUrl, out controllerUri))
    {
        throw new InvalidOperationException("ControllerUrl must be an absolute or relative HTTP or HTTPS URL.");
    }
}

if (controllerUri.Scheme != Uri.UriSchemeHttp && controllerUri.Scheme != Uri.UriSchemeHttps)
{
    throw new InvalidOperationException("ControllerUrl must use the HTTP or HTTPS scheme.");
}

builder.Services.AddScoped(_ => new HttpClient());
builder.Services.AddSingleton(new ControllerOptions(controllerUri));
builder.Services.AddSingleton<RelativeTimeService>();
builder.Services.AddScoped<ControllerClient>();
builder.Services.AddScoped<MessageDrafts>();

await using var host = builder.Build();
host.Services.GetRequiredService<ControllerClient>().StartMessageSubscription();
await host.RunAsync();
