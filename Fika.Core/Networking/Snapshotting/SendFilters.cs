using System;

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

/// <summary>
/// For objects whose full state is sent every tick. An unchanged state is repeated a few times, then only a
/// keep-alive goes out. The repeats can share a datagram and get lost together, the keep-alive is what heals a loss
/// </summary>
public struct StillFilter
{
    /// <summary>Seconds between two sends of an unchanged state</summary>
    public const double KeepAlive = 0.5d;
    /// <summary>Unchanged states sent back to back before going quiet</summary>
    public const int Repeats = 3;

    private double _lastSent;
    private int _still;
    private bool _hasSent;

    /// <param name="changed">The state differs from the last one sent</param>
    /// <param name="now">Current time in seconds</param>
    public bool ShouldSend(bool changed, double now)
    {
        if (!_hasSent || changed)
        {
            _still = 0;
        }
        else if (_still < Repeats)
        {
            _still++;
        }
        else if (now - _lastSent < KeepAlive)
        {
            return false;
        }

        _hasSent = true;
        _lastSent = now;
        return true;
    }
}

/// <summary>
/// The compared part of an airdrop crate's state, copied out of the packet. The packet itself must not be kept:
/// SynchronizableObjectPacket is a class in the interop assemblies, so a field of that type starts out null
/// </summary>
public readonly struct AirdropState(Vector3 position, Vector3 rotation, int stage, int type, int uniqueId, bool signalFire, bool isStatic, bool outdated)
{
    public readonly Vector3 Position = position;
    public readonly Vector3 Rotation = rotation;
    public readonly int Stage = stage;
    public readonly int Type = type;
    public readonly int UniqueId = uniqueId;
    public readonly bool SignalFire = signalFire;
    public readonly bool IsStatic = isStatic;
    public readonly bool Outdated = outdated;
}

/// <summary>
/// An airdrop crate. The game reports it every frame until the flare burns out 10 minutes after landing, and a landed
/// crate goes out reliable ordered
/// </summary>
public sealed class AirdropFilter
{
    private AirdropState _sent;
    private StillFilter _still;
    private bool _hasSent;

    /// <param name="stateChanged">Something other than the position changed, which must not get lost</param>
    public bool ShouldSend(in AirdropState state, double now, out bool stateChanged)
    {
        stateChanged = !_hasSent || state.Stage != _sent.Stage || state.Type != _sent.Type || state.UniqueId != _sent.UniqueId
            || state.SignalFire != _sent.SignalFire || state.IsStatic != _sent.IsStatic || state.Outdated != _sent.Outdated;
        var changed = stateChanged || DistanceSqr(state.Position, _sent.Position) > 0.000001f || DistanceSqr(state.Rotation, _sent.Rotation) > 0.0025f;
        if (!_still.ShouldSend(changed, now))
        {
            return false;
        }

        _sent = state;
        _hasSent = true;
        return true;
    }

    private static float DistanceSqr(Vector3 a, Vector3 b)
    {
        var x = a.x - b.x;
        var y = a.y - b.y;
        var z = a.z - b.z;
        return (x * x) + (y * y) + (z * z);
    }
}
