using EmailFinder.Models;
using EmailFinder.Services;

var builder = WebApplication.CreateBuilder(args);

// ── Services ──────────────────────────────────────────────────────────────────
builder.Services.AddRazorPages();

// Email finder pipeline (registered as singletons so state is shared per process)
builder.Services.AddHttpClient<IHunterApiService, HunterApiService>();

// Named HttpClient for the web scraper with a browser-like User-Agent
builder.Services.AddHttpClient("scraper", client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd(
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/124.0 Safari/537.36");
    client.Timeout = TimeSpan.FromSeconds(10); // outer safety net
});

builder.Services.AddSingleton<IPatternGeneratorService, PatternGeneratorService>();
builder.Services.AddSingleton<IDnsLookupService, DnsLookupService>();
builder.Services.AddSingleton<SiteIntelligenceService>();
builder.Services.AddSingleton<IWebScraperService>(sp => sp.GetRequiredService<SiteIntelligenceService>());
builder.Services.AddSingleton<IPersonDiscoveryService>(sp => sp.GetRequiredService<SiteIntelligenceService>());
builder.Services.AddSingleton<IEmailFinderService, EmailFinderService>();
builder.Services.AddSingleton<IHistoryService, HistoryService>();

var app = builder.Build();

// ── Middleware ────────────────────────────────────────────────────────────────
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.MapRazorPages();

// ── Minimal API endpoints (called via JavaScript fetch) ───────────────────────

app.MapPost("/api/search", async (SearchRequest req, IEmailFinderService finder) =>
{
    if (string.IsNullOrWhiteSpace(req.Query))
        return Results.BadRequest(new { error = "Query is required." });

    var result = await finder.FindEmailsAsync(req);
    return Results.Ok(result);
});

app.MapPost("/api/verify", async (VerifyRequest req, IDnsLookupService dns) =>
{
    if (string.IsNullOrWhiteSpace(req.Email) || !req.Email.Contains('@'))
        return Results.BadRequest(new { error = "Invalid email address." });

    var domain = req.Email.Split('@')[1];
    var mxValid = await dns.HasMxRecordsAsync(domain);
    var disposable = EmailFinder.Utilities.EmailValidator.IsDisposable(domain);

    return Results.Ok(new VerifyResponse
    {
        Email = req.Email,
        IsValid = mxValid && !disposable,
        MxFound = mxValid,
        IsDisposable = disposable,
        Reason = disposable ? "Disposable email domain"
                : !mxValid  ? "No MX records found"
                :              "Valid"
    });
});

app.MapGet("/api/history", (IHistoryService history,
    int page = 1, int limit = 20) =>
{
    var result = history.GetAll(page, limit);
    return Results.Ok(result);
});

app.MapDelete("/api/history/{searchId}", (string searchId, IHistoryService history) =>
{
    var deleted = history.Delete(searchId);
    return deleted ? Results.Ok(new { success = true })
                   : Results.NotFound(new { error = "Entry not found." });
});

app.MapDelete("/api/history", (IHistoryService history) =>
{
    history.Clear();
    return Results.Ok(new { success = true });
});

app.Run();

// ── Record types used by minimal API endpoints ────────────────────────────────
public record SearchRequest(string Query, int Limit = 25, string? Department = null);
public record VerifyRequest(string Email);
