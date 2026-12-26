using EFT.Interactive;

namespace Fika.Core.Main.Utils;

/// <summary>
/// Reads and sets the state a <see cref="WorldInteractiveObject"/> rests in
/// </summary>
public static class InteractiveStates
{
    /// <summary>
    /// Host: the state an object rests in
    /// </summary>
    /// <param name="interactiveObject">The object</param>
    /// <param name="abandoned">Nobody can still be working it. One that is locked for an interaction that was interrupted before it
    /// did anything goes back to the state it had, nobody could use it otherwise</param>
    /// <returns>Null while it moves</returns>
    public static (byte State, bool IsBroken)? Get(WorldInteractiveObject interactiveObject, bool abandoned)
    {
        if (interactiveObject == null || !interactiveObject.isActiveAndEnabled)
        {
            return null;
        }

        // A gate or a switch may take longer than that, a keycard door opens on its own
        if (abandoned && interactiveObject.DoorState == EDoorState.Interacting && interactiveObject._interaction != null
            && interactiveObject is (Door and not KeycardDoor) or LootableContainer or Trunk)
        {
            // Does nothing while the object moves or is being unlocked
            interactiveObject.CancelInteraction();
        }

        var state = interactiveObject.DoorState;
        if (!IsResting(state))
        {
            return null;
        }
        return ((byte)state, interactiveObject is Door { IsBroken: true });
    }

    /// <summary>
    /// Client: puts an object into the state it rests in on the host, without the animation
    /// </summary>
    /// <returns>False when it was in that state already</returns>
    public static bool Set(WorldInteractiveObject interactiveObject, byte state, bool isBroken)
    {
        var doorState = (EDoorState)state;
        if (!IsResting(doorState) || (interactiveObject.DoorState == doorState && (!isBroken || interactiveObject is not Door { IsBroken: false })))
        {
            return false;
        }

        interactiveObject.SetInitialSyncState(new()
        {
            State = state,
            IsBroken = isBroken
        });
        // The next interaction is refused when this one says that the object is in that state already
        if (interactiveObject._interaction != null)
        {
            interactiveObject._interaction.ResultState = doorState;
        }
        // The animation of a drawer moves it, the state only turns it
        if (interactiveObject is LootableContainer container && doorState is EDoorState.Open or EDoorState.Shut)
        {
            container.transform.localPosition = doorState == EDoorState.Open ? container.OpenPosition : container.ClosedPosition;
        }
        return true;
    }

    private static bool IsResting(EDoorState state)
    {
        return state is EDoorState.Open or EDoorState.Shut or EDoorState.Locked or EDoorState.Sealed;
    }
}
