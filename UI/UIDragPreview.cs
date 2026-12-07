using Godot;

public static class UIDragPreview
{
    private static readonly PackedScene Scene =
        GD.Load<PackedScene>("res://UI/DragPreview.tscn");

    public static Label Create(string text)
    {
        if (Scene == null)
        {
            GD.PushError("Could not load res://UI/DragPreview.tscn.");
            return null;
        }

        Label preview = Scene.Instantiate<Label>();
        if (preview == null)
        {
            GD.PushError("Could not instantiate res://UI/DragPreview.tscn as a Label.");
            return null;
        }

        preview.Text = text;
        return preview;
    }
}
