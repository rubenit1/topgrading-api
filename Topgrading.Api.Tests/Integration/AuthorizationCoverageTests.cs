using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Topgrading.Api.Constants;
using Topgrading.Api.Controllers;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

/// <summary>
/// Toda acción es anónima a propósito o la protege un permiso de <see cref="Perm"/> que existe en
/// la tabla. Lo demás va en <see cref="Exceptions"/> con su razón.
///
/// Sin esto, un endpoint nuevo con un <c>[Authorize]</c> pelado (o con una política por rol)
/// funciona en cualquier prueba que mire si alguien PUEDE, y deja abierto a todo usuario con
/// token — candidatos incluidos — sin que la pantalla de permisos pueda quitárselo a nadie.
/// </summary>
public sealed class AuthorizationCoverageTests : IntegrationTest
{
    public AuthorizationCoverageTests(ApiFixture fixture) : base(fixture) { }

    /// <summary>
    /// Acciones que no llevan política de permiso, y por qué. Mantenerla corta: cada entrada es
    /// una ruta que la matriz de permisos no gobierna.
    /// </summary>
    private static readonly Dictionary<string, string> Exceptions = new(StringComparer.Ordinal)
    {
        // Sesión propia: cualquier usuario autenticado cierra su sesión, cambia su contraseña y
        // lee su perfil. Quitárselo por permiso dejaría a alguien sin poder salir.
        ["AuthController.Logout"]         = "auth: sesión propia",
        ["AuthController.ChangePassword"] = "auth: sesión propia",
        ["MeController.Get"]              = "auth: perfil y permisos propios",

        // Lecturas compartidas con el candidato: su formulario se arma con estas listas, y el
        // handler nunca concede permisos a un CANDIDATE. Las listas internas de Catalog.Get y las
        // universidades inactivas se filtran adentro con CATALOG_READ / CATALOG_MANAGE.
        ["CatalogController.Get"]               = "lectura compartida staff + candidato",
        ["CatalogController.AllLevelStatuses"]  = "lectura compartida staff + candidato",
        ["CatalogController.LevelStatuses"]     = "lectura compartida staff + candidato",
        ["UniversityController.List"]           = "lectura compartida staff + candidato",
        ["UniversityController.Get"]            = "lectura compartida staff + candidato",

        // El formulario del propio candidato (CandidateOnly). Ningún permiso representa "es mi
        // postulación": la propiedad la comprueba la función SQL con el id del token.
        ["FormController.MyApplications"]        = "CandidateOnly",
        ["FormController.Review"]                = "CandidateOnly",
        ["FormController.GetCurrentTerms"]       = "CandidateOnly",
        ["FormController.SaveEducation"]         = "CandidateOnly",
        ["FormController.ClearEducation"]        = "CandidateOnly",
        ["FormController.SaveJob"]               = "CandidateOnly",
        ["FormController.DeleteJob"]             = "CandidateOnly",
        ["FormController.SaveSalaryExpectation"] = "CandidateOnly",
        ["FormController.AcceptConsent"]         = "CandidateOnly",
        ["FormController.UploadPhoto"]           = "CandidateOnly",
        ["FormController.DeletePhoto"]           = "CandidateOnly",
        ["FormController.Submit"]                = "CandidateOnly",
    };

    /// <summary>
    /// Las únicas acciones anónimas. Un <c>[AllowAnonymous]</c> nuevo abre la ruta al mundo entero
    /// y saltea tanto la matriz como el bloqueo de cambio de contraseña: tiene que aparecer acá,
    /// con su razón, o la prueba falla. Quitar uno también falla, para que la lista no envejezca.
    /// </summary>
    private static readonly Dictionary<string, string> Anonymous = new(StringComparer.Ordinal)
    {
        ["AuthController.Login"]          = "todavía no hay sesión",
        ["AuthController.Refresh"]        = "la sesión viaja en la cookie, no en el token",
        ["AuthController.ForgotPassword"] = "quien olvidó la contraseña no tiene sesión",
        ["AuthController.ResetPassword"]  = "el token del correo es la credencial",
        // Fotos: las pide un <img>, que no manda Authorization. Adentro exigen CANDIDATE_READ por
        // la matriz o un token de foto firmado y de vida corta.
        ["CandidateController.GetPhoto"]  = "foto: CANDIDATE_READ o token firmado, verificados adentro",
        ["FormController.GetPhoto"]       = "foto: candidata dueña o token firmado, verificados adentro",
    };

