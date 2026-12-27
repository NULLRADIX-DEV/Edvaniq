namespace Edvaniq.ArchitectureTests;

public class LockingReadTests
{
    [Fact]
    public void LockingReads_AreBuffered_OrReadOneRow() =>
        Assert.Equal(LockingReadRule.Allowed.Order(StringComparer.Ordinal), LockingReadRule.Unbuffered(Repository.Root));

    [Theory]
    [InlineData("""db.Cards.FromSql($"SELECT * FROM Cards WHERE OwnerId = {owner} FOR UPDATE");""", "Cards.cs Cards")]
    [InlineData("db.Cards.FromSql($\"\"\"\n    SELECT * FROM `Cards`\n    WHERE OwnerId = {owner}\n    FOR SHARE\n    \"\"\");", "Cards.cs Cards")]
    [InlineData("""db.Cards.FromSql($"SELECT SQL_BUFFER_RESULT * FROM Cards WHERE OwnerId = {owner} FOR UPDATE");""", null)]
    [InlineData("""db.Cards.FromSql($"SELECT * FROM Cards WHERE OwnerId = {owner}");""", null)]
    [InlineData("// SELECT * FROM Cards FOR UPDATE", null)]
    public void UnbufferedRead_IsFound(string line, string? found)
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src"));
            File.WriteAllText(Path.Combine(root, "src", "Cards.cs"), line);

            Assert.Equal(found is null ? [] : [found], LockingReadRule.Unbuffered(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}