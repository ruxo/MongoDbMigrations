namespace MongoDBMigrations;

public static class StepErrors
{
    public const string NotReversibleCode = "migration.not_reversible";
    public const string DriftCode = "migration.drift";
    public const string RegistrationCode = "migration.registration";

    public static ErrorInfo NotReversible(string stepName)
        => ErrorInfo.New(NotReversibleCode, $"Step '{stepName}' is not reversible.");

    public static ErrorInfo Drift(string env, long expected, long actual)
        => ErrorInfo.New(DriftCode, $"Environment '{env}' is at checkpoint {actual}, expected {expected}.");

    public static ErrorInfo Registration(string message)
        => ErrorInfo.New(RegistrationCode, message);

    public const string NotEmptyCode = "migration.not_empty";

    public static ErrorInfo NotEmpty(string env, long current)
        => ErrorInfo.New(NotEmptyCode, $"Environment '{env}' is already initialized at checkpoint {current}; use 'apply', not 'new'.");

    public const string RollbackBlockedCode = "migration.rollback_blocked";
    public const string RollbackNeedsConfirmCode = "migration.rollback_needs_confirm";

    public static ErrorInfo RollbackBlocked(string report) => ErrorInfo.New(RollbackBlockedCode, report);
    public static ErrorInfo RollbackNeedsConfirm(string report) => ErrorInfo.New(RollbackNeedsConfirmCode, report);
}
