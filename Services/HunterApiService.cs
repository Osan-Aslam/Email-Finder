using System.Text.Json;
using System.Text.Json.Serialization;
using EmailFinder.Models;

namespace EmailFinder.Services;

public class HunterApiService(HttpClient http, IConfiguration config) : IHunterApiService
{
    private readonly string? _apiKey = config["EmailFinder:HunterApiKey"];

    public async Task<HunterResult> SearchAsync(string domain, int limit, string? department)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
            return new HunterResult();

        var url = $"https://api.hunter.io/v2/domain-search" +
                  $"?domain={Uri.EscapeDataString(domain)}" +
                  $"&limit={limit}" +
                  $"&api_key={_apiKey}";

        if (!string.IsNullOrWhiteSpace(department))
            url += $"&department={Uri.EscapeDataString(department)}";

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var response = await http.GetAsync(url, cts.Token);

            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                Console.WriteLine("[Hunter] Rate limit reached.");
                return new HunterResult();
            }

            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"[Hunter] API returned {response.StatusCode}.");
                return new HunterResult();
            }

            var json = await response.Content.ReadAsStringAsync(cts.Token);
            var doc = JsonSerializer.Deserialize<HunterApiResponse>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (doc?.Data is null) return new HunterResult();

            var emails = doc.Data.Emails.Select(he => new EmailResult
            {
                Email       = he.Value,
                FirstName   = he.FirstName,
                LastName    = he.LastName,
                Position    = he.Position,
                Department  = he.Department,
                Confidence  = he.Confidence,
                ConfidenceLevel = he.Confidence >= 80 ? ConfidenceLevel.High
                               : he.Confidence >= 50 ? ConfidenceLevel.Medium
                               :                       ConfidenceLevel.Low,
                Sources     = [EmailSource.HunterApi],
                LinkedInUrl = he.Linkedin,
                IsVerified  = he.Confidence >= 80
            }).ToList();

            return new HunterResult
            {
                Emails       = emails,
                Pattern      = doc.Data.Pattern,
                Organization = doc.Data.Organization
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Hunter] Exception: {ex.Message}");
            return new HunterResult();
        }
    }

    // ── JSON shape ────────────────────────────────────────────────────────────
    private class HunterApiResponse
    {
        public HunterData? Data { get; set; }
    }

    private class HunterData
    {
        public string Domain { get; set; } = "";
        public string? Pattern { get; set; }
        public string? Organization { get; set; }
        public List<HunterEmail> Emails { get; set; } = [];
    }

    private class HunterEmail
    {
        public string Value { get; set; } = "";
        public int Confidence { get; set; }
        [JsonPropertyName("first_name")] public string? FirstName { get; set; }
        [JsonPropertyName("last_name")]  public string? LastName  { get; set; }
        public string? Position   { get; set; }
        public string? Department { get; set; }
        public string? Linkedin   { get; set; }
    }
}
