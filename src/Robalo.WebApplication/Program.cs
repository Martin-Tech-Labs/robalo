using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Robalo.WebApplication;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var controllerUrl = builder.Configuration["ControllerUrl"];
if (!Uri.TryCreate(controllerUrl, UriKind.Absolute, out var controllerUri) ||
    (controllerUri.Scheme != Uri.UriSchemeHttp && controllerUri.Scheme != Uri.UriSchemeHttps))
{
    throw new InvalidOperationException("ControllerUrl must be an absolute HTTP or HTTPS URL.");
}

builder.Services.AddScoped(_ => new HttpClient
{
    BaseAddress = new Uri(controllerUri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/")
});
builder.Services.AddScoped<ControllerClient>();

await builder.Build().RunAsync();
