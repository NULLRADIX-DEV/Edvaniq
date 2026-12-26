namespace Edvaniq.Client.UI.Shell;

// Carries the shape from a page to the drawing in the shell.
public sealed class ThreadBoard
{
    private readonly List<(object Page, ThreadShape? Shape)> shown = [];

    public event Action? Changed;

    public ThreadShape? Shape { get; private set; }

    public void Show(object page, ThreadShape? shape)
    {
        var at = shown.FindIndex(entry => ReferenceEquals(entry.Page, page));
        if (at < 0)
        {
            shown.Add((page, shape));
        }
        else
        {
            shown[at] = (page, shape);
        }

        Update();
    }

    // The next page shows its shape before the old one is gone.
    public void Leave(object page)
    {
        shown.RemoveAll(entry => ReferenceEquals(entry.Page, page));
        Update();
    }

    // The latest wins, a question in a session over the session itself.
    private void Update()
    {
        var shape = shown.LastOrDefault(entry => entry.Shape is not null).Shape;
        if (Shape != shape)
        {
            Shape = shape;
            Changed?.Invoke();
        }
    }
}
