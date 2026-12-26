namespace Edvaniq.Services.Planning.Domain;

// The block "Jetzt lernen" goes on with (docs/spec/acceptance.md A61, #407).
public static class NextBlock
{
    // the running block, then one broken off, then an untouched one, null once nothing is open
    public static DayBlock? Of(IReadOnlyList<DayBlock> blocks, IReadOnlySet<Guid> startedBlockIds, Guid? runningBlockId = null)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(startedBlockIds);

        return blocks.FirstOrDefault(block => !block.Done && block.Id == runningBlockId)
            ?? blocks.FirstOrDefault(block => !block.Done && startedBlockIds.Contains(block.Id))
            ?? blocks.FirstOrDefault(block => !block.Done);
    }
}