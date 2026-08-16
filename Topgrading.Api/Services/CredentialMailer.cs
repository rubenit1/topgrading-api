using Dapper;
using Npgsql;

namespace Topgrading.Api.Services;

/// <summary>
/// Envía credenciales y deja constancia de cómo terminó el envío.
///
/// Existe porque el patrón anterior estaba repetido en cuatro controladores: un try/catch que
/// tragaba la excepción como warning y no la escribía en ningún lado. Con los registros de App
/// Service sin retener nada, un correo perdido era invisible. Cuatro copias de una decisión de
/// registro son cuatro oportunidades de que una se olvide; ésta es una sola.
///
/// No lanza nunca. La cuenta ya está creada cuando esto corre: hacer fallar la petición porque el
/// correo no salió dejaría al usuario sin cuenta Y sin correo. Devuelve si se entregó, para que
/// quien llama pueda decirlo en la respuesta sin inventarlo.
/// </summary>
public sealed class CredentialMailer
{
    /// <summary>Tres intentos con espera creciente, como exigen los no funcionales.</summary>
    private static readonly TimeSpan[] Backoff =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4)];

    private readonly IEmailService _email;
    private readonly ILogger<CredentialMailer> _logger;
    private readonly string _cs;

    public CredentialMailer(IEmailService email, ILogger<CredentialMailer> logger, IConfiguration cfg)
    {
        _email  = email;
        _logger = logger;
        _cs     = cfg.GetConnectionString("DefaultConnection")!;
    }

    public Task<bool> SendCandidateAsync(
        int appUserId, string email, string fullName, string password, string context)
        => SendAsync(appUserId, email,
            () => _email.SendCandidateCredentialsAsync(email, fullName, password, context));

    public Task<bool> SendStaffAsync(
        int appUserId, string email, string fullName, string password, string roleName)
        => SendAsync(appUserId, email,
            () => _email.SendStaffCredentialsAsync(email, fullName, password, roleName));

    /// <summary>
    /// Para el reenvío, que sólo tiene a mano el id de candidato. Cierra el registro por la función
    /// hermana en vez de exigir el id de cuenta, que no viaja en ningún DTO y no debería.
    /// </summary>
    public Task<bool> ResendCandidateAsync(
        int candidateId, string email, string fullName, string password, string context)
        => SendAsync(candidateId, email,
            () => _email.SendCandidateCredentialsAsync(email, fullName, password, context),
            byCandidate: true);

    private async Task<bool> SendAsync(
        int ownerId, string email, Func<Task> send, bool byCandidate = false)
    {
        short attempts = 0;
        Exception? last = null;

        for (var i = 0; i <= Backoff.Length; i++)
        {
            attempts++;
            try
            {
                await send();
                await RecordAsync(ownerId, ok: true, attempts, null, byCandidate);
                return true;
            }
            catch (EmailNotConfiguredException ex)
            {
                // No se reintenta un problema de configuración: esperar no lo arregla y sólo
                // agrega segundos a cada petición. Se registra el fallo y se sale.
                last = ex;
                break;
            }
            catch (Exception ex)
            {
                last = ex;
                if (i < Backoff.Length) await Task.Delay(Backoff[i]);
            }
        }

        // Error, no warning: una credencial que no llegó deja a una persona sin poder entrar, y
        // alguien tiene que enterarse. El destinatario se registra porque es necesario para
        // resolverlo; la contraseña nunca, y por eso acá sólo viaja el mensaje de la excepción.
        _logger.LogError(last, "Credential email to {Email} failed after {Attempts} attempts", email, attempts);
        await RecordAsync(ownerId, ok: false, attempts, last?.Message, byCandidate);
        return false;
    }

    /// <summary>
    /// Cerrar el registro no puede tumbar la petición. Si esto fallara —la base caída justo acá—
    /// la fila queda sin resolver, que es exactamente lo que significa: no se sabe si llegó.
    /// </summary>
    private async Task RecordAsync(
        int ownerId, bool ok, short attempts, string? error, bool byCandidate)
    {
        var fn = byCandidate
            ? "SELECT fn_credential_delivery_record_outcome_by_candidate(@ownerId, @ok, @attempts, @error)"
            : "SELECT fn_credential_delivery_record_outcome(@ownerId, @ok, @attempts, @error)";

        try
        {
            using var conn = new NpgsqlConnection(_cs);
            await conn.ExecuteAsync(fn, new { ownerId, ok, attempts, error });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not record credential delivery outcome for {OwnerId}", ownerId);
        }
    }
}
