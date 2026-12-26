using System.Linq.Expressions;

using Edvaniq.BuildingBlocks.Domain;
using Edvaniq.BuildingBlocks.Messaging;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Edvaniq.BuildingBlocks.Infrastructure.Export;

// What a service exports of a user, see docs/service-internals.md#daten-eines-nutzers-exportieren.
public abstract class ExportPlan
{
    private const string PromptVersion = "PromptVersion";

    private static readonly string[] SecretEndings = ["Password", "Hash", "Token", "Secret"];

    private readonly Dictionary<Type, string> titles = [];
    private readonly Dictionary<Type, Func<string, LambdaExpression>> filters = [];
    private readonly Dictionary<Type, string> leftOut = [];
    private readonly Dictionary<(Type Entity, string Column), string> leftOutColumns = [];
    private readonly Dictionary<(Type Entity, string Column), Func<object, bool>> aiText = [];
    private readonly Dictionary<Type, string> withoutAiText = [];

    protected ExportPlan()
    {
        LeaveOut<OutboxMessage>("events on their way, copies of data the services export themselves");
        LeaveOut<InboxMessage>("ids of handled events, nothing of a user");
        LeaveOut<DeletedUser>("only the hash of a user who is gone");
    }

    // The German heading of a table.
    protected void Table<TEntity>(string title) where TEntity : class, IOwnedByUser => titles.Add(typeof(TEntity), title);

    // A table without an OwnerId, with the condition that finds the rows of a user.
    protected void Table<TEntity>(string title, Func<string, Expression<Func<TEntity, bool>>> ofUser) where TEntity : class
    {
        titles.Add(typeof(TEntity), title);
        filters.Add(typeof(TEntity), ofUser);
    }

    protected void LeaveOut<TEntity>(string reason) where TEntity : class => leftOut.Add(typeof(TEntity), reason);

    protected void LeaveOutColumn<TEntity>(string column, string reason) where TEntity : class =>
        leftOutColumns.Add((typeof(TEntity), column), reason);

    // The columns the AI wrote, so the export can mark them
    protected void AiText<TEntity>(params string[] columns) where TEntity : class => AiTextWhere<TEntity>(_ => true, columns);

    protected void AiTextWhere<TEntity>(Func<TEntity, bool> fromAi, params string[] columns) where TEntity : class
    {
        foreach (var column in columns)
        {
            aiText.Add((typeof(TEntity), column), row => fromAi((TEntity)row));
        }
    }

    protected void NoAiText<TEntity>(string reason) where TEntity : class => withoutAiText.Add(typeof(TEntity), reason);

    // What a new table or column still needs here, for the architecture tests.
    public IEnumerable<string> Gaps(IModel model)
    {
        var types = model.GetEntityTypes().ToList();
        foreach (var type in types.Where(type => !IsLeftOut(type.ClrType)))
        {
            if (Covering(titles.Keys, type.ClrType) is null)
            {
                yield return $"{type.ClrType.Name} is neither exported nor left out with a reason";
                continue;
            }

            if (type.IsOwned() || type.HasSharedClrType || type.GetComplexProperties().Any())
            {
                yield return $"{type.ClrType.Name} has a shape the export can't read yet";
            }

            if (type.FindProperty(PromptVersion) is not null && Covering(aiText.Keys.Select(key => key.Entity).Concat(withoutAiText.Keys), type.ClrType) is null)
            {
                yield return $"{type.ClrType.Name} has a {PromptVersion}, name its columns with text of the AI or say why it has none";
            }

            foreach (var column in type.GetProperties().Where(column => !IsLeftOut(type.ClrType, column.Name)))
            {
                if (column.IsShadowProperty())
                {
                    yield return $"{type.ClrType.Name}.{column.Name} is a shadow property, the export can't read it";
                }
                else if (SecretEndings.Any(ending => column.Name.EndsWith(ending, StringComparison.OrdinalIgnoreCase)))
                {
                    yield return $"{type.ClrType.Name}.{column.Name} looks like a secret, leave it out with a reason";
                }
            }
        }

        foreach (var type in titles.Keys.Concat(leftOut.Keys).Concat(withoutAiText.Keys).Where(type => types.All(entity => entity.ClrType != type)))
        {
            yield return $"{type.Name} is no table any more";
        }

        foreach (var (entity, column) in leftOutColumns.Keys.Concat(aiText.Keys).Where(key => types.FirstOrDefault(type => type.ClrType == key.Entity)?.FindProperty(key.Column) is null))
        {
            yield return $"{entity.Name}.{column} is no column any more";
        }
    }

    // An owned table without a heading is still exported, under its own name.
    internal IEnumerable<ExportTable> Tables(IModel model) =>
        UserDataRemover<ServiceDbContext>.OwnedTypes(model).Concat(filters.Keys)
            .Where(type => !leftOut.ContainsKey(type))
            .Select(type => new ExportTable(type, titles.GetValueOrDefault(type, type.Name)))
            .OrderBy(table => table.Name, StringComparer.Ordinal);

    // Every filter off, a hidden row is the user's too.
    internal IQueryable<TEntity> RowsOf<TEntity>(DbContext db, string userId) where TEntity : class
    {
        var ofUser = filters.TryGetValue(typeof(TEntity), out var filter)
            ? (Expression<Func<TEntity, bool>>)filter(userId)
            : entity => EF.Property<string>(entity, nameof(IOwnedByUser.OwnerId)) == userId;
        return db.Set<TEntity>().IgnoreQueryFilters().AsNoTracking().Where(ofUser);
    }

    internal IEnumerable<IProperty> Columns(IEntityType type) =>
        type.GetProperties().Where(column => !column.IsShadowProperty() && !IsLeftOut(type.ClrType, column.Name));

    // An empty column holds nothing of anybody
    internal bool IsAiText(object row, string column, object? value) =>
        value is not (null or "") && aiText.Any(entry => entry.Key.Column == column && entry.Key.Entity.IsInstanceOfType(row) && entry.Value(row));

    private bool IsLeftOut(Type type) => Covering(leftOut.Keys, type) is not null;

    private bool IsLeftOut(Type type, string column) =>
        leftOutColumns.Keys.Any(key => key.Column == column && key.Entity.IsAssignableFrom(type));

    // A derived type goes with its base.
    private static Type? Covering(IEnumerable<Type> listed, Type type) => listed.FirstOrDefault(entry => entry.IsAssignableFrom(type));
}

internal sealed record ExportTable(Type Entity, string Title)
{
    public string Name => Entity.Name;
}