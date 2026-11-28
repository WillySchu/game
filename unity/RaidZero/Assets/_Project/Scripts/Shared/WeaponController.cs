using UnityEngine;
using FishNet.Object;
using System.Collections.Generic;
using RaidZero.Shared.Inventory;
using RaidZero.Items;
using RaidZero.Net;
using FishNet.Object.Prediction;
using FishNet.Transporting;
using System;

namespace RaidZero.Shared
{
     [RequireComponent(typeof(LivingEntity))]
     public class WeaponController : NetworkBehaviour
     {
          public struct WeaponState
          {
               public bool triggerReleasedSinceFire;
               public int selectedFireMode;
               public int loadedRounds;
               public float timeSinceLastShot;
               public bool reloading;
               public float reloadTimer;
               public float handRotation;

               public WeaponState(bool triggerReleasedSinceFire, int selectedFireMode, int loadedRounds, float timeSinceLastShot, bool reloading, float reloadTimer, float handRotation)
               {
                    this.triggerReleasedSinceFire = triggerReleasedSinceFire;
                    this.selectedFireMode = selectedFireMode;
                    this.loadedRounds = loadedRounds;
                    this.timeSinceLastShot = timeSinceLastShot;
                    this.reloading = reloading;
                    this.reloadTimer = reloadTimer;
                    this.handRotation = handRotation;
               }
          }
          public struct WeaponActions
          {
               public bool fireInput;
               public bool fireModeInput;
               public bool reloadInput;

               public WeaponActions(bool fireInput, bool fireModeInput, bool reloadInput)
               {
                    this.fireInput = fireInput;
                    this.fireModeInput = fireModeInput;
                    this.reloadInput = reloadInput;
               }
          }
          [Tooltip("Max allowed rounds per minute in semi-auto fire mode. Used if a weapon's rounds per minute is higher than this.")]
          public float semiAutoRoundsPerMinute = 480f;
          [Tooltip("Maximum range of raycasted bullets.")]
          public float raycastRange = 300f;
          [Tooltip("Recoil multiplier for this character.")]
          public float recoilMultiplier = 0.2f;

          [SerializeField] private GameObject _muzzle;
          [SerializeField] private GameObject _hand;

          [SerializeField] private float MaxShotTime = 10f;
          // As long as we don't have reload animations, the angle to rotate the gun down to indicate reloading
          private float _reloadRotation = 45f;
          private float _currentDeltaTime;
          private LivingEntity _controllerEntity;
          private ItemNode _heldWeaponItem;
          private string _heldSlot;
          private WeaponStats _heldWeaponStats;
          private AmmoStats _chamberedAmmoStats; // the round the next shot fires: the magazine's, then the chamber's
          private MagazineStats _loadedMagazineStats;
          private WeaponState _state;
          private WeaponActions _currentActions;
          private ReplicateState _replicateStateInfo;

          public bool HasWeapon => _heldWeaponItem != null && _heldWeaponStats != null;
          public int LoadedRounds => _state.loadedRounds;

          public void SetLoadedRounds(int count) => _state.loadedRounds = count;
          public string FireModeName
          {
               get
               {
                    int count = _heldWeaponStats?.fireModes?.Count ?? 0;
                    return count > 0 ? _heldWeaponStats.fireModes[_state.selectedFireMode >= 0 && _state.selectedFireMode < count ? _state.selectedFireMode : 0].ToString() : null;
               }
          }
          public WeaponState GetWeaponState() => _state;

          public void Awake()
          {
               List<string> errors = new();


               _controllerEntity = GetComponent<LivingEntity>();
               if (_controllerEntity == null)
               {
                    errors.Add("LivingEntity component is required for WeaponController.");
               }

               if (errors.Count > 0)
               {
                    foreach (string error in errors)
                    {
                         Debug.LogError(error);
                    }
                    Debug.LogError("Disabling WeaponController.");
                    enabled = false;
                    return;
               }

               _state.triggerReleasedSinceFire = true;
               _state.timeSinceLastShot = MaxShotTime;
          }

