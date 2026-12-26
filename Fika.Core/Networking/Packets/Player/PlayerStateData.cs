using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Fika.Core.Main.Players;
using Fika.Core.Networking.Snapshotting;

namespace Fika.Core.Networking.Packets.Player;

/// <summary>
/// A local-only container that pairs a networked state with synchronization timestamps. <br/>
/// Used for interpolation, lag compensation, and state buffering.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct PlayerStateSnapshot : ISnapshot
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PlayerStateSnapshot(in PlayerStateData packet, double remoteTime, double localTime)
    {
        RemoteTime = remoteTime;
        LocalTime = localTime;
        Data = packet;
    }

    /// <summary>8 bytes, offset 0</summary>
    public readonly double RemoteTime { get; }
    /// <summary>8 bytes, offset 8</summary>
    public readonly double LocalTime { get; }
    /// <summary>40 bytes, offset 16</summary>
    public readonly PlayerStateData Data;

    public readonly bool Resting
    {
        get
        {
            return Data.Resting;
        }
    }
}

/// <summary>
/// State packet for a player
/// </summary>
/// <remarks>
/// Assumes little-endian architecture
/// </remarks>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct PlayerStateData
{
    /// <summary>
    /// Size in bytes of a <see cref="PlayerStateData"/>
    /// </summary>
    public static readonly byte PacketSize = (byte)Unsafe.SizeOf<PlayerStateData>();

    /// <summary>12 bytes, offset 0</summary>
    public readonly Vector3 Position;

    /// <summary>4 bytes, offset 12</summary>
    private readonly float _rotYaw;

    /// <summary>2 bytes, offset 16</summary>
    private readonly ushort _tiltPacked;

    /// <summary>2 bytes, offset 18</summary>
    private readonly ushort _movementSpeedPacked;

    /// <summary>2 bytes, offset 20</summary>
    private readonly ushort _sprintSpeedPacked;

    /// <summary>2 bytes, offset 22</summary>
    private readonly ushort _poseLevelPacked;

    /// <summary>2 bytes, offset 24</summary>
    private readonly ushort _weaponOverlapPacked;

    /// <summary>1 byte, offset 26</summary>
    private readonly byte _headRotYawPacked;

    /// <summary>1 byte, offset 27</summary>
    private readonly byte _headRotPitchPacked;

    /// <summary>1 byte, offset 28</summary>
    private readonly byte _rotPitchPacked;

    /// <summary>1 byte, offset 29</summary>
    private readonly byte _moveDirXPacked;

    /// <summary>1 byte, offset 30</summary>
    private readonly byte _moveDirYPacked;

    /// <summary>2 bytes, offset 31</summary>
    public readonly ushort NetId;

    /// <summary>1 byte, offset 33</summary>
    private readonly byte _stepPacked;

    /// <summary>1 byte, offset 34</summary>
    private readonly byte _blindfirePacked;

    /// <summary>1 byte, offset 35</summary>
    public readonly EPlayerState State;

    /// <summary>1 byte, offset 36</summary>
    private readonly byte _boolFlags;

    /// <summary>1 byte, offset 37</summary>
    private readonly byte _velocityDirXPacked;

    /// <summary>1 byte, offset 38</summary>
    private readonly byte _velocityDirYPacked;

    /// <summary>1 byte, offset 39</summary>
    private readonly byte _velocityDirZPacked;

    public readonly PhysicalBase.StaminaStruct Physical
    {
        get
        {
            return new()
            {
                StaminaExhausted = StaminaExhausted,
                OxygenExhausted = OxygenExhausted,
                HandsExhausted = HandsExhausted
            };
        }
    }

    public readonly Vector3 Velocity
    {
        get
        {
            return new Vector3(UnpackByteToFloat(_velocityDirXPacked, -25f, 25f),
                UnpackByteToFloat(_velocityDirYPacked, -25f, 25f),
                UnpackByteToFloat(_velocityDirZPacked, -25f, 25f));
        }
    }

    public readonly Vector2 HeadRotation
    {
        get
        {
            return new Vector2(UnpackByteToFloat(_headRotYawPacked, -50f, 20f),
                UnpackByteToFloat(_headRotPitchPacked, -40f, 40f));
        }
    }

    public readonly Vector2 Rotation
    {
        get
        {
            return new Vector2(_rotYaw, UnpackByteToFloat(_rotPitchPacked,
                -90f, 90f));
        }
    }

    public readonly Vector2 MovementDirection
    {
        get
        {
            return new Vector2(UnpackByteToFloat(_moveDirXPacked, -1f, 1f),
                UnpackByteToFloat(_moveDirYPacked, -1f, 1f));
        }
    }

    public readonly float Tilt
    {
        get
        {
            return UnpackUShortToFloat(_tiltPacked, -5f, 5f);
        }
    }

    public readonly float MovementSpeed
    {
        get
        {
            return UnpackUShortToFloat(_movementSpeedPacked, 0f, 1f);
        }
    }

    public readonly float SprintSpeed
    {
        get
        {
            return UnpackUShortToFloat(_sprintSpeedPacked, 0f, 1f);
        }
    }

    public readonly float PoseLevel
    {
        get
        {
            return UnpackUShortToFloat(_poseLevelPacked, 0f, 1f);
        }
    }

    public readonly float WeaponOverlap
    {
        get
        {
            return UnpackUShortToFloat(_weaponOverlapPacked, 0f, 1f);
        }
    }

    public readonly int Step
    {
        get
        {
            return UnpackByteToInt(_stepPacked, -1, 1);
        }
    }

    public readonly int Blindfire
    {
        get
        {
            return UnpackByteToInt(_blindfirePacked, -1, 1);
        }
    }

    public readonly bool IsProne
    {
        get
        {
            return (_boolFlags & (1 << 0)) != 0;
        }
    }

    public readonly bool IsSprinting
    {
        get
        {
            return (_boolFlags & (1 << 1)) != 0;
        }
    }

    public readonly bool LeftStanceDisabled
    {
        get
        {
            return (_boolFlags & (1 << 2)) != 0;
        }
    }

    public readonly bool IsGrounded
    {
        get
        {
            return (_boolFlags & (1 << 3)) != 0;
        }
    }

    public readonly bool StaminaExhausted
    {
        get
        {
            return (_boolFlags & (1 << 4)) != 0;
        }
    }

    public readonly bool OxygenExhausted
    {
        get
        {
            return (_boolFlags & (1 << 5)) != 0;
        }
    }

    public readonly bool HandsExhausted
    {
        get
        {
            return (_boolFlags & (1 << 6)) != 0;
        }
    }

    public readonly bool LeftStance
    {
        get
        {
            return (_boolFlags & (1 << 7)) != 0;
        }
    }

    // Steps pack to 0, 127 and 255. 128 also unpacks to step 0, so it can carry "no step, and nothing changes until the
    // next state" without another byte
    private const byte _restingStep = 128;

    /// <summary>
    /// The sender goes quiet after this state, see <see cref="RestingFilter"/>
    /// </summary>
    public readonly bool Resting
    {
        get
        {
            return _stepPacked == _restingStep;
        }
    }

    private PlayerStateData(in PlayerStateData state, byte stepPacked)
    {
        this = state;
        _stepPacked = stepPacked;
    }

    public readonly PlayerStateData AsResting()
    {
        return new(in this, _restingStep);
    }

    /// <summary>
    /// Standing still and the same as <paramref name="sent"/>, up to differences that cannot be seen
    /// (5 mm, 0.1 degrees of yaw, one step of the packed angles)
    /// </summary>
    public readonly bool IsRestingAt(in PlayerStateData sent)
    {
        const byte zeroDirection = 128;
        const float maxOffsetSqr = 0.005f * 0.005f;
        const float maxYaw = 0.1f;

        if (Step != 0 || _moveDirXPacked != zeroDirection || _moveDirYPacked != zeroDirection || sent.Step != 0
            || State != sent.State || _boolFlags != sent._boolFlags || _blindfirePacked != sent._blindfirePacked
            || sent._moveDirXPacked != zeroDirection || sent._moveDirYPacked != zeroDirection)
        {
            return false;
        }

        var x = Position.x - sent.Position.x;
        var y = Position.y - sent.Position.y;
        var z = Position.z - sent.Position.z;
        return (x * x) + (y * y) + (z * z) <= maxOffsetSqr
            && Math.Abs(_rotYaw - sent._rotYaw) <= maxYaw
            && Near(_rotPitchPacked, sent._rotPitchPacked, 1)
            && Near(_headRotYawPacked, sent._headRotYawPacked, 1)
            && Near(_headRotPitchPacked, sent._headRotPitchPacked, 1)
            && Near(_velocityDirXPacked, sent._velocityDirXPacked, 1)
            && Near(_velocityDirYPacked, sent._velocityDirYPacked, 1)
            && Near(_velocityDirZPacked, sent._velocityDirZPacked, 1)
            && Near(_tiltPacked, sent._tiltPacked, 128)
            && Near(_movementSpeedPacked, sent._movementSpeedPacked, 256)
            && Near(_sprintSpeedPacked, sent._sprintSpeedPacked, 256)
            && Near(_poseLevelPacked, sent._poseLevelPacked, 128)
            && Near(_weaponOverlapPacked, sent._weaponOverlapPacked, 256);
    }

    private static bool Near(int a, int b, int max)
    {
        return Math.Abs(a - b) <= max;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte PackFloatToByte(float value, float min, float max)
    {
        var clamped = Mathf.Clamp(value, min, max);
        const int maxInt = 255;
        var quantized = Mathf.RoundToInt((clamped - min) / (max - min) * maxInt);
        return (byte)quantized;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort PackFloatToUShort(float value, float min, float max)
    {
        var clamped = Mathf.Clamp(value, min, max);
        const int maxInt = ushort.MaxValue;
        var quantized = Mathf.RoundToInt((clamped - min) / (max - min) * maxInt);
        return (ushort)quantized;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte PackIntToByte(int value, int minValue, int maxValue)
    {
        const int minTarget = 0;
        const int maxTarget = byte.MaxValue;

        var clampedValue = Mathf.Clamp(value, minValue, maxValue) - minValue;
        var rangeInput = maxValue - minValue;

        var normalized = (float)clampedValue / rangeInput;
        var scaled = (int)(minTarget + (normalized * (maxTarget - minTarget)));

        return (byte)Mathf.Clamp(scaled, minTarget, maxTarget);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float UnpackByteToFloat(byte packed, float min, float max)
    {
        var normalized = packed / (float)byte.MaxValue;
        return min + (normalized * (max - min));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float UnpackUShortToFloat(ushort packed, float min, float max)
    {
        var normalized = packed / (float)ushort.MaxValue;
        return min + (normalized * (max - min));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int UnpackByteToInt(byte packed, int minValue, int maxValue)
    {
        var normalized = packed / (float)byte.MaxValue;
        return (int)(minValue + (normalized * (maxValue - minValue)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte PackBools(params ReadOnlySpan<bool> bools)
    {
        byte flags = 0;
        for (var i = 0; i < bools.Length; i++)
        {
            if (bools[i])
            {
                flags |= (byte)(1 << i);
            }
        }
        return flags;
    }

    public PlayerStateData(FikaPlayer player, bool isMoving)
    {
        Position = player.Position;

        _headRotYawPacked = PackFloatToByte(player.HeadRotation.x, -50f, 20f);
        _headRotPitchPacked = PackFloatToByte(player.HeadRotation.y, -40f, 40f);

        _rotYaw = player.Rotation.x;
        _rotPitchPacked = PackFloatToByte(player.Rotation.y, -90f, 90f);

        _moveDirXPacked = PackFloatToByte(isMoving ? player.MovementContext.MovementDirection.x : 0f, -1f, 1f);
        _moveDirYPacked = PackFloatToByte(isMoving ? player.MovementContext.MovementDirection.y : 0f, -1f, 1f);

        _tiltPacked = PackFloatToUShort(player.MovementContext.IsInMountedState ? player.MovementContext.MountedSmoothedTilt : player.MovementContext.SmoothedTilt, -5f, 5f);
        _movementSpeedPacked = PackFloatToUShort(player.MovementContext.SmoothedCharacterMovementSpeed, 0f, 1f);
        _sprintSpeedPacked = PackFloatToUShort(player.MovementContext.SprintSpeed, 0f, 1f);
        _poseLevelPacked = PackFloatToUShort(player.PoseLevel, 0f, 1f);
        _weaponOverlapPacked = PackFloatToUShort(player.ObservedOverlap, 0f, 1f);

        NetId = (ushort)player.NetId;

        _stepPacked = PackIntToByte(player.MovementContext.Step, -1, 1);
        _blindfirePacked = PackIntToByte(player.MovementContext.BlindFire, -1, 1);

        State = player.CurrentManagedState.Name;

        _boolFlags = PackBools(
            player.IsInPronePose,
            player.MovementContext.IsSprintEnabled,
            player.LeftStanceDisabled,
            player.MovementContext.IsGrounded,
            player.Physical.SerializationStruct.StaminaExhausted,
            player.Physical.SerializationStruct.OxygenExhausted,
            player.Physical.SerializationStruct.HandsExhausted,
            player.MovementContext.LeftStanceEnabled
        );

        var velocity = player.Velocity;
        _velocityDirXPacked = PackFloatToByte(velocity.x, -25f, 25f);
        _velocityDirYPacked = PackFloatToByte(velocity.y, -25f, 25f);
        _velocityDirZPacked = PackFloatToByte(velocity.z, -25f, 25f);
    }
}