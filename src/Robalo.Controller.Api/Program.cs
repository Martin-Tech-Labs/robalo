using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation;
using Hangfire;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Extensions.Options;
using OpenAI.Assistants;
using OpenTelemetry.Metrics;
using Robalo.Common.Coordination.Extensions;
using Robalo.Common.Health;
using Robalo.Common.Models;
using Robalo.Common.Services;
using Robalo.Common.Streaming;
using Robalo.Controller.Api;
using Robalo.Controller.Api.Cli;
using Robalo.Controller.Api.Filters;
using Robalo.Controller.Api.Requests;
using Robalo.Controller.Api.Validation;
using Robalo.Controller.Api.Validation.Requests;
using Robalo.Domain.Clients;
using Robalo.Domain.Clients.Extensions;
using Robalo.Domain.Configuration;
using Robalo.Domain.Models;
using Robalo.Domain.Models.MessageBus;
using Robalo.Domain.Models.Streaming;
using Robalo.Domain.Repositories;
using Robalo.Domain.Repositories.Sqlite;
using Robalo.Domain.Services;
using Robalo.Domain.Streaming;
using Robalo.Domain.Synchronization;
using SharpGrip.FluentValidation.AutoValidation.Mvc.Extensions;
using Spectre.Console;

if (args.Length > 0 && args[0] is not "-f" and not "--file")
{
    return await CliApp.Run(args);
}

if (args.Length == 1 || args.Length > 2)
{
    Console.WriteLine("To start the controller use command controller [-f|--file <filePath>]");
    return -1;
}

var startTimeUtc = Process.GetCurrentProcess().StartTime.ToUniversalTime();

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

builder.Configuration.Sources.Clear();

var logConfiguration = new ConfigurationBuilder()
      .SetBasePath(AppContext.BaseDirectory)
      .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
      .AddEnvironmentVariables("ROBALO_")
      .Build();

Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(logConfiguration)
    .Enrich.WithProperty("Version", Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.ToString() ?? string.Empty)
    .CreateLogger();



builder.Configuration.AddRobaloConfiguration(
    services: builder.Services,
    filePathOrNone: args.Length > 1 ? args[1] : None.Default);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.AddSerilog(Log.Logger);
builder.Services.AddHealthChecks()
    .AddCheck<TestHealthCheck>("Test One")
    .AddCheck<AnotherHealthCheck>("Test Another");

builder.Services.AddOpenTelemetry()
    .WithMetrics(builder =>
    {
        builder.AddPrometheusExporter();
        builder.AddOtlpExporter();

        builder.AddMeter("Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel");
        builder.AddView("http.server.request.duration",
           new ExplicitBucketHistogramConfiguration
           {
               Boundaries = [ 0, 0.005, 0.01, 0.025, 0.05,
                       0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10 ]
           });
    });

builder.Services.AddOptions();
builder.Services.AddTransient<IDateTimeOffsetProvider, DateTimeOffsetProvider>();
builder.Services.AddTransient<IThreadRepository, SqliteThreadRepository>();
builder.Services.AddTransient<IConfigurationRepository, SqliteConfigurationRepository>();

builder.Services.AddTransient<ILlmClient, LlmClient>();
builder.Services.AddSmartChatClient(builder.Configuration);
builder.Services.AddSingleton<IAnswerThreadService, AnswerThreadService>();
builder.Services.AddSingleton<IAnswerThreadHandler, AnswerThreadHandler>();
builder.Services.AddTransient<AnswerThreadJob>();

builder.Services.AddSingleton<IStreamingService<ThreadIdentifier, Message, int>, StreamingService<ThreadIdentifier, Message, int>>();
builder.Services.AddSingleton<IStreamThreadHandler, StreamThreadHandler>();
builder.Services.AddTransient<StreamThreadJob>();
builder.Services.AddTransient<IStreamingProvider<ThreadIdentifier, Message, int>, ThreadStreamingProvider>();
builder.Services.AddSingleton<IThreadSynchronizer,ThreadSynchronizer>();
builder.Services.AddTransient<ICompactionService,CompactionService>();
builder.Services.AddTransient<ITokenCounter, TokenCounter>();
builder.Services.AddSingleton<IStreamingBus<OperationalEvent>, StreamingBus<OperationalEvent>>();

builder.Services.AddMessageBus(
configure: messageBus => messageBus
            .On<ThreadUpdated, IAnswerThreadHandler>((m, s) => s.Handle(m), out _)
            .On<ThreadUpdated, IStreamThreadHandler>((m, s) => s.Handle(m), out _));

builder.Services.AddHangfire(configuration => configuration.UseInMemoryStorage());
builder.Services.AddHangfireServer(options => options.WorkerCount = 10);

builder.Services.AddFluentValidationAutoValidation(configuration =>
{
    configuration.DisableBuiltInModelValidation = true;
    configuration.OverrideDefaultResultFactoryWith<ResultFactory>();
});

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Extensions.Remove("traceId");
        context.ProblemDetails.Extensions["request_id"] =
            context.HttpContext.TraceIdentifier;
    };
});

builder.Services
    .AddControllers(options =>
    {
        options.Filters.Add<InvalidBindingFilter>(int.MinValue);

        var formatter = options.OutputFormatters.OfType<SystemTextJsonOutputFormatter>().Single();
        formatter.SupportedMediaTypes.Insert(0, "application/hal+json");
    })
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        options.JsonSerializerOptions.WriteIndented = true;
    });

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
});

builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.SuppressModelStateInvalidFilter = true;
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IValidator<MessageApiRequest>, MessageApiRequestValidator>();

var app = builder.Build();
app.UseSerilogRequestLogging();
app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseHangfireDashboard();

var pathBase = Environment.GetEnvironmentVariable("ASPNETCORE_PATHBASE");
if (!string.IsNullOrWhiteSpace(pathBase))
{
    app.UsePathBase(pathBase);
}

// Match routes after UsePathBase so the static asset fallback for build manifests cannot reject API POST requests first.
app.UseRouting();
app.UseStaticFiles();
app.MapStaticAssets();
app.MapControllers();

app.MapPrometheusScrapingEndpoint("/_system/metrics");


// _System endpoints - Ping, Health, Metrics, etc.
app.MapGet("/_system/ping", () => Results.Text("pong"));
app.MapHealthChecks("/_system/health", new()
{
    ResponseWriter = static (context, report) =>
        context.Response.WriteAsJsonAsync(
            report.Entries.ToDictionary(e => e.Key, e => e.Value.Description),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                WriteIndented = true
            }, context.RequestAborted)
});

app.MapGet("/_system/env", (IHostEnvironment hostEnvironment) =>
{
    var environmentInfo = new EnvironmentInfo(
        ApplicationName: hostEnvironment?.ApplicationName,
        Version: Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        OS: $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})",
        Machine: Environment.MachineName,
        Environment: hostEnvironment?.EnvironmentName,
        Runtime: RuntimeInformation.FrameworkDescription,
        RunningInContainer: Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER")?.Equals("true", StringComparison.OrdinalIgnoreCase) ?? false,
        UptimeSeconds: (long)(DateTime.UtcNow - startTimeUtc).TotalSeconds);

    return Results.Json(environmentInfo, new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    });
});
try
{
    Log.Information("Starting Robalo.Controller.Api");
    app.Run();
    return 0;
}
catch (Exception ex)
{
    Log.Fatal(ex, "Host terminated unexpectedly");
    throw;
}
finally
{
    Log.Information("Shutting down Robalo.Controller.Api");
    Log.CloseAndFlush();
}