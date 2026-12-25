namespace Edvaniq.Client.UI.Shell;

// Carries the shape from a page to the drawing in the shell.
public sealed class ThreadBoard
{
    private object? owner;

    public event Action? Changed;

    public ThreadShape? Shape { get; private set; }

    public void Show(object page, ThreadShape? shape)
    {
        owner = page;
        Set(shape);
    }

    // The next page shows its shape before the old one is gone.
    public void Leave(object page)
    {
        if (ReferenceEquals(owner, page))
        {
            owner = null;
            Set(null);
        }
    }

    private void Set(ThreadShape? shape)
    {
        if (Shape != shape)
        {
            Shape = shape;
            Changed?.Invoke();
        }
    }
}
