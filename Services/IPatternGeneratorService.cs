using EmailFinder.Models;

namespace EmailFinder.Services;

public interface IPatternGeneratorService
{
    List<EmailResult> Generate(string domain, DomainInfo info, int limit);
}
