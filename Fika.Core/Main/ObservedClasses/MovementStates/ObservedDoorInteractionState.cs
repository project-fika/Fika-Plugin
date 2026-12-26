using System;
using EFT;
using EFT.Interactive;
using Il2CppInterop.Runtime.Injection;
using Fika.Core.Main.Utils;

namespace Fika.Core.Main.ObservedClasses.MovementStates;

public class ObservedDoorInteractionState : DoorInteractState
{
    public ObservedDoorInteractionState(IntPtr pointer) : base(pointer)
    {
    }

    public ObservedDoorInteractionState(MovementContext movementContext) : base(ClassInjector.DerivedConstructorPointer<ObservedDoorInteractionState>())
    {
        ClassInjector.DerivedConstructorBody(this);
        ClassInjector.InvokeBaseConstructor<DoorInteractState>(this, movementContext);
    }

    public override void Enter(bool isFromSameState)
    {
        MovementContext.RestoreDefaultAlignment(1f);
        base.Enter(isFromSameState);
    }

    /// <summary>
    /// Only the packet works the object, see <see cref="Players.ObservedPlayer.ExecuteInteraction"/>. The animation may be interrupted
    /// here and not where the player is, or the other way round
    /// </summary>
    public override void ExecuteInteraction()
    {
        // Do nothing
    }
}
