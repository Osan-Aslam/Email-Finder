using System.Text.Json;
using System.Text.RegularExpressions;

namespace EmailFinder.Services;

public class PersonDiscoveryService(IHttpClientFactory httpFactory) : IPersonDiscoveryService
{
    // Pages most likely to list team members
    private static readonly string[] TeamPaths =
    [
        "/team", "/about", "/about-us", "/people", "/leadership",
        "/our-team", "/company/team", "/staff", "/crew", "/founders",
        "/about/team", "/company/about", "/company"
    ];

    // Job title keywords — a heading near one of these is likely a person's name
    private static readonly string[] TitleKeywords =
    [
        "ceo", "cto", "coo", "cfo", "vp", "vice president",
        "director", "manager", "engineer", "designer", "developer",
        "founder", "co-founder", "head of", "lead", "architect",
        "analyst", "scientist", "consultant", "advisor", "president",
        "officer", "partner", "principal", "associate", "specialist"
    ];

    // Words that appear in headings but are NOT person names
    private static readonly HashSet<string> NonNameWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "about", "contact", "learn", "read", "view", "get", "sign",
        "log", "our", "the", "meet", "team", "people", "leadership",
        "company", "culture", "values", "mission", "vision", "story",
        "careers", "jobs", "press", "news", "blog", "product", "features",
        "pricing", "docs", "help", "support", "home", "more", "back",
        "next", "previous", "all", "see", "join", "start", "try"
    };

    // Regex: find JSON-LD script blocks
    private static readonly Regex JsonLdRegex = new(
        @"<script[^>]+type=[""']application/ld\+json[""'][^>]*>([\s\S]*?)</script>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Regex: schema.org microdata — Person block
    private static readonly Regex MicrodataPersonRegex = new(
        @"itemtype=[""'][^""']*schema\.org/Person[""'][^>]*>([\s\S]*?)(?=itemtype=|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ItemPropNameRegex = new(
        @"itemprop=[""']name[""'][^>]*>([^<]{2,60})<",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ItemPropTitleRegex = new(
        @"itemprop=[""']jobTitle[""'][^>]*>([^<]{2,80})<",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Regex: headings h2/h3/h4
    private static readonly Regex HeadingRegex = new(
        @"<h[234][^>]*>([^<]{3,60})</h[234]>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task<List<DiscoveredPerson>> DiscoverAsync(string domain)
    {
        var http = httpFactory.CreateClient("scraper");

        var tasks = TeamPaths.Select(path => FetchAndExtractAsync(http, domain, path));
        var results = await Task.WhenAll(tasks);

        // Deduplicate by normalised full name
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var people = new List<DiscoveredPerson>();

        foreach (var batch in results)
        {
            foreach (var person in batch)
            {
                if (seen.Add(person.FullName))
                    people.Add(person);
            }
        }

        return people;
    }

    // ── Per-page fetch + extract ──────────────────────────────────────────────

    private static async Task<List<DiscoveredPerson>> FetchAndExtractAsync(
        HttpClient http, string domain, string path)
    {
        string? html = null;

        foreach (var scheme in new[] { "https", "http" })
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var response = await http.GetAsync($"{scheme}://{domain}{path}", cts.Token);
                if (!response.IsSuccessStatusCode) continue;

                var ct = response.Content.Headers.ContentType?.MediaType ?? "";
                if (!ct.Contains("html", StringComparison.OrdinalIgnoreCase)) continue;

                html = await response.Content.ReadAsStringAsync(cts.Token);
                break;
            }
            catch { /* timeout / SSL / DNS — try next */ }
        }

        if (html is null) return [];

        // Try strategies in reliability order, merge all results
        var people = new List<DiscoveredPerson>();
        people.AddRange(ExtractFromJsonLd(html));
        people.AddRange(ExtractFromMicrodata(html));

        // Only use heuristics if structured data found nothing
        if (people.Count == 0)
            people.AddRange(ExtractFromHeadings(html));

        return people;
    }

    // ── Strategy 1: JSON-LD ───────────────────────────────────────────────────

    private static List<DiscoveredPerson> ExtractFromJsonLd(string html)
    {
        var results = new List<DiscoveredPerson>();

        foreach (Match m in JsonLdRegex.Matches(html))
        {
            try
            {
                using var doc = JsonDocument.Parse(m.Groups[1].Value.Trim());
                ExtractPersonsFromJsonElement(doc.RootElement, results);
            }
            catch { /* malformed JSON — skip */ }
        }

        return results;
    }

    private static void ExtractPersonsFromJsonElement(JsonElement el, List<DiscoveredPerson> results)
    {
        if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                ExtractPersonsFromJsonElement(item, results);
            return;
        }

        if (el.ValueKind != JsonValueKind.Object) return;

        // Check @graph array
        if (el.TryGetProperty("@graph", out var graph))
            ExtractPersonsFromJsonElement(graph, results);

        // Check @type
        var type = "";
        if (el.TryGetProperty("@type", out var typeProp))
            type = typeProp.ValueKind == JsonValueKind.String
                ? typeProp.GetString() ?? ""
                : typeProp.ValueKind == JsonValueKind.Array
                    ? string.Join(",", typeProp.EnumerateArray().Select(x => x.GetString()))
                    : "";

        if (type.Contains("Person", StringComparison.OrdinalIgnoreCase))
        {
            var name  = el.TryGetProperty("name",     out var n) ? n.GetString() : null;
            var title = el.TryGetProperty("jobTitle", out var t) ? t.GetString() : null;

            if (name is not null && IsLikelyPersonName(name))
                results.Add(new DiscoveredPerson(NormaliseName(name), title));
        }
    }

    // ── Strategy 2: Schema.org microdata ─────────────────────────────────────

    private static List<DiscoveredPerson> ExtractFromMicrodata(string html)
    {
        var results = new List<DiscoveredPerson>();

        foreach (Match block in MicrodataPersonRegex.Matches(html))
        {
            var content = block.Groups[1].Value;
            var nameMatch  = ItemPropNameRegex.Match(content);
            var titleMatch = ItemPropTitleRegex.Match(content);

            if (!nameMatch.Success) continue;

            var name  = StripHtml(nameMatch.Groups[1].Value).Trim();
            var title = titleMatch.Success ? StripHtml(titleMatch.Groups[1].Value).Trim() : null;

            if (IsLikelyPersonName(name))
                results.Add(new DiscoveredPerson(NormaliseName(name), title));
        }

        return results;
    }

    // ── Strategy 3: Heuristic headings ───────────────────────────────────────

    private static List<DiscoveredPerson> ExtractFromHeadings(string html)
    {
        var results = new List<DiscoveredPerson>();
        var lower   = html.ToLowerInvariant();

        foreach (Match m in HeadingRegex.Matches(html))
        {
            var text = StripHtml(m.Groups[1].Value).Trim();
            if (!IsLikelyPersonName(text)) continue;

            // Look for a title keyword within 300 chars after this heading
            var pos    = m.Index + m.Length;
            var window = lower.Length > pos + 300 ? lower[pos..(pos + 300)] : lower[pos..];

            var title = TitleKeywords.FirstOrDefault(kw => window.Contains(kw));
            if (title is null) continue; // no title nearby → not a person card

            // Try to extract the actual title text from the nearby HTML
            var titleText = ExtractNearbyTitleText(html, pos);

            results.Add(new DiscoveredPerson(NormaliseName(text), titleText ?? title));
        }

        return results;
    }

    private static string? ExtractNearbyTitleText(string html, int fromPos)
    {
        // Grab the next <p> or <span> text after the heading
        var snippet = html.Length > fromPos + 400 ? html[fromPos..(fromPos + 400)] : html[fromPos..];
        var m = Regex.Match(snippet, @"<(?:p|span|div)[^>]*>([^<]{5,80})</(?:p|span|div)>",
            RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var text = StripHtml(m.Groups[1].Value).Trim();
        // Return only if it looks like a job title (short, no sentence structure)
        return text.Length < 60 && !text.Contains('.') ? text : null;
    }

    // ── Validation helpers ────────────────────────────────────────────────────

    private static bool IsLikelyPersonName(string text)
    {
        var words = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2 || words.Length > 4) return false;

        foreach (var w in words)
        {
            if (w.Length < 2 || w.Length > 20) return false;
            if (!char.IsUpper(w[0])) return false;
            if (!w.All(c => char.IsLetter(c) || c == '-' || c == '\'')) return false;
        }

        // Reject if any word is a known non-name
        if (words.Any(w => NonNameWords.Contains(w))) return false;

        return true;
    }

    private static string NormaliseName(string name)
    {
        // Title-case each word
        return string.Join(" ", name.Trim()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpper(w[0]) + w[1..].ToLower()));
    }

    private static string StripHtml(string html) =>
        Regex.Replace(html, "<[^>]+>", "").Trim();
}
