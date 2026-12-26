// © 2026 Lacyway All Rights Reserved

using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using Fika.Core.Main.Players;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.Player;
using Fika.Core.Networking.Snapshotting;
using System;
using Il2CppInterop.Runtime.Injection;
using Fika.Core.Main.Utils;

namespace Fika.Core.Main.PacketHandlers;

public sealed class BotPacketSender : MonoBehaviour, IPacketSender
{
    public BotPacketSender(IntPtr pointer) : base(pointer)
    {
    }

    public bool SendState { get; set; }
    public IFikaNetworkManager NetworkManager { get; set; }

    private FikaPlayer _player;
    private bool _sendPackets;
    private int _animHash;
    private PlayerStateData _lastState;
    private RestingFilter _restingFilter;
    private bool IsMoving
    {
        get
        {
            return _player.MovementContext.PlayerAnimator.Animator.GetBool(_animHash);
        }
    }

    public static Task<BotPacketSender> Create(FikaBot bot)
    {
        var sender = bot.gameObject.AddComponent<BotPacketSender>();
        sender._player = bot;
        sender.NetworkManager = Singleton<FikaServer>.Instance;
        sender._animHash = PlayerAnimator.INERT_PARAM_HASH;
        sender.SendState = true;
        return Task.FromResult(sender);
    }

    public void Init()
    {

    }

    public void OnEnable()
    {
        _sendPackets = true;
    }

    public void OnDisable()
    {
        _sendPackets = false;
    }

    public void SendPlayerState()
    {
        if (!_sendPackets)
        {
            return;
        }

        var state = new PlayerStateData(_player, IsMoving);
        NetworkManager.SendPlayerState(ref state);
    }

    public bool WriteState(NetDataWriter writer)
    {
        if (!_sendPackets)
        {
            return false;
        }

        var state = new PlayerStateData(_player, IsMoving);
        var decision = _restingFilter.Next(state.IsRestingAt(in _lastState), NetworkTimeSync.NetworkTime);
        if (decision == ERestDecision.Skip)
        {
            return false;
        }

        _lastState = state;
        writer.PutUnmanaged(decision == ERestDecision.SendResting ? state.AsResting() : state);
        return true;
    }

    /// <summary>
    /// A client just created this bot and needs its state at the full rate
    /// </summary>
    internal void RestartStateWarmup()
    {
        _restingFilter.Restart();
    }

    public void DestroyThis()
    {
        NetworkManager = null;
        Destroy(this);
    }
}
