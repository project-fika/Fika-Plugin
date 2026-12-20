using Audio.SpatialSystem;
using Comfort.Common;
using EFT;
using EFT.EnvironmentEffect;

namespace Fika.Core.Main.FreeCamera;

public partial class FreeCamera
{
    private const float _listenerUpdateInterval = 0.25f;

    private BulletSoundPlayersController _bulletSounds;
    private float _nextListenerUpdate;
    private int _listenerRoomId = -1;
    private EnvironmentType? _listenerEnvironment;

    private void StartListener()
    {
        _bulletSounds = FindFirstObjectByType<BulletSoundPlayersController>();
        _nextListenerUpdate = 0f;
        _listenerRoomId = -1;
        _listenerEnvironment = null;
    }

    private void UpdateListener()
    {
        if (Time.time < _nextListenerUpdate)
        {
            return;
        }
        _nextListenerUpdate = Time.time + _listenerUpdateInterval;

        var isSpectating = _isFollowing && _currentPlayer != null;
        if (_bulletSounds != null)
        {
            _bulletSounds._spectateTargetPlayerId = isSpectating ? _currentPlayer.Id : BulletSoundPlayersController.INVALID_PLAYER_ID;
        }

        // The third person camera can clip into the room next to the player
        var position = isSpectating ? _currentPlayer.PlayerBones.Neck.position : transform.position;
        UpdateListenerRoom(position);
        UpdateListenerEnvironment(position);
    }

    private void UpdateListenerRoom(Vector3 position)
    {
        if (!MonoBehaviourSingleton<SpatialAudioSystem>.Instantiated)
        {
            return;
        }

        var spatialAudio = MonoBehaviourSingleton<SpatialAudioSystem>.Instance;
        if (!spatialAudio.Initialized)
        {
            return;
        }

        var room = spatialAudio._audioRoomStorage.FindInitialRoomOptimized(position);
        if (room == null || !room.IsValid || room.ID == _listenerRoomId)
        {
            return;
        }

        _listenerRoomId = room.ID;
        spatialAudio.SetTemporaryListenerRoom(room);
    }

    private void UpdateListenerEnvironment(Vector3 position)
    {
        if (EnvironmentManager.Instance == null || !Singleton<BetterAudio>.Instantiated)
        {
            return;
        }

        var environment = EnvironmentManager.Instance.GetEnvironmentByPos(position);
        if (environment == _listenerEnvironment)
        {
            return;
        }

        _listenerEnvironment = environment;
        Singleton<BetterAudio>.Instance.TransitToEnvironment(environment);
    }

    private void StopListener()
    {
        if (_bulletSounds != null)
        {
            _bulletSounds._spectateTargetPlayerId = BulletSoundPlayersController.INVALID_PLAYER_ID;
        }

        if (MonoBehaviourSingleton<SpatialAudioSystem>.Instantiated)
        {
            var spatialAudio = MonoBehaviourSingleton<SpatialAudioSystem>.Instance;
            if (spatialAudio.IsTemporaryListenerOverrideActive)
            {
                spatialAudio.ClearTemporaryListenerRoom();
            }
        }
    }
}
