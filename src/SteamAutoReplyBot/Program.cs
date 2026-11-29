using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using SteamAutoReplyBot;

try
{
    const int defaultPort = 3242;
    string? Option(string name)
    {
        int index = Array.IndexOf(args, name);
        if (index == -1) return null;
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--"))
            throw new ArgumentException("Supply a value for " + name + ".");
        return args[index + 1];
    }

    var command = args.FirstOrDefault() ?? "serve";
    if (command is "--help" or "-h" or "help")
    {
        Console.WriteLine("""
            Steam auto reply bot by otter
            serve                  Run the local dashboard and Steam workers
            open                   Open the paired dashboard in your browser
            open --print-url       Print the private dashboard URL for an SSH tunnel
            Options: --data-dir DIR --port 3242
            """);
        return 0;
    }
    if (command is not ("serve" or "open" or "dashboard-key")) throw new ArgumentException("Use serve, open, or --help.");
    if (!int.TryParse(Option("--port") ?? defaultPort.ToString(), out var port) || port is < 1024 or > 65535)
        throw new ArgumentException("Port must be between 1024 and 65535.");
    var baseUrl = $"http://127.0.0.1:{port}";
    var root = Option("--data-dir") ?? DataStore.DefaultPath();
    if (command != "serve")
    {
        var key = new SecretVault(new DataStore(root)).Get("dashboard")?.RefreshToken
            ?? throw new ArgumentException("Start the worker with serve before opening its dashboard.");
        if (command == "dashboard-key") Console.WriteLine(key);
        else if (args.Contains("--print-url")) Console.WriteLine(baseUrl + "/#key=" + key);
        else Process.Start(new ProcessStartInfo(baseUrl + "/#key=" + key) { UseShellExecute = true });
        return 0;
    }

    var store = new DataStore(root);
    var lockOptions = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
    if (!OperatingSystem.IsWindows()) lockOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    using var instance = new FileStream(store.Resolve("instance.lock"), lockOptions);
    var vault = new SecretVault(store);
    var security = new DashboardSecurity(vault);
    var ai = AiReplyService.For(store);
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Configuration["AllowedHosts"] = "localhost;127.0.0.1";
    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        kestrel.Limits.MaxRequestBodySize = 64 * 1024;
        kestrel.Listen(IPAddress.Loopback, port);
    });
    builder.Services.ConfigureHttpJsonOptions(options =>
        options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
    builder.Services.AddSingleton(store);
    builder.Services.AddSingleton(vault);
    builder.Services.AddSingleton<EventLog>();
    builder.Services.AddSingleton<SteamEngine>();
    builder.Services.AddHostedService(provider => provider.GetRequiredService<SteamEngine>());
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddFixedWindowLimiter("signin", limiter =>
        {
            limiter.PermitLimit = 12;
            limiter.Window = TimeSpan.FromMinutes(1);
            limiter.QueueLimit = 0;
        });
        options.AddFixedWindowLimiter("preview", limiter =>
        {
            limiter.PermitLimit = 12;
            limiter.Window = TimeSpan.FromMinutes(1);
            limiter.QueueLimit = 0;
        });
    });

    var app = builder.Build();
    app.Use(async (context, next) =>
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
        try
        {
            if (request.Path.StartsWithSegments("/api"))
            {
                response.Headers.CacheControl = "no-store";
                var origin = request.Headers.Origin.ToString();
                if ((origin.Length > 0 && origin != $"http://{request.Host}")
                    || (request.Method is not ("GET" or "HEAD") && request.Headers["X-Steam-Reply-Request"] != "1"))
                {
                    response.StatusCode = 403;
                    return;
                }
                var authorization = request.Headers.Authorization.ToString();
                var authenticated = (authorization.StartsWith("Bearer ", StringComparison.Ordinal) && security.Matches(authorization[7..]))
                    || security.ValidateCookie(request.Cookies["steam-reply-session"], DateTimeOffset.UtcNow);
                if (!(HttpMethods.IsPost(request.Method) && request.Path == "/api/session") && !authenticated)
                {
                    response.StatusCode = 401;
                    return;
                }
            }
            await next();
        }
        catch (OperationCanceledException) when (request.HttpContext.RequestAborted.IsCancellationRequested) { }
        catch (Exception error) when (!response.HasStarted)
        {
            response.StatusCode = error switch
            {
                KeyNotFoundException => 404,
                ArgumentException or JsonException or BadHttpRequestException => 400,
                _ => 500
            };
            var message = error is ArgumentException or KeyNotFoundException
                ? error.Message : "The local request could not be completed.";
            await response.WriteAsJsonAsync(new { error = message });
        }
    });
    app.UseRateLimiter();
    app.UseDefaultFiles();
    app.UseStaticFiles();

    app.MapPost("/api/session", (PairRequest request, HttpContext context) =>
    {
        if (!security.Matches(request.Key)) return Results.Unauthorized();
        context.Response.Cookies.Append("steam-reply-session", security.CreateCookie(DateTimeOffset.UtcNow), new CookieOptions
        {
            HttpOnly = true, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromDays(30), IsEssential = true, Path = "/"
        });
        return Results.NoContent();
    }).RequireRateLimiting("signin");
    app.MapGet("/api/state", (SteamEngine engine) => Results.Ok(new { accounts = engine.Snapshot() }));
    app.MapGet("/api/timezones", () => TimeZoneInfo.GetSystemTimeZones().Select(zone => new { zone.Id, label = zone.DisplayName }));
    app.MapPost("/api/accounts", (CreateAccountRequest request) => Results.Ok(store.Add(request.Label)));
    app.MapGet("/api/accounts/{id}/settings", (string id) => Results.Ok(FindProfile(id).Replies));
    app.MapPut("/api/accounts/{id}/settings", (string id, ReplySettings settings, SteamEngine engine) =>
        Results.Ok(engine.SetReplies(id, settings).Replies));
    app.MapGet("/api/accounts/{id}/groups", async (string id, bool? statusOnly, SteamEngine engine, CancellationToken token) =>
    {
        var session = engine.GroupSession(id);
        var groups = statusOnly == true ? null : await session.ReadManagedGroupsAsync(token);
        return Results.Ok(new { groups, job = session.GroupLeaveProgress });
    });
    app.MapPost("/api/accounts/{id}/groups", (string id, GroupLeaveRequest request, SteamEngine engine) =>
        Results.Accepted(value: engine.GroupSession(id).StartGroupLeave(request)));
    app.MapGet("/api/accounts/{id}/group-regulars", async (string id, SteamEngine engine, CancellationToken token) =>
        Results.Ok(await engine.GroupSession(id).ReadRegularsAsync(token)));
    app.MapPut("/api/accounts/{id}/group-regulars", (string id, RegularSettings request, SteamEngine engine) =>
    {
        engine.GroupSession(id).ConfigureRegulars(request);
        return Results.NoContent();
    });
    app.MapPost("/api/accounts/{id}/group-regulars", (string id, RegularAction request, SteamEngine engine) =>
    {
        engine.GroupSession(id).ActOnRegular(request);
        return Results.NoContent();
    });
    app.MapGet("/api/accounts/{id}/activity", (string id, EventLog events) =>
    {
        FindProfile(id);
        return Results.Ok(events.Entries(id));
    });
    app.MapPost("/api/accounts/{id}/login", async (string id, LoginRequest request, SteamEngine engine) =>
    {
        await engine.LoginAsync(id, request);
        return Results.Accepted();
    }).RequireRateLimiting("signin");
    app.MapPost("/api/accounts/{id}/guard", (string id, GuardRequest request, SteamEngine engine) =>
        !string.IsNullOrWhiteSpace(request.Code) && engine.SubmitGuard(id, request.Code)
            ? Results.NoContent() : Results.BadRequest(new { error = "No Steam Guard prompt is accepting a code." })).RequireRateLimiting("signin");
    app.MapPost("/api/accounts/{id}/pause", (string id, SteamEngine engine) => Results.Ok(new { engine.SetPaused(id, true).Paused }));
    app.MapPost("/api/accounts/{id}/resume", (string id, SteamEngine engine) => Results.Ok(new { engine.SetPaused(id, false).Paused }));
    app.MapPost("/api/accounts/{id}/forget", async (string id, SteamEngine engine) =>
    {
        await engine.ForgetAsync(id);
        return Results.NoContent();
    });
    app.MapDelete("/api/accounts/{id}", async (string id, SteamEngine engine) =>
    {
        await engine.ForgetAsync(id, remove: true);
        return Results.NoContent();
    });
    app.MapGet("/api/groq", () => Results.Ok(ai.Status()));
    app.MapPut("/api/groq/key", (GroqKeyRequest request) =>
    {
        if (string.IsNullOrWhiteSpace(request.Key)) throw new ArgumentException("Enter a Groq API key.");
        ai.SaveKey(request.Key.Trim());
        return Results.Ok(ai.Status());
    });
    app.MapDelete("/api/groq/key", () =>
    {
        ai.SaveKey("");
        return Results.Ok(ai.Status());
    });
    app.MapPut("/api/groq/qwen", (QwenKeyRequest request) =>
    {
        ai.SetQwen(request.Mode, request.Key);
        return Results.Ok(ai.Status());
    });
    app.MapPost("/api/groq/preview", async (AiPreviewRequest request, CancellationToken token) =>
    {
        var profile = FindProfile(request.AccountId);
        var message = request.Message?.Trim();
        if (string.IsNullOrEmpty(message) || message.Length > 1000)
            throw new ArgumentException("Enter a sample message of 1 to 1,000 characters.");
        var model = request.StartWith switch
        {
            null or "auto" => null,
            "gpt" => AiReplyService.Model,
            "qwen" => AiReplyService.QwenModel,
            _ => throw new ArgumentException("Choose Automatic, GPT, or Qwen.")
        };
        var reply = await ai.GenerateAsync(profile.Id, profile.Replies.AiReplies, "preview:" + (request.StartWith ?? "auto"),
            message, token, startWithModel: model, waitForCapacity: true);
        return Results.Ok(new { reply, details = ai.Status() });
    }).RequireRateLimiting("preview");
    app.MapPost("/api/shutdown", (IHostApplicationLifetime lifetime) =>
    {
        lifetime.StopApplication();
        return Results.NoContent();
    });

    AccountSettings FindProfile(string id) => store.Account(id) ?? throw new KeyNotFoundException("Steam profile not found.");

    Console.WriteLine($"Steam auto reply bot by otter is starting at {baseUrl}. Run the open command to pair the dashboard.");
    await app.RunAsync();
    return 0;
}
catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or JsonException)
{
    Console.Error.WriteLine(error is ArgumentException ? error.Message : "The app could not start. Check the data directory and dashboard port.");
    return 1;
}
