using UnityEngine;
using FishNet.Connection;
using FishNet.Object;
using FishNet.Object.Synchronizing;
using RaidZero.Shared.Inventory;


namespace RaidZero.Shared
{

    // Entities that should respond in some way to bullet hits.
    public interface IDamageable
    {
        void Hit(NetworkConnection source, string ammoDefID);
    }

    // Living entities with character controllers and movement stats.
    [RequireComponent(typeof(MoveController))]
    public abstract class LivingEntity : NetworkBehaviour
    {
        protected Utils.SyncedRandom _random;
        public Utils.SyncedRandom SyncedRandom => _random;

        // Access to weapon if entity has them, return null by default.
        public virtual bool HasGun => false;
        public virtual ItemNode GunItem => null;
        public virtual string GunSlot => "";
        private readonly SyncVar<uint> _baseSeed = new();

        protected MoveController _moveController;
        public MoveController GetMoveController() => _moveController;

        // Tells the entity to pull relevant info from the server.
        public abstract void Refresh();

        public virtual void Awake()
        {
            _moveController = GetComponent<MoveController>();
        }

        public override void OnStartServer()
        {
            _baseSeed.Value = (uint)Random.Range(int.MinValue, int.MaxValue);
            ResetRandom();
        }

        public override void OnStartClient()
        {
            ResetRandom();
        }

        private void ResetRandom() => _random = new Utils.SyncedRandom(_baseSeed.Value);


    }
}
