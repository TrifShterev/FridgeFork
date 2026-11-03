using Microsoft.Data.SqlClient;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>SQL Server error numbers the stores translate, and how to read one off an EF Core exception.</summary>
internal static class SqlErrors
{
    public const int UniqueIndexViolation = 2601;
    public const int UniqueConstraintViolation = 2627;
    public const int ForeignKeyViolation = 547;

    /// <summary>The SQL Server error number of <paramref name="ex"/> or of its direct inner exception; null when neither is a <see cref="SqlException"/>.</summary>
    public static int? Number(Exception ex) =>
        ex switch
        {
            SqlException sql => sql.Number,
            _ => ex.InnerException is SqlException inner ? inner.Number : null,
        };
}
