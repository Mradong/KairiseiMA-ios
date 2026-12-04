using UnityEngine;

namespace Kairisei.Recovery
{
    // The authored idle/run clips carry root motion, which would walk the model out of the chase
    // view. The anchor pins the model transform every frame while the bones keep animating.
    public sealed class ExploreCharacterAnchor : MonoBehaviour
    {
        public Vector3 AnchorPosition;
        public Quaternion AnchorRotation = Quaternion.identity;
        // The clips also translate the skeleton root; pinning it keeps the mesh on the spot.
        public Transform RootBone;
        public Vector3 RootLocalPosition;

        private void LateUpdate()
        {
            transform.position = AnchorPosition;
            transform.rotation = AnchorRotation;
            if (RootBone != null) RootBone.localPosition = RootLocalPosition;
        }
    }
}
