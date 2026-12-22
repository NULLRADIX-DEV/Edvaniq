using System.Globalization;
using System.Reflection;

using Edvaniq.BuildingBlocks.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.EventFlowTests;

// Every row of a user with all its values, per service.
internal static class OwnedData
{
    public static Dictionary<string, List<string>> Of(FlowServices services, string user) => new()
    {
        ["planning"] = services.QueryPlanning(db => RowsIn(db, user)),
        ["content"] = services.QueryContent(db => RowsIn(db, user)),
        ["knowledge"] = services.QueryKnowledge(db => RowsIn(db, user)),
        ["assessment"] = services.QueryAssessment(db => RowsIn(db, user)),
        ["learningengine"] = services.QueryLearningEngine(db => RowsIn(db, user)),
        ["flashcards"] = services.QueryFlashcards(db => RowsIn(db, user)),
    };

    private static List<string> RowsIn(DbContext db, string user) =>
        [.. db.Model.GetEntityTypes()
            .Select(entity => entity.ClrType)
            .Where(typeof(IOwnedByUser).IsAssignableFrom)
            .SelectMany(type => (List<string>)typeof(OwnedData)
                .GetMethod(nameof(Rows), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(type)
                .Invoke(null, [db, user])!)
            .Order(StringComparer.Ordinal)];

    private static List<string> Rows<T>(DbContext db, string user) where T : class, IOwnedByUser =>
        [.. db.Set<T>().IgnoreQueryFilters().Where(row => row.OwnerId == user).AsEnumerable()
            .Select(row => $"{typeof(T).Name}: {string.Join(", ", db.Entry(row).Properties.Select(property =>
                $"{property.Metadata.Name}={Stored(property.Metadata.GetTypeMapping().Converter?.ConvertToProvider(property.CurrentValue) ?? property.CurrentValue)}"))}")];

    private static string? Stored(object? value) =>
        value is byte[] bytes ? Convert.ToHexString(bytes) : Convert.ToString(value, CultureInfo.InvariantCulture);
}