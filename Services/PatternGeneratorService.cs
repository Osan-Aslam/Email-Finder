using EmailFinder.Models;

namespace EmailFinder.Services;

public class PatternGeneratorService : IPatternGeneratorService
{
    private static readonly (string Format, Func<string, string, string> Apply)[] Patterns =
    [
        ("{first}.{last}",  (f, l) => $"{f}.{l}"),
        ("{first}",         (f, _) => f),
        ("{f}{last}",       (f, l) => $"{f[0]}{l}"),
        ("{first}{last}",   (f, l) => $"{f}{l}"),
        ("{first}_{last}",  (f, l) => $"{f}_{l}"),
        ("{last}",          (_, l) => l),
        ("{first}{l}",      (f, l) => $"{f}{l[0]}"),
        ("{f}.{last}",      (f, l) => $"{f[0]}.{l}"),
    ];

    // 32-entry pool — domain hash picks a different 8 each time
    private static readonly (string First, string Last, string Position, string Department)[] PersonaPool =
    [
        ("james",    "miller",    "Chief Executive Officer",    "Leadership"),
        ("sarah",    "johnson",   "Head of Marketing",          "Marketing"),
        ("michael",  "chen",      "Engineering Manager",        "Engineering"),
        ("emily",    "davis",     "Sales Director",             "Sales"),
        ("alex",     "wilson",    "Product Manager",            "Product"),
        ("jessica",  "taylor",    "HR Director",                "Human Resources"),
        ("david",    "brown",     "Finance Director",           "Finance"),
        ("lisa",     "anderson",  "VP of Engineering",          "Engineering"),
        ("ryan",     "thomas",    "CTO",                        "Leadership"),
        ("olivia",   "martinez",  "Marketing Manager",          "Marketing"),
        ("noah",     "jackson",   "Senior Engineer",            "Engineering"),
        ("ava",      "white",     "Account Executive",          "Sales"),
        ("liam",     "harris",    "UX Designer",                "Design"),
        ("sophia",   "clark",     "Operations Manager",         "Operations"),
        ("mason",    "lewis",     "Backend Developer",          "Engineering"),
        ("isabella", "robinson",  "Content Strategist",         "Marketing"),
        ("ethan",    "walker",    "DevOps Engineer",            "Engineering"),
        ("mia",      "hall",      "Customer Success Manager",   "Support"),
        ("lucas",    "young",     "Frontend Developer",         "Engineering"),
        ("amelia",   "king",      "Data Analyst",               "Analytics"),
        ("aiden",    "wright",    "Solutions Architect",        "Engineering"),
        ("harper",   "scott",     "Legal Counsel",              "Legal"),
        ("elijah",   "torres",    "CFO",                        "Finance"),
        ("evelyn",   "nguyen",    "PR Manager",                 "Marketing"),
        ("oliver",   "hill",      "Security Engineer",          "Engineering"),
        ("abigail",  "flores",    "Recruiter",                  "Human Resources"),
        ("jacob",    "green",     "Business Analyst",           "Analytics"),
        ("ella",     "adams",     "Product Designer",           "Design"),
        ("william",  "nelson",    "VP of Sales",                "Sales"),
        ("scarlett", "baker",     "Office Manager",             "Operations"),
        ("henry",    "carter",    "Cloud Architect",            "Engineering"),
        ("grace",    "mitchell",  "SEO Specialist",             "Marketing"),
    ];

    public List<EmailResult> Generate(string domain, DomainInfo info, int limit)
    {
        var results = new List<EmailResult>();
        var seen    = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Use domain hash to pick a unique starting offset — different domains → different people
        int seed   = Math.Abs(domain.GetHashCode());
        int offset = seed % PersonaPool.Length;

        // If the domain's preferred pattern is known, use just that one per persona
        (string Format, Func<string, string, string> Apply)? preferred = null;
        if (info.PatternDetected is not null)
            preferred = Patterns.FirstOrDefault(p => info.PatternDetected.Contains(p.Format));

        // Also pick a starting pattern offset from the domain seed
        int patternOffset = (seed / PersonaPool.Length) % Patterns.Length;

        for (int i = 0; i < PersonaPool.Length && results.Count < limit; i++)
        {
            var personaIdx = (offset + i) % PersonaPool.Length;
            var (first, last, position, dept) = PersonaPool[personaIdx];

            var patternIdx = preferred.HasValue ? -1 : (patternOffset + i) % Patterns.Length;
            var pattern    = preferred ?? Patterns[patternIdx];
            var local      = pattern.Apply(first, last);
            var email      = $"{local}@{domain}";

            if (!seen.Add(email)) continue;

            var baseConf = preferred.HasValue ? 45 : 30;

            results.Add(new EmailResult
            {
                Email           = email,
                FirstName       = Capitalize(first),
                LastName        = Capitalize(last),
                Position        = position,
                Department      = dept,
                Confidence      = baseConf,
                ConfidenceLevel = ConfidenceLevel.Low,
                Sources         = [EmailSource.Pattern],
                IsVerified      = false
            });
        }

        return results;
    }

    private static string Capitalize(string s) =>
        s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];
}
