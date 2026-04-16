namespace EmailFinder.Models;

public class VerifyResponse
{
    public string Email { get; set; } = "";
    public bool IsValid { get; set; }
    public bool MxFound { get; set; }
    public bool IsDisposable { get; set; }
    public string? Reason { get; set; }
}
