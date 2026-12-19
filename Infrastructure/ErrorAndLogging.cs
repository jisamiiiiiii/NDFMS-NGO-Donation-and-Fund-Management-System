using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NDFMS.Services;
using System.IO;
using System.Reflection;

namespace NDFMS.Infrastructure;

public enum ErrorCategory
{
    Validation,
    Authorization,
    Database,
    Network,
    Synchronization,
    Concurrency,
    Backup,
    BusinessRule,
    System
}

/// <summary>
/// Technical application logger kept strictly separate from user-facing financial AuditLogs.
/// </summary>
public static class AppLogger
{
    static readonly object _gate = new();

    public static string LogFolder
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NDFMS", "Logs");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string LogFilePath => Path.Combine(LogFolder, "ndfms_app.log");

    public static void Info(string component, string message)
        => WriteLine("INFO", component, message);

    public static void Warn(string component, string message)
        => WriteLine("WARN", component, message);

    public static void Error(string component, Exception ex, ErrorCategory category, string? operation = null)
    {
        var inner = ex.InnerException != null ? $" | Inner={ex.InnerException.GetType().Name}: {SanitizeForLog(ex.InnerException.Message)}" : "";
        WriteLine("ERROR", component,
            $"Category={category} Op={operation ?? "-"} Ex={ex.GetType().Name}: {SanitizeForLog(ex.Message)}{inner}");
    }

    static string SanitizeForLog(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "-";
        // Redact any password segments that could appear in malformed connection messages
        return System.Text.RegularExpressions.Regex.Replace(text, @"(Password|Pwd)\s*=\s*[^;]+", "$1=***", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    static void WriteLine(string level, string component, string message)
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > 2 * 1024 * 1024)
                {
                    var prev = Path.Combine(LogFolder, "ndfms_app.prev.log");
                    File.Copy(LogFilePath, prev, overwrite: true);
                    File.WriteAllText(LogFilePath, string.Empty);
                }
                File.AppendAllText(LogFilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [{component}] {message}{Environment.NewLine}");
            }
            catch { }
        }
    }
}

/// <summary>
/// Centralized exception classifier & sanitizer across Views, Controllers, Services, Sync, and Backup.
/// Ensures internal DB credentials, server details, SQL text, and stack traces never reach end users.
/// </summary>
public static class ErrorHandler
{
    public static Exception Unwrap(Exception ex)
    {
        while (true)
        {
            if (ex is TargetInvocationException tie && tie.InnerException != null) ex = tie.InnerException;
            else if (ex is AggregateException ae && ae.InnerExceptions.Count > 0) ex = ae.InnerExceptions[0];
            else break;
        }
        return ex;
    }

    public static ErrorCategory Categorize(Exception ex)
    {
        ex = Unwrap(ex);
        return ex switch
        {
            UnauthorizedAccessException => ErrorCategory.Authorization,
            BusinessException b when b.Message.Contains("Record Changed", StringComparison.OrdinalIgnoreCase)
                || b.Message.Contains("concurrency", StringComparison.OrdinalIgnoreCase) => ErrorCategory.Concurrency,
            BusinessException b when b.Message.Contains("Backup", StringComparison.OrdinalIgnoreCase)
                || b.Message.Contains("restore", StringComparison.OrdinalIgnoreCase) => ErrorCategory.Backup,
            BusinessException b when b.Message.Contains("required", StringComparison.OrdinalIgnoreCase)
                || b.Message.Contains("valid", StringComparison.OrdinalIgnoreCase)
                || b.Message.Contains("must be", StringComparison.OrdinalIgnoreCase) => ErrorCategory.Validation,
            BusinessException => ErrorCategory.BusinessRule,
            FormatException or ArgumentException => ErrorCategory.Validation,
            SqlException sqlex when sqlex.Number is -2 or 53 or 40 or 11001 => ErrorCategory.Network,
            SqlException => ErrorCategory.Database,
            SqliteException => ErrorCategory.Database,
            DbUpdateConcurrencyException => ErrorCategory.Concurrency,
            DbUpdateException => ErrorCategory.Database,
            IOException => ErrorCategory.Backup,
            _ => ErrorCategory.System
        };
    }

    public static string ToUserMessage(Exception ex, string component = "NDFMS", bool log = true)
    {
        ex = Unwrap(ex);
        var category = Categorize(ex);
        if (log) AppLogger.Error(component, ex, category, component);

        return ex switch
        {
            BusinessException or UnauthorizedAccessException => ex.Message,
            FormatException => "Please enter a valid number or date in the highlighted format.",
            IOException => "The selected file cannot be accessed right now because it is in use or read-only.",
            SqlException sqlex => sqlex.Number switch
            {
                -2 => "Cloud database timed out. Your data remains safe locally; please retry shortly.",
                53 or 40 or 11001 => "Could not reach the cloud database server. Permitted offline work remains saved locally and will sync later.",
                18456 => "Cloud database authentication failed. Please contact your System Administrator.",
                2627 or 2601 => "A duplicate reference code or record already exists. Refresh the screen and verify the entry.",
                547 => "This record cannot be modified because linked financial records depend on it.",
                _ => "A cloud database error occurred while processing your request. Local records were protected."
            },
            SqliteException sqle => sqle.SqliteErrorCode switch
            {
                5 or 6 => "The local database is temporarily busy. Please wait a moment and try again.",
                19 => "A record with this unique reference, code, or name already exists.",
                26 => "The selected file is not a valid local database or backup archive.",
                _ => "A local database storage error occurred. No partial financial changes were saved."
            },
            DbUpdateConcurrencyException => "Record Changed: Another action modified this item. Please refresh before saving.",
            DbUpdateException dbe when dbe.InnerException != null => ToUserMessage(dbe.InnerException, component, log: false),
            DbUpdateException => "Database validation prevented saving an inconsistent record.",
            InvalidOperationException ioe when ioe.Message.Contains("binding", StringComparison.OrdinalIgnoreCase)
                => $"Display error prevented a screen issue: {ioe.Message}",
            _ => "An unexpected application error occurred. Technical details have been logged safely; no data was lost."
        };
    }
}
