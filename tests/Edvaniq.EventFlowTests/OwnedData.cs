using System.Globalization;
using System.Reflection;

using Edvaniq.BuildingBlocks.Domain;

using Microsoft.EntityFrameworkCore;

namespace Edvaniq.EventFlowTests;

// Every row of a user with all its values, per service.
internal static class OwnedData
{
    public static Dictionary<string, List<string>> Of(FlowServices services, string user) =>
        InEach(services, db => RowsIn(db, user).Select(row => row.Text).Order(StringComparer.Ordinal).ToList());

    public static List<OwnedRow> RowsOf(FlowServices services, string user) =>
        [.. InEach(services, db => RowsIn(db, user)).SelectMany(service => service.Value.Select(row => row with { Service = service.Key }))];

    // Every table with an owner, also the empty ones
    public static List<(string Service, string Table)> Tables(FlowServices services) =>
        [.. InEach(services, db => OwnedTypes(db).Select(type => type.Name).ToList()).SelectMany(service => service.Value.Select(table => (service.Key, table)))];

    public static Dictionary<string, T> InEach<T>(FlowServices services, Func<DbContext, T> query) => new()
    {
        ["planning"] = services.QueryPlanning(query),
        ["content"] = services.QueryContent(query),
        ["knowledge"] = services.QueryKnowledge(query),
        ["assessment"] = services.QueryAssessment(query),
        ["learningengine"] = services.QueryLearningEngine(query),
        ["flashcards"] = services.QueryFlashcards(query),
    };

    // Rows of any table with the value somewhere in them, for a database without owners
    public static List<OwnedRow> Naming(DbContext db, string value) =>
        [.. db.Model.GetEntityTypes().Where(entity => !entity.IsOwned() && !entity.HasSharedClrType)
            .SelectMany(entity => Read(nameof(All), entity.ClrType, db))
            .Where(row => row.Text.Contains(value, StringComparison.OrdinalIgnoreCase))];

    private static List<OwnedRow> RowsIn(DbContext db, string user) =>
        [.. OwnedTypes(db).SelectMany(type => Read(nameof(Rows), type, db, user))];

    private static IEnumerable<Type> OwnedTypes(DbContext db) =>
        db.Model.GetEntityTypes().Select(entity => entity.ClrType).Where(typeof(IOwnedByUser).IsAssignableFrom);

    private static List<OwnedRow> Read(string method, Type type, params object[] arguments) =>
        (List<OwnedRow>)typeof(OwnedData).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(type)
            .Invoke(null, arguments)!;

    private static List<OwnedRow> Rows<T>(DbContext db, string user) where T : class, IOwnedByUser =>
        [.. db.Set<T>().IgnoreQueryFilters().Where(row => row.OwnerId == user).AsEnumerable().Select(row => RowOf(db, row))];

    private static List<OwnedRow> All<T>(DbContext db) where T : class =>
        [.. db.Set<T>().IgnoreQueryFilters().AsEnumerable().Select(row => RowOf(db, row))];

    private static OwnedRow RowOf<T>(DbContext db, T row) where T : class
    {
        var entry = db.Entry(row);
        var values = entry.Properties.ToDictionary(
            property => property.Metadata.Name,
            property => Stored(property.Metadata.GetTypeMapping().Converter?.ConvertToProvider(property.CurrentValue) ?? property.CurrentValue));
        var key = entry.Metadata.FindPrimaryKey()!.Properties.Select(property => $"{property.Name}={values[property.Name]}");
        return new OwnedRow("", typeof(T).Name, string.Join(", ", key), values);
    }

    private static string? Stored(object? value) =>
        value is byte[] bytes ? Convert.ToHexString(bytes) : Convert.ToString(value, CultureInfo.InvariantCulture);
}

internal sealed record OwnedRow(string Service, string Table, string Key, IReadOnlyDictionary<string, string?> Values)
{
    public string Text { get; } = $"{Table}: {string.Join(", ", Values.Select(value => $"{value.Key}={value.Value}"))}";

    public string Name => $"{Service} {Table} {Key}";
}