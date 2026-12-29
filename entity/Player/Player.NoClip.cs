using Godot;

public partial class Player
{
    public bool NoClip { get; private set; }
    private (uint Layer, uint Mask, uint CameraMask, bool Gravity) _beforeFlight;

    internal void SetNoClip(bool enabled)
    {
        if (NoClip == enabled || (enabled && AwaitingRespawn)) return;
        var arm = _camera.GetParent<SpringArm3D>();
        if (enabled)
        {
            _beforeFlight = (CollisionLayer, CollisionMask, arm.CollisionMask, ApplyGravity);
            CollisionLayer = CollisionMask = arm.CollisionMask = 0;
            ApplyGravity = false;
        }
        else
        {
            (CollisionLayer, CollisionMask, arm.CollisionMask, ApplyGravity) = _beforeFlight;
        }
        NoClip = enabled;
        Velocity = Vector3.Zero;
        CancelDash();
    }

    private void Fly(Vector3 direction)
    {
        direction.Y = (playerInputComponent.JumpHeld ? 1 : 0) - (playerInputComponent.Crouching ? 1 : 0);
        bool running = playerInputComponent.Running;
        Velocity = direction.Normalized() * Speed * (running ? RunMultiplier : 1f);
        MoveAndSlide();
        States.UpdateMotion(false, !direction.IsZeroApprox(), false, running);
        PlayIdle();
    }
}
