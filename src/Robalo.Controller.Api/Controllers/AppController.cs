using System.Net.Mime;
using Microsoft.AspNetCore.Mvc;

namespace Robalo.Controller.Api.Controllers;

[ApiController]
[Route("app")]
public sealed class AppController(IWebHostEnvironment environment) : ControllerBase
{
    [HttpGet]
    public IActionResult GetApp()
    {
        var path = Request.Path.ToUriComponent();
        if (!path.EndsWith('/'))
        {
            return LocalRedirect($"{Request.PathBase}{path}/{Request.QueryString}");
        }
        var index = environment.WebRootFileProvider.GetFileInfo("app/index.html");
        return index.Exists ? File(index.CreateReadStream(), MediaTypeNames.Text.Html) : NotFound();
    }
}
