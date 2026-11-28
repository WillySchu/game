using System;
using UnityEngine;

namespace RaidZero.Shared
{
    public class SyncHandGrip : MonoBehaviour
    {
        [SerializeField] private GameObject _hand;
        [SerializeField] private GameObject _grip;

        // Update is called once per frame
        void Update()
        {
            _grip.transform.SetPositionAndRotation(_hand.transform.position, _hand.transform.rotation);
        }
    }
}