          // Tells the weaponcontroller to update its weapon info. Called both internally and by owning entities when stats change
          public void ReadHeldWeapon()
          {
               if (_controllerEntity.HasGun)
               {
                    _heldWeaponItem = _controllerEntity.GunItem;
                    _heldSlot = _controllerEntity.GunSlot;
                    _heldWeaponStats = ItemUtils.StatsOf<WeaponStats>(_heldWeaponItem);
                    var magazine = _heldWeaponItem?.ChildInSlot(SlotNames.Magazine);
                    _loadedMagazineStats = ItemUtils.StatsOf<MagazineStats>(magazine);
                    _chamberedAmmoStats = ItemUtils.StatsOf<AmmoStats>(magazine?.ChildInSlot(SlotNames.Rounds) ?? _heldWeaponItem?.ChildInSlot(SlotNames.Chamber));
               }
          }

          public void Replicate(WeaponActions actions, ReplicateState state = ReplicateState.Invalid)
          {
               _currentActions = actions;
               _currentDeltaTime = (float)base.TimeManager.TickDelta;
               _replicateStateInfo = state;
               _state.timeSinceLastShot = Mathf.Min(_state.timeSinceLastShot + _currentDeltaTime, MaxShotTime);

               if (actions.reloadInput)
               {
                    if (!_state.reloading && _state.reloadTimer <= 0f)
                    {
                         // TODO: Predict reload availability on client. currently owning client just assumes the reload is valid so they'll see the "reload animation" immediately.
                         bool startReload = (IsServerStarted && RaidServer.Instance.CheckReload(Owner, _heldSlot)) || IsOwner;
                         if (startReload)
                         {
                              _state.reloading = true;

                              _state.reloadTimer = 0f;
                              _state.handRotation = _reloadRotation;
                              if (_hand != null) _hand.transform.SetLocalPositionAndRotation(_hand.transform.localPosition, Quaternion.Euler(_state.handRotation, 0, 0));
                              ReadHeldWeapon();
                              if (_heldWeaponStats != null)
                              {
                                   float magMult = _loadedMagazineStats?.reloadMult ?? 1f;
                                   _state.reloadTimer = _heldWeaponStats.reloadTime * magMult;
                              }
                         }
                         else
                         {
                              Debug.Log("Reload unavailable.");
                         }
                    }
               }

               if (_state.reloading)
               {
                    Reload();
               }

               if (actions.fireModeInput)
               {
                    ChangeFireMode();
               }

               if (actions.fireInput)
               {
                    if (!_state.reloading) Fire();
               }
               else
               {
                    _state.triggerReleasedSinceFire = true;
               }


          }

          public void Reconcile(WeaponState state)
          {
               _state = state;
               if (_hand != null) _hand.transform.SetLocalPositionAndRotation(_hand.transform.localPosition, Quaternion.Euler(_state.handRotation, 0, 0));
          }

          private void Reload()
          {
               if (_state.reloadTimer >= 0f)
               {
                    _state.reloadTimer -= _currentDeltaTime;
               }
               else
               {
                    // if timer is <= 0 the reload is complete, attempt the reload and set to false.
                    bool reloadResult = false;
                    if (IsServerStarted)
                    {

                         reloadResult = RaidServer.Instance.Reload(Owner, _heldSlot);
                         _controllerEntity.Refresh();
                         ReadHeldWeapon();
                         _state.loadedRounds = RaidServer.Instance.LoadedRounds(Owner, _heldSlot);
                         if (reloadResult && !_replicateStateInfo.ContainsReplayed()) Debug.Log("Reloaded: " + _state.loadedRounds + " rounds.");
                    }
                    else
                    {
                         // Eventually predict reload success or failure on client.
                         reloadResult = true;
                    }

                    _state.reloading = false;
                    _state.handRotation = 0f;
                    if (_hand != null) _hand.transform.SetLocalPositionAndRotation(_hand.transform.localPosition, Quaternion.Euler(_state.handRotation, 0, 0));
               }
          }

          private void ChangeFireMode()
          {
               int fireModeCount = _heldWeaponStats?.fireModes?.Count ?? 0;
               if (fireModeCount > 0)
               {
                    _state.selectedFireMode = (_state.selectedFireMode + 1) % fireModeCount;
                    if (!_replicateStateInfo.ContainsReplayed()) Debug.Log("Switched fire mode to " + _heldWeaponStats.fireModes[_state.selectedFireMode]);
               }
          }


