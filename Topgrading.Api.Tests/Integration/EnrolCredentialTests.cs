using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Topgrading.Api.Helpers;
using Topgrading.Api.Services;

namespace Topgrading.Api.Tests.Integration;

/// <summary>
/// Cuántos correos de acceso recibe una persona según cómo se la da de alta. La propietaria
/// registraba al candidato en el banco y después lo inscribía desde la vacante, y sospechaba que
/// eso le mandaba dos accesos. Estas pruebas cuentan los correos de verdad, con un buzón de prueba
/// en lugar del SMTP, y fijan la regla: un acceso por cuenta, y uno nuevo sólo cuando el anterior
/// ya no sirve (nunca entró y la contraseña temporal venció).
/// </summary>
public sealed class EnrolCredentialTests : IntegrationTest
{
    public EnrolCredentialTests(ApiFixture fixture) : base(fixture) { }

    private sealed record Sent(string To, string Name, string Password);

    private sealed class RecordingEmail : IEmailService
    {
        public ConcurrentQueue<Sent> Credentials { get; } = new();

        /// <summary>Simula un SMTP caído. Sin reintentos: es el error que el mailer no reintenta.</summary>
        public bool Fail { get; set; }

        public Task SendEmailAsync(string to, string subject, string htmlBody, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task SendPasswordResetAsync(string toEmail, string resetToken, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task SendCandidateCredentialsAsync(string toEmail, string candidateName,
            string temporaryPassword, string positionName, CancellationToken ct = default)
        {
            if (Fail) throw new EmailNotConfiguredException();
            Credentials.Enqueue(new Sent(toEmail, candidateName, temporaryPassword));
            return Task.CompletedTask;
        }

        public Task SendStaffCredentialsAsync(string toEmail, string staffName,
            string temporaryPassword, string roleName, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed record EnrolResult(
        int CandidateId, int ApplicationId, bool IsNewPerson, string FullName,
        bool CredentialsIssued, bool CredentialsSent);
    private sealed record CreateResult(int CandidateId, bool CredentialsSent);

    /// <summary>Un host propio con el buzón de prueba, para no tocar el SMTP del resto.</summary>
    private int _staffId;

    private Task<int> ResentAuditsAsync(int candidateId) =>
        QuerySingleAsync<int>(
            @"SELECT count(*)::int FROM audit_event
               WHERE action = @action AND entity_name = @entity AND entity_id = @candidateId
                 AND app_user_id = @staffId",
            new { action = AuditAction.CredentialsResent, entity = AuditEntity.Candidate, candidateId, staffId = _staffId });

    private async Task<(WebApplicationFactory<Program> Host, HttpClient Staff, RecordingEmail Mail)> HostAsync()
    {
        var mail = new RecordingEmail();
        var host = _fixture.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEmailService>();
                services.AddSingleton<IEmailService>(mail);
            }));

        var staff = host.CreateClient();
        _staffId = await SeedUserAsync(RoleCode.Recruiter);
        staff.DefaultRequestHeaders.Authorization =
            _fixture.CreateClientFor(RoleCode.Recruiter, _staffId).DefaultRequestHeaders.Authorization;
        return (host, staff, mail);
    }

    private static string NewEmail() => $"acceso-{Guid.NewGuid():N}@example.com";

    private static async Task<CreateResult> CreateAsync(HttpClient staff, string dpi, string email)
    {
        var response = await staff.PostAsJsonAsync("/api/candidate/create",
            new { nationalId = dpi, fullName = "Ana López", email });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CreateResult>())!;
    }

    private static Task<HttpResponseMessage> EnrolAsync(
        HttpClient staff, string dpi, string email, int vacancyId, string fullName = "Ana López") =>
        staff.PostAsJsonAsync("/api/candidate/enrol", new { nationalId = dpi, fullName, email, vacancyId });