    private sealed record ActionInfo(string Key, bool Anonymous, IReadOnlyList<string> Policies);

    private static IReadOnlyList<ActionInfo> Actions() => typeof(MeController).Assembly.GetTypes()
        .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(t))
        .SelectMany(controller => controller
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any())
            .Select(action =>
            {
                var attributes = controller.GetCustomAttributes(true).Concat(action.GetCustomAttributes(true)).ToList();
                return new ActionInfo(
                    $"{controller.Name}.{action.Name}",
                    attributes.OfType<IAllowAnonymous>().Any(),
                    attributes.OfType<IAuthorizeData>()
                              .Select(a => a.Policy).OfType<string>().ToList());
            }))
        .ToList();

    [Fact]
    public async Task Every_action_is_anonymous_or_protected_by_an_existing_permission()
    {
        var permCodes  = PermCatalog.Codes();
        var tableCodes = (await QueryAsync<string>("SELECT code FROM permission WHERE active"))
                         .ToHashSet(StringComparer.Ordinal);

        var offenders = new List<string>();
        foreach (var action in Actions())
        {
            // Que sean exactamente las declaradas lo comprueba la prueba de abajo.
            if (action.Anonymous && Anonymous.ContainsKey(action.Key)) continue;
            if (action.Anonymous)
            {
                offenders.Add($"{action.Key}: [AllowAnonymous] fuera de la lista Anonymous");
                continue;
            }

            var permissions = action.Policies.Where(permCodes.Contains).ToList();

            if (Exceptions.TryGetValue(action.Key, out var reason))
            {
                // Una excepción no puede esconder un permiso: si lo tiene, sobra en la lista.
                if (permissions.Count > 0) offenders.Add($"{action.Key}: tiene permiso y figura como excepción");
                // Y las del candidato deben seguir cerradas al candidato.
                if (reason == "CandidateOnly" && !action.Policies.Contains(AuthPolicy.CandidateOnly))
                    offenders.Add($"{action.Key}: figura como CandidateOnly y no lleva esa política");
                continue;
            }

            if (permissions.Count == 0)
                offenders.Add($"{action.Key}: sin [Authorize(Policy = Perm.…)] ni [AllowAnonymous]");

            // Una política que nombra un código sin fila no la satisface nadie (CLIENT_MANAGE, V016).
            offenders.AddRange(permissions.Where(p => !tableCodes.Contains(p))
                                          .Select(p => $"{action.Key}: {p} no existe en la tabla permission"));

            offenders.AddRange(action.Policies.Where(p => !permCodes.Contains(p))
                                              .Select(p => $"{action.Key}: política por rol o desconocida '{p}'"));
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void The_anonymous_actions_are_exactly_the_declared_ones()
    {
        var actual = Actions().Where(a => a.Anonymous).Select(a => a.Key).Order(StringComparer.Ordinal);

        Assert.Equal(Anonymous.Keys.Order(StringComparer.Ordinal), actual);
    }

    /// <summary>Una excepción de una acción que ya no existe es una puerta abierta esperando nombre.</summary>
    [Fact]
    public void Every_exception_names_an_existing_action()
    {
        var keys = Actions().Select(a => a.Key).ToHashSet(StringComparer.Ordinal);

        Assert.DoesNotContain(Exceptions.Keys, k => !keys.Contains(k));
    }

    /// <summary>Que el recorrido por reflexión vea algo: una lista vacía haría pasar la prueba de arriba.</summary>
    [Fact]
    public void The_scan_sees_the_controllers()
    {
        var actions = Actions();

        Assert.Contains(actions, a => a is { Key: "UniversityController.Create" } && a.Policies.Contains(Perm.CatalogManage));
        Assert.Contains(actions, a => a is { Key: "ReportController.GetClientReport" } && a.Policies.Contains(Perm.ReportRead));
        Assert.Contains(actions, a => a is { Key: "AuthController.Login", Anonymous: true });
    }
}
