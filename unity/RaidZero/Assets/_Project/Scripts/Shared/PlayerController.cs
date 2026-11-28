using FishNet.Transporting;
using FishNet.Component.Prediction;
using FishNet.Connection;
using FishNet.Managing.Timing;
using FishNet.Object;
using FishNet.Object.Prediction;
using UnityEngine;
using UnityEngine.InputSystem;
using FishNet.Object.Synchronizing;
using RaidZero.Net;
using RaidZero.Items;
using RaidZero.Shared.Inventory;
using RaidZero.Shared.Raid;

namespace RaidZero.Shared
{
    [RequireComponent(typeof(WeaponController))]
    public class PlayerController : LivingEntity, IDamageable
    {

        // Inputs to send to the server.
        public struct PlayerReplicatedData : IReplicateData
        {
            public Vector2 moveInput;
            public Vector2 lookInput; // degrees to turn this tick (x right, y up), the player's settings already applied
            public bool jumpInput;
            public bool sprintInput;
            public bool fireInput;
            public bool fireModeInput;
            public bool reloadInput;
            private uint _tick;

            public PlayerReplicatedData(Vector2 moveInput, Vector2 lookInput, bool jumpInput, bool sprintInput, bool fireInput, bool fireModeInput, bool reloadInput) : this()
            {
                this.moveInput = moveInput;
                this.lookInput = lookInput;
                this.jumpInput = jumpInput;
                this.sprintInput = sprintInput;
                this.fireInput = fireInput;
                this.fireModeInput = fireModeInput;
                this.reloadInput = reloadInput;

            }

            public void Dispose() { }
            public uint GetTick() => _tick;
            public void SetTick(uint value) => _tick = value;
        }

        // Values to reconcile from the server.
        public struct PlayerReconcileData : IReconcileData
        {
            public MoveController.MoveState moveState;
            public WeaponController.WeaponState weaponState;

            public PlayerReconcileData(MoveController.MoveState moveState, WeaponController.WeaponState weaponState) : this()
            {
                this.moveState = moveState;
                this.weaponState = weaponState;
            }

            private uint _tick;
            public void Dispose() { }
            public uint GetTick() => _tick;
            public void SetTick(uint value) => _tick = value;
        }

        [SerializeField] private Transform _cameraMount;
        private Camera _heldCamera;
        [SerializeField] private CharacterController _characterController;

        private WeaponController _weaponController;

        // Player Inputs
        private Vector2 currentMoveInput;
        private Vector2 currentLookInput;
        private bool isJumping = false;
        private bool isRunning = false;
        private bool isFiring = false;
        private bool isFireMode = false;
        private bool isReloading = false;

        // Locking this to primary but at some point will implement weapon switching.
        private string _heldSlot = SlotNames.Primary;
        private ItemNode _heldWeaponItem;
        private bool _listeningToInventory;
        private PlayerReplicatedData lastReplicatedData = default;
        private uint predictionLimit = 3;

        /// <summary>This client's own player, for the HUD; null when there isn't one.</summary>
        public static PlayerController Local { get; private set; }

        /// <summary>Whether there's a gun in hand.</summary>
        public override bool HasGun => _heldWeaponItem != null;
        public override ItemNode GunItem => _heldWeaponItem;
        public override string GunSlot => _heldSlot;

        /// <summary>Rounds loaded in the gun in hand (magazine plus chamber): the count this client predicts.</summary>
        public int LoadedRounds => _weaponController.LoadedRounds;

        /// <summary>The fire mode selected on the gun in hand ("Single", "Auto"), or null with no gun.</summary>
        public string FireModeName => _weaponController.FireModeName;

        public override void Awake()
        {
            base.Awake();
            _weaponController = GetComponent<WeaponController>();
            if (_weaponController == null)
            {
                Debug.LogError("WeaponController component is required for PlayerController.");
                enabled = false;
                return;
            }
        }

        public override void OnStartClient()
        {
            base.OnStartClient();
            if (!IsOwner) return;
            Local = this;
            // Enable the PlayerInput component for the local player
            GetComponent<PlayerInput>().enabled = true;

            if (Camera.main != null)
            {
                _heldCamera = Camera.main;
                Camera.main.transform.SetParent(_cameraMount);
                Camera.main.transform.SetPositionAndRotation(_cameraMount.position, _cameraMount.rotation);
            }
            Cursor.lockState = CursorLockMode.Locked;

            // The gun in hand, for its stats; the server reads its own inventory instead (RefreshFromServer).
            var inventory = RaidInventoryClient.Instance;
            if (inventory != null)
            {
                inventory.View.ContainerChanged += OnContainerChanged;
                _listeningToInventory = true;
                if (!IsServerStarted && inventory.View.Character != null)
                {
                    ReadHeldWeapon(inventory.View.Character.Root);
                }
            }
        }

        // The camera is the scene's, borrowed while this player is ours. Give it back before the player is
        // destroyed (extracting, dying, disconnecting) so the client still has a camera even if their player has died.
        public override void OnStopClient()
        {
            base.OnStopClient();
            if (Local == this)
            {
                Local = null;
            }

            if (_listeningToInventory && RaidInventoryClient.Instance != null)
            {
                RaidInventoryClient.Instance.View.ContainerChanged -= OnContainerChanged;
            }

            _listeningToInventory = false;
            if (_heldCamera != null && _heldCamera.transform.IsChildOf(transform))
            {
                _heldCamera.transform.SetParent(null, true);
            }

            _heldCamera = null;
        }

        public override void OnStartNetwork()
        {
            base.TimeManager.OnTick += OnTick;
            base.TimeManager.OnPostTick += OnPostTick;
        }

