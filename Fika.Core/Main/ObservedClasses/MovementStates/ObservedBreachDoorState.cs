using System;
using EFT;
using EFT.Interactive;
using Il2CppInterop.Runtime.Injection;
using Fika.Core.Main.Utils;

namespace Fika.Core.Main.ObservedClasses.MovementStates;

public class ObservedBreachDoorState : BreachDoorState
{
    public ObservedBreachDoorState(IntPtr pointer) : base(pointer)
    {
    }

    public ObservedBreachDoorState(MovementContext movementContext) : base(ClassInjector.DerivedConstructorPointer<ObservedBreachDoorState>())
    {
        ClassInjector.DerivedConstructorBody(this);
        ClassInjector.InvokeBaseConstructor<BreachDoorState>(this, movementContext);
    }

    public override void ManualAnimatorMoveUpdate(float deltaTime)
    {
        if (NormalizedTime > 0.15f)
        {
            ProcessAnimatorMovement(deltaTime);
        }
        if (NormalizedTime < KickTime)
        {
            return;
        }
        if (_hit)
        {
            return;
        }
        _hit = true;
        // The packet kicks it open, see ObservedPlayer.ExecuteInteraction
        if (!MovementContext.NextBreachResult)
        {
            _door.FailBreach(MovementContext.TransformPosition);
        }
        MovementContext.OnBreach();
    }
}
