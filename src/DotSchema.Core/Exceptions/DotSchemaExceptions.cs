namespace DotSchema.Core.Exceptions;

public class DotSchemaException : Exception
{
    public int ExitCode { get; }

    public DotSchemaException(string message, int exitCode = 1, Exception? innerException = null)
        : base(message, innerException)
    {
        ExitCode = exitCode;
    }
}

public sealed class ChangeLogParseException : DotSchemaException
{
    public string? FilePath { get; }
    public int? LineNumber { get; }

    public ChangeLogParseException(
        string message,
        string? filePath = null,
        int? lineNumber = null,
        Exception? innerException = null)
        : base(FormatMessage(message, filePath, lineNumber), exitCode: 1, innerException)
    {
        FilePath = filePath;
        LineNumber = lineNumber;
    }

    private static string FormatMessage(string message, string? filePath, int? lineNumber)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            return message;
        }

        return lineNumber.HasValue
            ? $"{filePath}({lineNumber.Value}): {message}"
            : $"{filePath}: {message}";
    }
}

public class ValidationFailedException : DotSchemaException
{
    public IReadOnlyList<string> Errors { get; }

    public ValidationFailedException(string message, IReadOnlyList<string>? errors = null, Exception? innerException = null)
        : base(message, exitCode: 1, innerException)
    {
        Errors = errors ?? [message];
    }
}

public sealed class ChecksumValidationException : ValidationFailedException
{
    public string ChangeSetKey { get; }
    public string? StoredChecksum { get; }
    public string ComputedChecksum { get; }

    public ChecksumValidationException(string changeSetKey, string? storedChecksum, string computedChecksum)
        : base(
            $"Checksum validation failed for changeset '{changeSetKey}': stored '{storedChecksum ?? "<null>"}' does not match computed '{computedChecksum}'.",
            [$"{changeSetKey}: was {storedChecksum ?? "<null>"}, but is now {computedChecksum}"])
    {
        ChangeSetKey = changeSetKey;
        StoredChecksum = storedChecksum;
        ComputedChecksum = computedChecksum;
    }
}

public sealed class PreconditionFailedException : DotSchemaException
{
    public string? PreconditionName { get; }
    public string? CustomMessage { get; }

    public PreconditionFailedException(string message, string? preconditionName = null, string? customMessage = null)
        : base(string.IsNullOrWhiteSpace(customMessage) ? message : customMessage, exitCode: 1)
    {
        PreconditionName = preconditionName;
        CustomMessage = customMessage;
    }
}

public sealed class PreconditionErrorException : DotSchemaException
{
    public string? PreconditionName { get; }
    public string? CustomMessage { get; }

    public PreconditionErrorException(
        string message,
        string? preconditionName = null,
        string? customMessage = null,
        Exception? innerException = null)
        : base(string.IsNullOrWhiteSpace(customMessage) ? message : customMessage, exitCode: 1, innerException)
    {
        PreconditionName = preconditionName;
        CustomMessage = customMessage;
    }
}

public sealed class LockException : DotSchemaException
{
    public string? LockedBy { get; }
    public DateTimeOffset? LockGranted { get; }

    public LockException(string message, string? lockedBy = null, DateTimeOffset? lockGranted = null, Exception? innerException = null)
        : base(message, exitCode: 1, innerException)
    {
        LockedBy = lockedBy;
        LockGranted = lockGranted;
    }
}

public sealed class RollbackImpossibleException : DotSchemaException
{
    public string ChangeSetKey { get; }

    public RollbackImpossibleException(string changeSetKey, string? reason = null)
        : base(
            string.IsNullOrWhiteSpace(reason)
                ? $"Rollback is not possible for changeset '{changeSetKey}' because it has no explicit rollback and cannot be auto-rolled back."
                : $"Rollback is not possible for changeset '{changeSetKey}': {reason}",
            exitCode: 1)
    {
        ChangeSetKey = changeSetKey;
    }
}

public sealed class DatabaseExecutionException : DotSchemaException
{
    public string? FailedSql { get; }
    public string? ChangeSetKey { get; }

    public DatabaseExecutionException(
        string message,
        string? failedSql = null,
        string? changeSetKey = null,
        Exception? innerException = null)
        : base(message, exitCode: 1, innerException)
    {
        FailedSql = failedSql;
        ChangeSetKey = changeSetKey;
    }
}

public sealed class ConfigurationException : DotSchemaException
{
    public ConfigurationException(string message, Exception? innerException = null)
        : base(message, exitCode: 1, innerException)
    {
    }
}