    private Task<string> PasswordHashAsync(int candidateId) =>
        QuerySingleAsync<string>(
            @"SELECT u.password_hash FROM candidate c JOIN app_user u ON u.id = c.app_user_id
               WHERE c.id = @candidateId", new { candidateId });

    /// <summary>El estado al que la API nunca lleva a nadie a propósito: se escribe directo.</summary>
    private Task ExpireTemporaryPasswordAsync(int candidateId) =>
        ExecuteAsync(
            @"UPDATE app_user SET password_expires_at = now() - interval '1 hour'
               WHERE id = (SELECT app_user_id FROM candidate WHERE id = @candidateId)",
            new { candidateId });

    [Fact]
    public async Task Registering_then_enrolling_sends_a_single_access_email()
    {
        var (host, staff, mail) = await HostAsync();
        using var _ = host;
        var vacancyId = await SeedVacancyAsync(staff);
        var dpi = NewValidDpi();
        var email = NewEmail();

        var created = await CreateAsync(staff, dpi, email);
        var hash = await PasswordHashAsync(created.CandidateId);

        var enrolled = await EnrolAsync(staff, dpi, email, vacancyId);
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        var body = (await enrolled.Content.ReadFromJsonAsync<EnrolResult>())!;

        Assert.False(body.CredentialsSent);
        Assert.False(body.CredentialsIssued);
        Assert.False(body.IsNewPerson);
        Assert.Single(mail.Credentials);
        Assert.Equal(hash, await PasswordHashAsync(created.CandidateId));
    }

    [Fact]
    public async Task Enrolling_a_new_person_directly_sends_one_access_email()
    {
        var (host, staff, mail) = await HostAsync();
        using var _ = host;
        var vacancyId = await SeedVacancyAsync(staff);
        var email = NewEmail();

        var enrolled = await EnrolAsync(staff, NewValidDpi(), email, vacancyId);
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        var body = (await enrolled.Content.ReadFromJsonAsync<EnrolResult>())!;

        Assert.True(body.IsNewPerson);
        Assert.True(body.CredentialsIssued);
        Assert.True(body.CredentialsSent);
        var sent = Assert.Single(mail.Credentials);
        Assert.Equal(email, sent.To);
        // Una cuenta nueva no es un reenvío: no se audita como tal.
        Assert.Equal(0, await ResentAuditsAsync(body.CandidateId));
    }

    [Fact]
    public async Task An_account_that_never_signed_in_and_expired_gets_a_fresh_access_on_enrolment()
    {
        // Sin esto la persona queda inscrita en un proceso que no puede abrir: el login rechaza la
        // temporal vencida y nunca eligió una propia. La pantalla, además, le decía a la
        // reclutadora que "entra con la contraseña que ya usa".
        var (host, staff, mail) = await HostAsync();
        using var _ = host;
        var vacancyId = await SeedVacancyAsync(staff);
        var dpi = NewValidDpi();
        var email = NewEmail();

        var created = await CreateAsync(staff, dpi, email);
        await ExpireTemporaryPasswordAsync(created.CandidateId);
        var expiredHash = await PasswordHashAsync(created.CandidateId);

        var enrolled = await EnrolAsync(staff, dpi, email, vacancyId);
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        var body = (await enrolled.Content.ReadFromJsonAsync<EnrolResult>())!;

        // La persona ya existía: no se creó la tipeada, pero sí se le mandó un acceso nuevo.
        Assert.False(body.IsNewPerson);
        Assert.True(body.CredentialsIssued);
        Assert.True(body.CredentialsSent);
        Assert.Equal("Ana López", body.FullName);
        Assert.Equal(1, await ResentAuditsAsync(created.CandidateId));
        Assert.Equal(2, mail.Credentials.Count);
        Assert.NotEqual(expiredHash, await PasswordHashAsync(created.CandidateId));

        var account = await QuerySingleAsync<(bool MustChange, DateTime? Expires)>(
            @"SELECT u.must_change_password, u.password_expires_at
                FROM candidate c JOIN app_user u ON u.id = c.app_user_id
               WHERE c.id = @id", new { id = created.CandidateId });
        Assert.True(account.MustChange);
        Assert.True(account.Expires > DateTime.UtcNow);

        // Lo que importa a la persona: la contraseña del correo nuevo abre la cuenta.
        var sent = mail.Credentials.Last();
        Assert.Equal(email, sent.To);
        var login = await host.CreateClient().PostAsJsonAsync("/api/auth/login",
            new { email, password = sent.Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        // Una fila de entrega por correo: la del alta y la de esta inscripción.
        var deliveries = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM credential_delivery cd JOIN candidate c ON c.app_user_id = cd.app_user_id
               WHERE c.id = @id", new { id = created.CandidateId });
        Assert.Equal(2, deliveries);
    }

    [Fact]
    public async Task A_fresh_access_goes_to_the_address_on_the_account_not_the_one_typed()
    {
        // El DPI es público. Si la contraseña nueva viajara al correo escrito en la petición,
        // cualquiera que lo sepa se quedaría con la cuenta de una persona que nunca entró.
        var (host, staff, mail) = await HostAsync();
        using var _ = host;
        var vacancyId = await SeedVacancyAsync(staff);
        var dpi = NewValidDpi();
        var real = NewEmail();

        var created = await CreateAsync(staff, dpi, real);
        await ExpireTemporaryPasswordAsync(created.CandidateId);

        var enrolled = await EnrolAsync(staff, dpi, "attacker@evil.example", vacancyId, "Nombre Falso");
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        var body = (await enrolled.Content.ReadFromJsonAsync<EnrolResult>())!;
        Assert.True(body.CredentialsSent);
        Assert.False(body.IsNewPerson);
        // El nombre que vuelve es el guardado: la pantalla tiene que mostrar a quién se inscribió.
        Assert.Equal("Ana López", body.FullName);

        // Dos correos: el del alta y el de esta inscripción. Sin el segundo, mirar el último
        // estaría mirando el del alta y la prueba pasaría sin regeneración alguna.
        Assert.Equal(2, mail.Credentials.Count);
        var last = mail.Credentials.Last();
        Assert.Equal(real, last.To);
        Assert.Equal("Ana López", last.Name);
        Assert.DoesNotContain(mail.Credentials, m => m.To == "attacker@evil.example");
    }

    [Fact]
    public async Task Someone_who_already_chose_a_password_keeps_it_and_gets_no_email()
    {
        var (host, staff, mail) = await HostAsync();
        using var _ = host;
        var vacancyId = await SeedVacancyAsync(staff);
        var dpi = NewValidDpi();
        var email = NewEmail();

        var created = await CreateAsync(staff, dpi, email);
        // Lo que deja fn_auth_change_password: contraseña propia, sin cambio forzado ni vencimiento.
        await ExecuteAsync(
            @"UPDATE app_user SET must_change_password = false, password_expires_at = NULL,
                                  password_hash = 'propia'
               WHERE id = (SELECT app_user_id FROM candidate WHERE id = @id)",
            new { id = created.CandidateId });

        var enrolled = await EnrolAsync(staff, dpi, email, vacancyId);
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        var body = (await enrolled.Content.ReadFromJsonAsync<EnrolResult>())!;

        Assert.False(body.CredentialsSent);
        Assert.Single(mail.Credentials);
        Assert.Equal("propia", await PasswordHashAsync(created.CandidateId));
        Assert.Equal(0, await ResentAuditsAsync(created.CandidateId));
    }

    [Fact]
    public async Task A_deactivated_account_is_refused_without_a_new_password()
    {
        var (host, staff, mail) = await HostAsync();
        using var _ = host;
        var vacancyId = await SeedVacancyAsync(staff);
        var dpi = NewValidDpi();
        var email = NewEmail();

        var created = await CreateAsync(staff, dpi, email);
        await ExpireTemporaryPasswordAsync(created.CandidateId);
        await ExecuteAsync(
            "UPDATE app_user SET active = false WHERE id = (SELECT app_user_id FROM candidate WHERE id = @id)",
            new { id = created.CandidateId });
        var hash = await PasswordHashAsync(created.CandidateId);

        var enrolled = await EnrolAsync(staff, dpi, email, vacancyId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, enrolled.StatusCode);
        var problem = await enrolled.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.TargetAccountDeactivated, problem!.ErrorCode);
        Assert.Single(mail.Credentials);
        Assert.Equal(hash, await PasswordHashAsync(created.CandidateId));
    }

    [Fact]
    public async Task A_pending_first_sign_in_without_expiry_is_not_reissued()
    {
        // Cambio forzado pendiente pero sin vencimiento: la temporal todavía sirve.
        var (host, staff, mail) = await HostAsync();
        using var _ = host;
        var vacancyId = await SeedVacancyAsync(staff);
        var dpi = NewValidDpi();
        var email = NewEmail();

        var created = await CreateAsync(staff, dpi, email);
        await ExecuteAsync(
            @"UPDATE app_user SET password_expires_at = NULL
               WHERE id = (SELECT app_user_id FROM candidate WHERE id = @id)",
            new { id = created.CandidateId });
        var hash = await PasswordHashAsync(created.CandidateId);

        var enrolled = await EnrolAsync(staff, dpi, email, vacancyId);
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);

        Assert.False((await enrolled.Content.ReadFromJsonAsync<EnrolResult>())!.CredentialsSent);
        Assert.Single(mail.Credentials);
        Assert.Equal(hash, await PasswordHashAsync(created.CandidateId));
    }

    [Fact]
    public async Task A_rejected_enrolment_never_touches_the_password()
    {
        // La regeneración va después del control de duplicado: una inscripción repetida (40901)
        // no puede cambiarle la contraseña a nadie ni mandarle un correo.
        var (host, staff, mail) = await HostAsync();
        using var _ = host;
        var vacancyId = await SeedVacancyAsync(staff);
        var dpi = NewValidDpi();
        var email = NewEmail();

        var first = await EnrolAsync(staff, dpi, email, vacancyId);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var candidateId = (await first.Content.ReadFromJsonAsync<EnrolResult>())!.CandidateId;
        await ExpireTemporaryPasswordAsync(candidateId);
        var hash = await PasswordHashAsync(candidateId);

        var again = await EnrolAsync(staff, dpi, email, vacancyId);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Single(mail.Credentials);
        Assert.Equal(hash, await PasswordHashAsync(candidateId));
    }

    [Fact]
    public async Task A_failed_email_is_reported_as_not_sent()
    {
        // Si el SMTP falla, la contraseña existe pero no le llegó a nadie. Decir "le llegó" deja a
        // la reclutadora sin saber que tiene que reenviarlo.
        var (host, staff, mail) = await HostAsync();
        using var _ = host;
        var vacancyId = await SeedVacancyAsync(staff);
        mail.Fail = true;

        var enrolled = await EnrolAsync(staff, NewValidDpi(), NewEmail(), vacancyId);
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        var body = (await enrolled.Content.ReadFromJsonAsync<EnrolResult>())!;

        Assert.True(body.IsNewPerson);
        Assert.True(body.CredentialsIssued);
        Assert.False(body.CredentialsSent);
    }

    [Fact]
    public async Task If_the_reset_fails_the_whole_enrolment_is_undone()
    {
        // El reinicio no puede fallar en silencio: la inscripción quedaría hecha y la API diría que
        // mandó un acceso que nunca se guardó. Se fuerza el fallo reemplazando la función de reinicio
        // dentro de una transacción propia, que al deshacerse se lleva también el reemplazo.
        var staff = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var dpi = NewValidDpi();
        var email = NewEmail();

        var created = await CreateAsync(staff, dpi, email);
        await ExpireTemporaryPasswordAsync(created.CandidateId);
        var hash = await PasswordHashAsync(created.CandidateId);

        using (var connection = _fixture.OpenConnection())
        using (var tx = connection.BeginTransaction())
        {
            await Dapper.SqlMapper.ExecuteAsync(connection, @"
                CREATE OR REPLACE FUNCTION fn_auth_admin_reset_password(
                    p_target_id integer, p_new_hash varchar, p_expires_at timestamptz, p_actor_id integer)
                RETURNS TABLE (message varchar, code integer) LANGUAGE sql AS
                $$ SELECT 'User not found.'::varchar, 40401 $$;", transaction: tx);

            var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
                Dapper.SqlMapper.QueryAsync(connection,
                    @"SELECT * FROM fn_candidate_enrol(@dpi, 'Ana López', @email, @vacancyId,
                                                       'nuevo-hash', now() + interval '3 days', 1)",
                    new { dpi, email, vacancyId }, transaction: tx));
            Assert.Contains("credential reissue failed", error.MessageText);
            tx.Rollback();
        }

        var applications = await QuerySingleAsync<int>(
            "SELECT count(*)::int FROM application WHERE candidate_id = @id AND vacancy_id = @vacancyId",
            new { id = created.CandidateId, vacancyId });
        Assert.Equal(0, applications);
        Assert.Equal(hash, await PasswordHashAsync(created.CandidateId));
    }
}
