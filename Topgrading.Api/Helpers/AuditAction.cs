namespace Topgrading.Api.Helpers;

/// <summary>
/// Values written to <c>audit_event.action</c>. Constants, not literals: a typo in a string
/// would produce an event nobody ever queries, and tests assert against these names.
/// </summary>
public static class AuditAction
{
    public const string LoginOk                = "LOGIN_OK";
    public const string LoginFailed            = "LOGIN_FAILED";
    public const string Refresh                = "REFRESH";
    public const string RefreshReuseDetected   = "REFRESH_REUSE_DETECTED";
    public const string Logout                 = "LOGOUT";
    public const string PasswordChanged        = "PASSWORD_CHANGED";
    public const string PasswordResetRequested = "PASSWORD_RESET_REQUESTED";
    public const string PasswordResetCompleted = "PASSWORD_RESET_COMPLETED";
    public const string PasswordResetByAdmin   = "PASSWORD_RESET_BY_ADMIN";
    public const string UserCreated            = "USER_CREATED";
    public const string UserUpdated            = "USER_UPDATED";
    public const string UserDeactivated        = "USER_DEACTIVATED";
    public const string CompetencyCreated      = "COMPETENCY_CREATED";
    public const string CompetencyUpdated      = "COMPETENCY_UPDATED";
    public const string CompetencyDeactivated  = "COMPETENCY_DEACTIVATED";
    public const string CompetencyReactivated  = "COMPETENCY_REACTIVATED";
    public const string QuestionCreated        = "QUESTION_CREATED";
    public const string QuestionUpdated        = "QUESTION_UPDATED";
    public const string QuestionDeactivated    = "QUESTION_DEACTIVATED";
    public const string TemplateUpdated        = "TEMPLATE_UPDATED";
    public const string TemplateCompetenciesSet = "TEMPLATE_COMPETENCIES_SET";
    public const string ClientCreated          = "CLIENT_CREATED";
    public const string ClientUpdated          = "CLIENT_UPDATED";
    public const string ClientDeactivated      = "CLIENT_DEACTIVATED";
    public const string ClientReactivated      = "CLIENT_REACTIVATED";
    public const string VacancyCreated         = "VACANCY_CREATED";
    public const string VacancyUpdated         = "VACANCY_UPDATED";
    public const string VacancyClosed          = "VACANCY_CLOSED";
    public const string VacancyReopened        = "VACANCY_REOPENED";
    public const string VacancyDeactivated     = "VACANCY_DEACTIVATED";
    public const string VacancyCompetenciesSet = "VACANCY_COMPETENCIES_SET";
    public const string VacancyCultureQuestionsSet = "VACANCY_CULTURE_QUESTIONS_SET";
    public const string CandidateSearched      = "CANDIDATE_SEARCHED";
    public const string CandidateCreated       = "CANDIDATE_CREATED";
    public const string CandidateEnrolled      = "CANDIDATE_ENROLLED";
    public const string CredentialsResent      = "CREDENTIALS_RESENT";
    public const string CandidateViewed        = "CANDIDATE_VIEWED";
    public const string CandidateEmailChanged  = "CANDIDATE_EMAIL_CHANGED";
    public const string ApplicationViewed      = "APPLICATION_VIEWED";
    public const string ApplicationStatusChanged = "APPLICATION_STATUS_CHANGED";
    public const string FormSubmitted          = "FORM_SUBMITTED";
    public const string InterviewSaved         = "INTERVIEW_SAVED";
    public const string ReferenceCheckSaved    = "REFERENCE_CHECK_SAVED";
    public const string ScoresSaved            = "SCORES_SAVED";
    public const string AnswersSaved           = "ANSWERS_SAVED";
    public const string CultureAnswersSaved    = "CULTURE_ANSWERS_SAVED";
    public const string ExamSaved              = "EXAM_SAVED";
    public const string CandidateAccepted      = "CANDIDATE_ACCEPTED";
    public const string CandidateRejected      = "CANDIDATE_REJECTED";
    public const string CandidatePhotoUploaded = "CANDIDATE_PHOTO_UPLOADED";
    public const string CandidatePhotoDeleted  = "CANDIDATE_PHOTO_DELETED";
    public const string CandidatePhotoViewed   = "CANDIDATE_PHOTO_VIEWED";
    public const string SnapshotGenerated      = "SNAPSHOT_GENERATED";
    public const string UniversityCreated      = "UNIVERSITY_CREATED";
    public const string UniversityUpdated      = "UNIVERSITY_UPDATED";
    public const string UniversityDeactivated  = "UNIVERSITY_DEACTIVATED";
    public const string UniversityReactivated  = "UNIVERSITY_REACTIVATED";
}

/// <summary>
/// Values written to <c>refresh_token.revoked_reason</c>. These mirror literals inside
/// <c>R__fn_auth.sql</c> and <c>R__fn_crud_app_user.sql</c>; changing one side requires the other.
/// </summary>
public static class RevokeReason
{
    public const string Logout          = "LOGOUT";
    public const string Rotated         = "ROTATED";
    public const string ReuseDetected   = "REUSE_DETECTED";
    public const string PasswordChanged = "PASSWORD_CHANGED";
    public const string PasswordReset   = "PASSWORD_RESET";
    public const string RoleChanged     = "ROLE_CHANGED";
    public const string UserDeactivated = "USER_DEACTIVATED";
}

/// <summary>Entity names used in <c>audit_event.entity_name</c>.</summary>
public static class AuditEntity
{
    public const string AppUser            = "app_user";
    public const string Competency         = "competency";
    public const string CompetencyQuestion = "competency_question";
    public const string PositionTemplate   = "position_template";
    public const string Client             = "client";
    public const string Vacancy            = "vacancy";
    public const string Candidate          = "candidate";
    public const string Application        = "application";
    public const string University         = "university";
}
