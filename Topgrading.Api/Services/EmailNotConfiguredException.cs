namespace Topgrading.Api.Services;

/// <summary>
/// El servidor de correo no tiene credenciales configuradas.
///
/// Tiene tipo propio porque no se reintenta: esperar y volver a intentar no va a configurar nada,
/// sólo agrega segundos a cada petición que mande credenciales. Se registra como fallo al primer
/// intento y sigue.
/// </summary>
public sealed class EmailNotConfiguredException : Exception
{
    public EmailNotConfiguredException()
        : base("SMTP is not configured.") { }
}
