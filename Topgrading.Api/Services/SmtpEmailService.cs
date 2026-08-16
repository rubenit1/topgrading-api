using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Options;

namespace Topgrading.Api.Services;

public class SmtpEmailService : IEmailService
{
    private readonly SmtpOptions _options;
    private readonly ILogger<SmtpEmailService> _logger;

    public SmtpEmailService(IOptions<SmtpOptions> options, ILogger<SmtpEmailService> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task SendEmailAsync(string to, string subject, string htmlBody, CancellationToken ct = default)
    {
        // Lanza en vez de devolver en silencio. Devolver sin enviar hace que quien llama no pueda
        // distinguir "enviado" de "ni se intentó", y con el registro de entregas eso significaría
        // anotar como entregada una credencial que nunca salió: el mismo defecto que este registro
        // existe para eliminar, entrando por otra puerta.
        if (!_options.IsConfigured)
        {
            _logger.LogError("SMTP is not configured. Email to {To} with subject '{Subject}' was not sent.", to, subject);
            throw new EmailNotConfiguredException();
        }

        try
        {
            using var message = new MailMessage
            {
                From = new MailAddress(_options.From, _options.FromName),
                Subject = subject,
                Body = htmlBody,
                IsBodyHtml = true
            };
            message.To.Add(to);

            using var client = new SmtpClient(_options.Host, _options.Port)
            {
                Credentials = new NetworkCredential(_options.Username, _options.CleanPassword),
                EnableSsl = _options.EnableSsl
            };

            await client.SendMailAsync(message, ct);
            _logger.LogInformation("Successfully sent email to {To} with subject '{Subject}'", to, subject);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send email to {To} with subject '{Subject}' via SMTP host {Host}", to, subject, _options.Host);
            throw;
        }
    }

    public Task SendPasswordResetAsync(string toEmail, string resetToken, CancellationToken ct = default)
    {
        var resetUrl = $"{_options.AppUrl.TrimEnd('/')}/restablecer?token={Uri.EscapeDataString(resetToken)}";
        var subject = "Restablecer su contraseña · Assertive Selection";

        var body = $"""
            <!DOCTYPE html>
            <html lang="es">
            <head><meta charset="utf-8"></head>
            <body style="font-family: system-ui, -apple-system, sans-serif; background-color: #f6f7f9; color: #1a1f27; padding: 24px;">
              <div style="max-width: 560px; margin: 0 auto; background: #ffffff; border: 1px solid #dfe3e8; border-radius: 8px; padding: 32px;">
                <h2 style="color: #0C2B6B; margin-top: 0;">Restablecer su contraseña</h2>
                <p>Ha solicitado restablecer su contraseña de acceso a la plataforma de <strong>Assertive Selection</strong>.</p>
                <p>Haga clic en el siguiente botón para elegir una nueva contraseña:</p>
                <div style="margin: 28px 0; text-align: center;">
                  <a href="{resetUrl}" style="background-color: #0C2B6B; color: #ffffff; padding: 12px 24px; text-decoration: none; border-radius: 6px; font-weight: 600; display: inline-block;">Restablecer mi contraseña</a>
                </div>
                <p style="font-size: 14px; color: #5b6472;">Este enlace vencerá pronto y solo se puede utilizar una vez.</p>
                <hr style="border: 0; border-top: 1px solid #dfe3e8; margin: 24px 0;" />
                <p style="font-size: 12px; color: #5b6472; margin-bottom: 0;">Assertive Selection · Selección de talento</p>
              </div>
            </body>
            </html>
            """;

        return SendEmailAsync(toEmail, subject, body, ct);
    }

    public Task SendCandidateCredentialsAsync(string toEmail, string candidateName, string temporaryPassword, string positionName, CancellationToken ct = default)
    {
        var loginUrl = $"{_options.AppUrl.TrimEnd('/')}/ingresar";
        var subject = $"Invitación a completar su historial para {positionName} · Assertive Selection";

        var body = $"""
            <!DOCTYPE html>
            <html lang="es">
            <head><meta charset="utf-8"></head>
            <body style="font-family: system-ui, -apple-system, sans-serif; background-color: #f6f7f9; color: #1a1f27; padding: 24px;">
              <div style="max-width: 560px; margin: 0 auto; background: #ffffff; border: 1px solid #dfe3e8; border-radius: 8px; padding: 32px;">
                <h2 style="color: #0C2B6B; margin-top: 0;">Bienvenido(a), {WebUtility.HtmlEncode(candidateName)}</h2>
                <p>Ha sido invitado(a) a participar en el proceso de selección para el puesto de <strong>{WebUtility.HtmlEncode(positionName)}</strong>.</p>
                <p>Para continuar con su proceso, ingrese a la plataforma con las siguientes credenciales temporales:</p>
                <div style="background: #f6f7f9; padding: 16px; border-radius: 6px; border-left: 4px solid #0C2B6B; margin: 20px 0;">
                  <p style="margin: 0 0 8px 0;"><strong>Correo:</strong> {WebUtility.HtmlEncode(toEmail)}</p>
                  <p style="margin: 0;"><strong>Contraseña temporal:</strong> <code style="font-size: 16px; background: #eaedf1; padding: 2px 6px; border-radius: 4px;">{WebUtility.HtmlEncode(temporaryPassword)}</code></p>
                </div>
                <div style="margin: 28px 0; text-align: center;">
                  <a href="{loginUrl}" style="background-color: #0C2B6B; color: #ffffff; padding: 12px 24px; text-decoration: none; border-radius: 6px; font-weight: 600; display: inline-block;">Ingresar a la plataforma</a>
                </div>
                <p style="font-size: 14px; color: #5b6472;">Al ingresar se le pedirá cambiar su contraseña por una propia.</p>
                <hr style="border: 0; border-top: 1px solid #dfe3e8; margin: 24px 0;" />
                <p style="font-size: 12px; color: #5b6472; margin-bottom: 0;">Assertive Selection · Selección de talento</p>
              </div>
            </body>
            </html>
            """;

        return SendEmailAsync(toEmail, subject, body, ct);
    }

    public Task SendStaffCredentialsAsync(string toEmail, string staffName, string temporaryPassword, string roleName, CancellationToken ct = default)
    {
        var loginUrl = $"{_options.AppUrl.TrimEnd('/')}/ingresar";
        var subject = $"Acceso a la plataforma Assertive Selection ({roleName})";

        var body = $"""
            <!DOCTYPE html>
            <html lang="es">
            <head><meta charset="utf-8"></head>
            <body style="font-family: system-ui, -apple-system, sans-serif; background-color: #f6f7f9; color: #1a1f27; padding: 24px;">
              <div style="max-width: 560px; margin: 0 auto; background: #ffffff; border: 1px solid #dfe3e8; border-radius: 8px; padding: 32px;">
                <h2 style="color: #0C2B6B; margin-top: 0;">Hola, {WebUtility.HtmlEncode(staffName)}</h2>
                <p>Se ha creado su cuenta de acceso como <strong>{WebUtility.HtmlEncode(roleName)}</strong> en Assertive Selection.</p>
                <div style="background: #f6f7f9; padding: 16px; border-radius: 6px; border-left: 4px solid #0C2B6B; margin: 20px 0;">
                  <p style="margin: 0 0 8px 0;"><strong>Correo:</strong> {WebUtility.HtmlEncode(toEmail)}</p>
                  <p style="margin: 0;"><strong>Contraseña temporal:</strong> <code style="font-size: 16px; background: #eaedf1; padding: 2px 6px; border-radius: 4px;">{WebUtility.HtmlEncode(temporaryPassword)}</code></p>
                </div>
                <div style="margin: 28px 0; text-align: center;">
                  <a href="{loginUrl}" style="background-color: #0C2B6B; color: #ffffff; padding: 12px 24px; text-decoration: none; border-radius: 6px; font-weight: 600; display: inline-block;">Ingresar a la plataforma</a>
                </div>
                <p style="font-size: 14px; color: #5b6472;">Al ingresar deberá establecer una nueva contraseña personal.</p>
                <hr style="border: 0; border-top: 1px solid #dfe3e8; margin: 24px 0;" />
                <p style="font-size: 12px; color: #5b6472; margin-bottom: 0;">Assertive Selection · Selección de talento</p>
              </div>
            </body>
            </html>
            """;

        return SendEmailAsync(toEmail, subject, body, ct);
    }
}
