using System;
using System.Collections.Generic;

namespace Fika.Core.Networking;

/// <summary>
/// Host: the doors, containers and switches somebody worked, watched until they rest. What they rest in is what everybody has to end
/// up with, whatever happened to the animation on the way.
/// </summary>
/// <typeparam name="T">The state of an object</typeparam>
public sealed class WorkedObjects<T> where T : struct
{
    /// <summary>An interaction starts moving the object some time after it was executed</summary>
    public const float SettleTime = 1f;
    /// <summary>Longer than any interaction between its start and its result</summary>
    public const float AbandonedTime = 8f;
    /// <summary>A resting object is watched on, it may have been sent before it started to move</summary>
    public const float WatchTime = 10f;

    private const float _interval = 0.25f;

    private readonly Dictionary<string, (float Since, T? Sent)> _objects = [];
    private readonly List<string> _ids = [];
    private float _nextCheck;

    public bool IsDue(float now)
    {
        return _objects.Count > 0 && now >= _nextCheck;
    }

    public void Touch(string id, float now)
    {
        _objects[id] = (now, null);
    }

    /// <summary>To be called when <see cref="IsDue"/></summary>
    /// <param name="now">The time</param>
    /// <param name="getState">The state an object rests in, null while it moves. The second argument tells that nobody can still be
    /// working it, what is locked for an interaction that never came has to be released</param>
    /// <param name="send">Sends the state</param>
    public void Check(float now, Func<string, bool, T?> getState, Action<string, T> send)
    {
        _nextCheck = now + _interval;

        _ids.Clear();
        _ids.AddRange(_objects.Keys);
        foreach (var id in _ids)
        {
            var (since, sent) = _objects[id];
            var age = now - since;
            if (age < SettleTime)
            {
                continue;
            }

            var state = getState(id, age > AbandonedTime);
            if (state.HasValue && !state.Equals(sent))
            {
                _objects[id] = (since, state);
                send(id, state.Value);
            }
            if (age > WatchTime)
            {
                _objects.Remove(id);
            }
        }
    }
}

/// <summary>
/// Client: what the host said objects rest in. Applied once the own animation had its time, and not at all when somebody worked the
/// object again: the host tells the result of that too.
/// </summary>
/// <typeparam name="T">The state of an object</typeparam>
public sealed class RestingStates<T> where T : struct
{
    /// <summary>What the host sends about an interaction comes later than this after it, anything earlier is about the one before</summary>
    public const float OutdatedTime = 0.7f;
    public const float Delay = 1.5f;

    private readonly Dictionary<string, (T State, float Due)> _pending = [];
    private readonly Dictionary<string, float> _touched = [];
    private readonly List<(string Id, T State)> _due = [];

    public void Touch(string id, float now)
    {
        _touched[id] = now;
        _pending.Remove(id);
    }

    public void Receive(string id, T state, float now)
    {
        if (!_touched.TryGetValue(id, out var touched) || now - touched >= OutdatedTime)
        {
            _pending[id] = (state, now + Delay);
        }
    }

    /// <summary>Takes the ones to compare with the objects now</summary>
    public List<(string Id, T State)> TakeDue(float now)
    {
        _due.Clear();
        if (_pending.Count == 0)
        {
            return _due;
        }

        foreach (var (id, (state, due)) in _pending)
        {
            if (now >= due)
            {
                _due.Add((id, state));
            }
        }
        foreach (var (id, _) in _due)
        {
            _pending.Remove(id);
        }
        return _due;
    }
}
