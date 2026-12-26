namespace Edvaniq.BuildingBlocks.Web;

public sealed class WarmUpOptions
{
    public const string Section = "WarmUp";

    public bool Enabled { get; set; } = true;

    public TimeSpan Limit { get; set; } = TimeSpan.FromSeconds(20);

    // What the keys get on top once the queries are through.
    public TimeSpan KeysGrace { get; set; } = TimeSpan.FromSeconds(5);
}