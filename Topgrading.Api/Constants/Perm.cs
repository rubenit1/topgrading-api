namespace Topgrading.Api.Constants;

public static class Perm
{
    // Candidates
    public const string CandidateRead          = "CANDIDATE_READ";
    public const string CandidateCreate        = "CANDIDATE_CREATE";
    public const string CandidateUpdate        = "CANDIDATE_UPDATE";
    public const string CandidateDelete        = "CANDIDATE_DELETE";

    // Vacancies & Applications
    public const string VacancyRead            = "VACANCY_READ";
    public const string VacancyCreate          = "VACANCY_CREATE";
    public const string VacancyUpdate          = "VACANCY_UPDATE";
    public const string VacancyDelete          = "VACANCY_DELETE";
    public const string ApplicationRead        = "APPLICATION_READ";
    public const string ApplicationStageUpdate = "APPLICATION_STAGE_UPDATE";
    public const string ApplicationEnrol       = "APPLICATION_ENROL";

    // Evaluations & Reports
    public const string EvaluationRead         = "EVALUATION_READ";
    public const string EvaluationSave         = "EVALUATION_SAVE";
    public const string SnapshotRead           = "SNAPSHOT_READ";
    public const string ReportRead             = "REPORT_READ";

    // Catalogs
    public const string CatalogRead            = "CATALOG_READ";
    public const string ClientManage           = "CLIENT_MANAGE";
    public const string CatalogManage          = "CATALOG_MANAGE";

    // Users & Security
    public const string UserRead               = "USER_READ";
    public const string UserManage             = "USER_MANAGE";
    public const string PermissionManage       = "PERMISSION_MANAGE";
}
