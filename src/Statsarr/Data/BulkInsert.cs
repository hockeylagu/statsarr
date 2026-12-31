using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Statsarr.Data;

public static class BulkInsert
{
    /// <summary>Inserts many rows with one prepared command, in the transaction of <paramref name="db"/>. Entity Framework takes several times as long.</summary>
    public static async Task BulkInsertAsync<T>(this AppDbContext db, IEnumerable<T> rows, CancellationToken ct = default) where T : class
    {
        var type = db.Model.FindEntityType(typeof(T))!;
        using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        var columns = type.GetProperties().Select((property, i) =>
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = $"$p{i}";
            command.Parameters.Add(parameter);
            return (Name: property.GetColumnName(), Get: property.GetGetter(), Convert: property.GetTypeMapping().Converter?.ConvertToProvider, Parameter: parameter);
        }).ToList();
        command.CommandText = $"""
            INSERT INTO "{type.GetTableName()}" ({string.Join(", ", columns.Select(c => $"\"{c.Name}\""))})
            VALUES ({string.Join(", ", columns.Select(c => c.Parameter.ParameterName))})
            """;
        foreach (var row in rows)
        {
            foreach (var (_, get, convert, parameter) in columns)
            {
                var value = get.GetClrValue(row);
                parameter.Value = (value == null || convert == null ? value : convert(value)) ?? DBNull.Value;
            }
            await command.ExecuteNonQueryAsync(ct);
        }
    }
}
