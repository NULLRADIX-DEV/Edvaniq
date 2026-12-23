using Microsoft.Extensions.AI;

namespace Edvaniq.Services.Content.IntegrationTests;

// Deletes something, as the user would, while the AI works on the first prompt of the task.
internal sealed class DeletingChatClient(IChatClient inner, string task, Func<Task> delete) : DelegatingChatClient(inner)
{
    private bool deleted;

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        if (!deleted && list[0].Text.StartsWith(task, StringComparison.Ordinal))
        {
            deleted = true;
            await delete();
        }

        return await base.GetResponseAsync(list, options, cancellationToken);
    }
}