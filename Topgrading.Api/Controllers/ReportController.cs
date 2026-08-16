using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.Constants;
using Topgrading.Api.DTOs.Report;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = Perm.ReportRead)]
public sealed class ReportController(ReportRepo repo) : ControllerBase
{
    [HttpGet("client")]
    public async Task<ActionResult<IReadOnlyList<ClientReportRowDto>>> GetClientReport(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] int? clientId)
    {
        var data = await repo.GetClientReportAsync(from, to, clientId);
        return Ok(data);
    }

    [HttpGet("client/csv")]
    public async Task<IActionResult> GetClientReportCsv(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] int? clientId)
    {
        var data = await repo.GetClientReportAsync(from, to, clientId);

        var fromStr = from?.ToString("yyyy-MM", CultureInfo.InvariantCulture) ?? "historico";
        var toStr = to?.ToString("yyyy-MM", CultureInfo.InvariantCulture) ?? DateTime.UtcNow.ToString("yyyy-MM");
        var fileName = $"Reporte por empresa {fromStr} a {toStr}.csv";

        var sb = new StringBuilder();
        sb.Append('\uFEFF'); // UTF-8 BOM
        sb.AppendLine("sep=;");
        sb.AppendLine("Empresa;Mes;Vacantes abiertas;Candidatos inscritos;Formularios enviados;Evaluados;Contratados;Horas promedio hasta enviar");

        foreach (var r in data)
        {
            var hoursStr = r.AvgHoursToSubmit.HasValue
                ? r.AvgHoursToSubmit.Value.ToString("F2", CultureInfo.InvariantCulture)
                : "";

            sb.AppendLine(string.Join(";",
                EscapeCsv(r.ClientName),
                r.Month.ToString("yyyy-MM"),
                r.VacanciesOpened,
                r.CandidatesEnrolled,
                r.FormsSubmitted,
                r.EvaluatedCount,
                r.HiredCount,
                hoursStr
            ));
        }

        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }

    [HttpGet("recruiter")]
    public async Task<ActionResult<IReadOnlyList<RecruiterReportRowDto>>> GetRecruiterReport(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] int? recruiterId)
    {
        var data = await repo.GetRecruiterReportAsync(from, to, recruiterId);
        return Ok(data);
    }

    [HttpGet("recruiter/csv")]
    public async Task<IActionResult> GetRecruiterReportCsv(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] int? recruiterId)
    {
        var data = await repo.GetRecruiterReportAsync(from, to, recruiterId);

        var fromStr = from?.ToString("yyyy-MM", CultureInfo.InvariantCulture) ?? "historico";
        var toStr = to?.ToString("yyyy-MM", CultureInfo.InvariantCulture) ?? DateTime.UtcNow.ToString("yyyy-MM");
        var fileName = $"Reporte por reclutadora {fromStr} a {toStr}.csv";

        var sb = new StringBuilder();
        sb.Append('\uFEFF'); // UTF-8 BOM
        sb.AppendLine("sep=;");
        sb.AppendLine("Reclutadora;Mes;Vacantes abiertas;Candidatos inscritos;Formularios enviados;Evaluados;Contratados;Horas promedio hasta enviar");

        foreach (var r in data)
        {
            var hoursStr = r.AvgHoursToSubmit.HasValue
                ? r.AvgHoursToSubmit.Value.ToString("F2", CultureInfo.InvariantCulture)
                : "";

            sb.AppendLine(string.Join(";",
                EscapeCsv(r.RecruiterName),
                r.Month.ToString("yyyy-MM"),
                r.VacanciesOpened,
                r.CandidatesEnrolled,
                r.FormsSubmitted,
                r.EvaluatedCount,
                r.HiredCount,
                hoursStr
            ));
        }

        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }

    [HttpGet("funnel")]
    public async Task<ActionResult<FunnelReportDto>> GetFunnelReport(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] int? clientId,
        [FromQuery] int? recruiterId)
    {
        var data = await repo.GetFunnelReportAsync(from, to, clientId, recruiterId);
        return Ok(data);
    }

    [HttpGet("funnel/csv")]
    public async Task<IActionResult> GetFunnelReportCsv(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] int? clientId,
        [FromQuery] int? recruiterId)
    {
        var data = await repo.GetFunnelReportAsync(from, to, clientId, recruiterId);

        var fromStr = from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "historico";
        var toStr = to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DateTime.UtcNow.ToString("yyyy-MM-dd");
        var fileName = $"Reporte embudo de resultados {fromStr} a {toStr}.csv";

        var sb = new StringBuilder();
        sb.Append('\uFEFF'); // UTF-8 BOM
        sb.AppendLine("sep=;");
        sb.AppendLine("Métrica;Total;Porcentaje;Tiempo promedio");

        if (data != null)
        {
            sb.AppendLine($"Inscritos;{data.TotalEnrolled};100.00%;—");
            sb.AppendLine($"Formularios enviados;{data.TotalSubmitted};{data.PctSubmitted.ToString("F2", CultureInfo.InvariantCulture)}%;{data.AvgHoursToSubmit?.ToString("F2", CultureInfo.InvariantCulture) ?? "—"} horas");
            sb.AppendLine($"Evaluados;{data.TotalEvaluated};{data.PctEvaluated.ToString("F2", CultureInfo.InvariantCulture)}%;—");
            sb.AppendLine($"Presentados a cliente;{data.TotalPresented};{data.PctPresented.ToString("F2", CultureInfo.InvariantCulture)}%;—");
            sb.AppendLine($"Contratados;{data.TotalHired};{data.PctHired.ToString("F2", CultureInfo.InvariantCulture)}%;{data.AvgHoursToDecide?.ToString("F2", CultureInfo.InvariantCulture) ?? "—"} horas");
        }

        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
