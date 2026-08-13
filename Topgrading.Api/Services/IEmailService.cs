namespace Topgrading.Api.Services;

public interface IEmailService
{
    Task SendEmailAsync(string to, string subject, string htmlBody, CancellationToken ct = default);
    Task SendPasswordResetAsync(string toEmail, string resetToken, CancellationToken ct = default);
    Task SendCandidateCredentialsAsync(string toEmail, string candidateName, string temporaryPassword, string positionName, CancellationToken ct = default);
    Task SendStaffCredentialsAsync(string toEmail, string staffName, string temporaryPassword, string roleName, CancellationToken ct = default);
}
