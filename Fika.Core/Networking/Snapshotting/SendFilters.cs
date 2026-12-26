namespace Fika.Core.Networking.Snapshotting;

/// <summary>
/// Decides whether resetting the local gesture has to be told to the others. <br/>
/// The game resets gestures on every sprint call, on side steps, blind fire, reloads and more, nearly always with nothing playing.
/// Others only ever play what was sent to them, so one reset per sent interaction is all they can need
/// </summary>
public struct InteractionResetFilter
{
    private bool _sent;

    /// <summary>An interaction animation was sent to the others</summary>
    public void OnSent()
    {
        _sent = true;
    }

    /// <param name="wasPlaying">An interaction was still playing or queued before the reset</param>
    /// <returns><see langword="true"/> when the reset has to be sent</returns>
    public bool OnReset(bool wasPlaying)
    {
        var send = _sent && wasPlaying;
        _sent = false;
        return send;
    }
}
