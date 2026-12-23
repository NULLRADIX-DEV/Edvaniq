namespace Edvaniq.BuildingBlocks.Application;

// Only for the operator's export command, no request may use it.
public interface IUserDataExport
{
    // Writes a ZIP. If it throws, what it wrote so far is no valid one.
    void Write(string userId, Stream output);
}