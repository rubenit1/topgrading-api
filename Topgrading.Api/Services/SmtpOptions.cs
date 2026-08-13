namespace Topgrading.Api.Services;

public class SmtpOptions
{
    public string Host { get; set; } = "smtp.gmail.com";
    public int Port { get; set; } = 587;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string From { get; set; } = "reclutamiento@assertiveselectiongt.com";
    public string FromName { get; set; } = "Assertive Selection";
    public bool EnableSsl { get; set; } = true;
    public string AppUrl { get; set; } = "http://localhost:3000";

    /// <summary>
    /// Gets the sanitized password with spaces removed (e.g. Google Workspace App Passwords).
    /// </summary>
    public string CleanPassword => Password.Replace(" ", "").Trim();

    /// <summary>
    /// Returns true if SMTP credentials are set via environment or configuration.
    /// </summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(CleanPassword);
}
