// © 2026 Lacyway All Rights Reserved

using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using Fika.Core.Main.Players;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.Player;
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
    private bool _hasLastState;
    private int _skippedTicks;
    private int _heartbeatTicks;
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
        var server = Singleton<FikaServer>.Instance;
        sender._player = bot;
        sender.NetworkManager = server;
        sender._animHash = PlayerAnimator.INERT_PARAM_HASH;
        sender._heartbeatTicks = Math.Max(1, server.SendRate);
        sender.SendState = true;
        return Task.FromResult(sender);
    }

    public void Init()
    {

    }

    public void OnEnable()
    {
        _sendPackets = true;
        _hasLastState = false;
        _skippedTicks = 0;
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
        if (_hasLastState && _skippedTicks < _heartbeatTicks && state.IsUnchangedFrom(in _lastState))
        {
            _skippedTicks++;
            return false;
        }

        _lastState = state;
        _hasLastState = true;
        _skippedTicks = 0;

        writer.PutUnmanaged(state);
        return true;
    }

    public void DestroyThis()
    {
        NetworkManager = null;
        Destroy(this);
    }
}
