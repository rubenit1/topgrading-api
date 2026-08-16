using System.Net.Http.Json;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

/// <summary>
/// `credential_delivery` registraba intenciones y se llamaba entregas: la fila nace dentro de la
/// función SQL, antes de que el controlador intente enviar. El 15/08 quedaron tres filas para un
/// usuario cuyo correo nunca salió, y desde la tabla eran indistinguibles de un éxito.
///
/// El entorno de pruebas no tiene SMTP configurado, así que acá el fallo es real y no simulado: es
/// exactamente el camino que en producción se tragaba como warning.
/// </summary>
public sealed class CredentialDeliveryTests : IntegrationTest
{
    public CredentialDeliveryTests(ApiFixture fixture) : base(fixture) { }

    private sealed record DeliveryRow(
        DateTime? DeliveredAt, DateTime? FailedAt, string? LastError, short AttemptCount);

    [Fact]
    public async Task A_failed_credential_email_is_written_down_instead_of_vanishing()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);

        var response = await staff.PostAsJsonAsync("/api/candidate/create", new
        {
            nationalId = UniqueNationalId(),
            fullName   = "Registro De Entrega",
            email      = $"entrega-{Guid.NewGuid():N}@example.com"
        });
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<CreatedCandidate>();

        // Se lee la tabla directamente y no por la API: verificar una escritura con la misma
        // función que la produce es circular, y acá lo que importa es qué quedó en la fila.
        var row = await QuerySingleAsync<DeliveryRow>(
            @"SELECT cd.delivered_at, cd.failed_at, cd.last_error, cd.attempt_count
                FROM credential_delivery cd
                JOIN candidate c ON c.app_user_id = cd.app_user_id
               WHERE c.id = @candidateId
               ORDER BY cd.id DESC
               LIMIT 1",
            new { candidateId = created!.CandidateId });

        Assert.Null(row.DeliveredAt);
        Assert.NotNull(row.FailedAt);
        Assert.False(string.IsNullOrWhiteSpace(row.LastError));

        // Un problema de configuración no se reintenta: esperar no lo arregla.
        Assert.Equal(1, row.AttemptCount);
    }

    /// <summary>
    /// La contraseña generada no puede terminar en la columna del error. Es el mismo cuidado que
    /// con los registros: el texto que se guarda es el de la excepción de SMTP, nunca el mensaje.
    /// </summary>
    [Fact]
    public async Task The_recorded_error_never_contains_a_password()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);

        var response = await staff.PostAsJsonAsync("/api/candidate/create", new
        {
            nationalId = UniqueNationalId(),
            fullName   = "Sin Filtrar Secretos",
            email      = $"secreto-{Guid.NewGuid():N}@example.com"
        });
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<CreatedCandidate>();

        var error = await QuerySingleAsync<string?>(
            @"SELECT cd.last_error
                FROM credential_delivery cd
                JOIN candidate c ON c.app_user_id = cd.app_user_id
               WHERE c.id = @candidateId
               ORDER BY cd.id DESC
               LIMIT 1",
            new { candidateId = created!.CandidateId });

        var hash = await QuerySingleAsync<string>(
            @"SELECT u.password_hash FROM app_user u
                JOIN candidate c ON c.app_user_id = u.id WHERE c.id = @candidateId",
            new { candidateId = created.CandidateId });

        Assert.NotNull(error);
        Assert.DoesNotContain(hash, error);
    }

    private sealed record CreatedCandidate(int CandidateId, bool CredentialsSent, string Message);

    /// <summary>
    /// DPI válido y distinto en cada llamada: la base es compartida y el número es único.
    /// El dígito verificador se calcula, no se inventa, porque el DTO lo valida.
    ///
    /// Se descarta el correlativo cuyo resto da 10: el dígito verificador es UNO solo, así que un
    /// resto de 10 no cabe y ese CUI no existe. La primera versión no lo contemplaba y producía un
    /// número de 14 dígitos una de cada once veces — pasaba en local y tumbó el despliegue.
    /// Una prueba que falla a veces es peor que una que falla siempre: enseña a reintentar.
    /// </summary>
    private static string UniqueNationalId()
    {
        while (true)
        {
            var body = Random.Shared.Next(10_000_000, 99_999_999).ToString();
            var total = 0;
            for (var i = 0; i < 8; i++) total += (body[i] - '0') * (i + 2);

            var check = total % 11;
            if (check == 10) continue;

            return $"{body}{check}0101";
        }
    }
}