        public override void OnStopNetwork()
        {
            base.TimeManager.OnTick -= OnTick;
            base.TimeManager.OnPostTick -= OnPostTick;

        }
        public void OnMove(InputValue value)
        {
            currentMoveInput = value.Get<Vector2>();
        }

        public void OnLook(InputValue value)
        {
            currentLookInput += value.Get<Vector2>();
        }

        public void OnJump(InputValue value)
        {
            if (value.isPressed)
            {
                isJumping = true;
            }
        }

        public void OnSprint(InputValue value)
        {
            isRunning = value.isPressed;
        }

        public void OnFire(InputValue value)
        {
            isFiring = value.isPressed;
        }

        public void OnFireMode(InputValue value)
        {
            if (value.isPressed)
            {
                isFireMode = true;
            }
        }

        public void OnReload(InputValue value)
        {
            if (value.isPressed)
            {
                isReloading = true;
            }
        }

        public void OnTick()
        {
            DoReplicate(IsOwner ? GetReplicatedData() : default);
        }

        private void OnContainerChanged(ContainerView changed)
        {
            // Not on a host, whose server side reads the live inventory every tick anyway.
            if (changed.Kind != RootKind.Character || IsServerStarted) return;
            // A fresh copy of the gun's stats when our gear changes. Not the ammo count: the copy lags up to a
            // second behind shots, so the count comes from the reconcile.
            ReadHeldWeapon(changed.Root);
        }

        // Server only, each tick: the gun in hand and what's loaded, from the server's own inventory, so reloads,
        // swapped magazines and spent rounds count straight away. The reconcile then carries the count to the client.
        public override void Refresh()
        {
            var raid = RaidServer.Instance;
            if (raid == null || !raid.IsRunning)
            {
                ReadHeldWeapon(null);
                _weaponController.SetLoadedRounds(0);
                return;
            }
            _weaponController.SetLoadedRounds(raid.LoadedRounds(Owner, _heldSlot));
            ReadHeldWeapon(raid.Inventory.Find(raid.CharacterIdOf(Owner)));
        }

        // The stats of the gun in hand, its magazine and the round it fires next. Everything is cleared first, so
        // nothing lingers from a gun that's no longer in hand. Null character: no gun.
        private void ReadHeldWeapon(ItemNode character)
        {
            _heldWeaponItem = character?.ChildInSlot(_heldSlot);
            _weaponController.ReadHeldWeapon();
        }

        private PlayerReplicatedData GetReplicatedData()
        {
            PlayerReplicatedData data = new PlayerReplicatedData(currentMoveInput, GameSettings.LookDegrees(currentLookInput), isJumping, isRunning, isFiring, isFireMode, isReloading);

            // Any accumulated inputs should be reset after sending to the server to avoid sending the same input multiple times.
            isJumping = false;
            isFireMode = false;
            isReloading = false;

            // If we eventually support gamepads, this will need to check if we're on a pad.
            currentLookInput = Vector2.zero;
            return data;
        }

        [Replicate]
        private void DoReplicate(PlayerReplicatedData data, ReplicateState state = ReplicateState.Invalid, Channel channel = Channel.Unreliable)
        {
            float deltaTime = (float)base.TimeManager.TickDelta;
            _random.Sync(data.GetTick());

            if (IsServerStarted)
            {
                Refresh();
            }

            bool skipUpdate = false;

            // Collect data and run predictions if you are a client but not the owner.
            if (!IsServerStarted && !IsOwner)
            {
                // If this is a regular tick, save the replicated data for future predictions.
                if (state.ContainsTicked())
                {
                    lastReplicatedData = data;
                }
                else if (state.IsFuture())
                {
                    if (data.GetTick() - lastReplicatedData.GetTick() > predictionLimit)
                    {
                        // Too far in the future, don't predict anything.
                        skipUpdate = true;
                    }
                    else
                    {
                        // Not yet too far in the future, predict based on the last replicated data.
                        data = lastReplicatedData;

                        // Any inputs that a player is unlikely to repeat should be unset.
                        data.jumpInput = false;
                        data.fireModeInput = false;
                        data.reloadInput = false;
                        data.lookInput = Vector2.zero;
                    }
                }
            }

            if (skipUpdate)
            {
                data.moveInput = Vector2.zero;
                data.lookInput = Vector2.zero;
                data.jumpInput = false;
                data.sprintInput = false;
                data.fireInput = false;
                data.reloadInput = false;
                data.fireModeInput = false;
            }

            _moveController.Replicate(new MoveController.MoveActions(data.moveInput, data.lookInput, data.jumpInput, data.sprintInput), state);
            _weaponController.Replicate(new WeaponController.WeaponActions(data.fireInput, data.fireModeInput, data.reloadInput), state);
        }


        public void OnPostTick()
        {

            CreateReconcile();
        }

        public override void CreateReconcile()
        {
            PlayerReconcileData data = new(_moveController.GetMoveState(), _weaponController.GetWeaponState());
            DoReconcile(data);
        }

        [Reconcile]
        private void DoReconcile(PlayerReconcileData data, Channel channel = Channel.Unreliable)
        {
            _moveController.Reconcile(data.moveState);
            _weaponController.Reconcile(data.weaponState);
        }
        public void Update()
        {
            if (!IsOwner) return;

        }

        public void Hit(NetworkConnection source, string ammoDefID)
        {
            if (IsServerStarted)
            {
                // TODO: Create separate hitboxes and check here.
                RaidServer.Instance?.Hit(Owner, source, ammoDefID, BodyPart.Torso);
            }
        }
    }
}