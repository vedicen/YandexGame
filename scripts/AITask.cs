
using Godot;

public class AITask
{
    public PhysicsBody3D Target { get; }
    public TaskData Data { get; }

    public AITask(PhysicsBody3D target, TaskData data)
    {
        Target = target;
        Data = data;
    }
}