          private void Fire()
          {
               // No gun in hand, or one whose stats aren't filled in: nothing to fire.
               int fireModeCount = _heldWeaponStats?.fireModes?.Count ?? 0;
               if (fireModeCount == 0 || _heldWeaponStats.roundsPerMinute <= 0f) return;
               // A gun with fewer fire modes than the last one.
               if (_state.selectedFireMode < 0 || _state.selectedFireMode >= fireModeCount) _state.selectedFireMode = 0;

               FireMode fireMode = _heldWeaponStats.fireModes[_state.selectedFireMode];
               float shotInterval = 60f / _heldWeaponStats.roundsPerMinute;
               // Handle Single shot mode
               if (fireMode == FireMode.Single)
               {
                    if (!_state.triggerReleasedSinceFire) return;
                    // No faster than a finger can go, and no faster than the gun itself fires.
                    shotInterval = Mathf.Max(shotInterval, 60f / semiAutoRoundsPerMinute);
               }

               if (_state.timeSinceLastShot < shotInterval)
               {
                    if (!_replicateStateInfo.ContainsReplayed()) Debug.Log("Not ready to fire.");
                    return;
               }

               // Keep the time left over, so the rate isn't rounded to whole ticks (650 RPM at 60 ticks a second is a
               // shot every 5.5 ticks, not 6). More than a tick left over means the trigger wasn't held: start afresh,
               // so time spent not firing isn't banked as a burst.
               float leftOver = _state.timeSinceLastShot - shotInterval;
               _state.timeSinceLastShot = leftOver < _currentDeltaTime ? leftOver : 0f;

               if (_state.loadedRounds <= 0) return;

               // Only the server fires a real round, and needs to know which (for its damage). A client just predicts
               // the count: its copy of the gear lags behind shots, so it doesn't look there.
               string ammoDefId = null;
               if (IsServerStarted)
               {
                    ammoDefId = RaidServer.Instance.FireRound(Owner, _heldSlot);
                    // Nothing there after all: set ammo to 0 and it'll be counted again next tick.
                    if (ammoDefId == null)
                    {
                         _state.loadedRounds = 0;
                         return;
                    }
               }

               _state.loadedRounds--;
               _state.triggerReleasedSinceFire = false;

               // Deviation from weapon accuracy. Accuracy stat is in MOA (1/60 of a degree).
               float accDegrees = _heldWeaponStats.accuracy / 60f;
               Vector2 deviationVectorDegrees = _controllerEntity.SyncedRandom.NextInCircle(accDegrees);
               Quaternion deviation = Quaternion.Euler(-deviationVectorDegrees.y, deviationVectorDegrees.x, 0);
               Vector3 shootDirection = _muzzle.transform.rotation * deviation * Vector3.forward;
               Vector3 muzzle = _muzzle.transform.position;
               bool hitResult = Physics.Raycast(muzzle, shootDirection, out RaycastHit hit, raycastRange, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
               Vector3 endPoint = hitResult ? hit.point : muzzle + shootDirection * raycastRange;
               if (hitResult && IsServerStarted)
               {
                    hit.collider.gameObject.TryGetComponent(out IDamageable damageable);
                    damageable?.Hit(Owner, ammoDefId);
               }

               // Placeholder visuals for shooting. The shooter draws their own straight away (once, not on replays);
               // everyone else sees it when the server says so. A dedicated server draws nothing.
               if (IsOwner && !_replicateStateInfo.ContainsReplayed())
               {
                    ShowTracer(muzzle, endPoint);
               }

               if (IsServerStarted)
               {
                    ShowShotToOthers(muzzle, endPoint);
               }

               // Do recoil. Simple kick on camera view and rotation for now.
               float verticalRecoil = _heldWeaponStats.recoilVertical * recoilMultiplier;
               float horizontalRecoil = _controllerEntity.SyncedRandom.NextFloatRange(-_heldWeaponStats.recoilHorizontal, _heldWeaponStats.recoilHorizontal) * recoilMultiplier;

               _controllerEntity.GetMoveController().Recoil(new Vector2(horizontalRecoil, verticalRecoil));
          }

          // Other players' shots: their clients can't fire them (they don't know the shooter's gun), so the server
          // tells everyone but the shooter, who drew it already. Cosmetic, so unreliable; on a host, its own client
          // gets it too.
          [ObserversRpc(ExcludeOwner = true)]
          private void ShowShotToOthers(Vector3 start, Vector3 end, Channel channel = Channel.Unreliable)
          {
               ShowTracer(start, end);
          }

          private void ShowTracer(Vector3 start, Vector3 end)
          {
               if (TryGetComponent(out HitscanProjectileRender tracer))
               {
                    tracer.ShowTracer(start, end);
               }
          }


     }
}