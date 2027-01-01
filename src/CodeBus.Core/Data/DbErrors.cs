using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Microsoft.Data.SqlClient;

namespace CodeBus.Core.Data;

/// <summary>
/// تمييز أخطاء قاعدة البيانات التي تهمنا: خرق قيد فريد (حجز مزدوج) أو تزاحم مؤقت يستحق إعادة المحاولة.
/// يعمل مع SQLite وSQL Server وPostgreSQL.
/// </summary>
public static class DbErrors
{
    public static bool IsUniqueViolation(Exception? ex)
    {
        foreach (var e in Flatten(ex))
        {
            switch (e)
            {
                case SqliteException s when s.SqliteErrorCode == 19:
                    return true;
                case SqlException sql when sql.Number is 2601 or 2627:
                    return true;
                case PostgresException pg when pg.SqlState == "23505":
                    return true;
            }
        }
        return false;
    }

    public static bool IsTransientLock(Exception? ex)
    {
        foreach (var e in Flatten(ex))
        {
            switch (e)
            {
                case SqliteException s when s.SqliteErrorCode is 5 or 6:
                    return true;
                case SqlException sql when sql.Number is 1205 or 1222:
                    return true;
                case PostgresException pg when pg.SqlState is "40001" or "40P01":
                    return true;
            }
        }
        return false;
    }

    private static IEnumerable<Exception> Flatten(Exception? ex)
    {
        while (ex != null)
        {
            yield return ex;
            if (ex is DbUpdateException { InnerException: not null } dbue)
            {
                ex = dbue.InnerException;
                continue;
            }
            ex = ex.InnerException;
        }
    }
}
