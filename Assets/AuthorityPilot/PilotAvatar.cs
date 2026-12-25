using UnityEngine;
using UnityEngine.SceneManagement;

namespace AuthorityPilot
{
    internal readonly struct MoveInput
    {
        public readonly int Sequence;
        public readonly Vector2 Axis;
        public readonly float Yaw;
        public readonly byte Flags;
        public MoveInput(int sequence, Vector2 axis, float yaw, byte flags)
        {
            Sequence = sequence; Axis = axis; Yaw = yaw; Flags = flags;
        }
    }

    internal sealed class PilotAvatar
    {
        public const float Step = 1f / 30f;
        public const float StandHeight = 1.7f, CrouchHeight = 1.14f;
        public const float CapsuleRadius = .35f;
        private readonly CharacterController controller;
        private float vertical;
        private bool grounded, crouched, jumpHeld;
        private bool movementReview;
        private float reviewStandHeight, reviewEyeStand, reviewEye;
        private float StandBodyHeight => movementReview ? reviewStandHeight : StandHeight;
        public float EyeHeight => movementReview ? reviewEye : crouched ? 0.98f : 1.54f;
        public float BodyHeight => controller.height;
        public Vector3 Position => controller.transform.position;
        public float VerticalVelocity => vertical;
        public byte MovementFlags => (byte)((grounded ? 1 : 0) | (crouched ? 2 : 0) | (jumpHeld ? 4 : 0));
        public CollisionFlags LastCollision { get; private set; }
        internal bool IsAvailable => controller != null;
        internal bool HitBy(Ray ray, float distance, out RaycastHit hit) => controller.Raycast(ray, out hit, distance);

        public PilotAvatar(GameObject obj, LayerMask excludedLayers = default)
        {
            controller = obj.AddComponent<CharacterController>();
            controller.excludeLayers = excludedLayers;
            controller.radius = CapsuleRadius;
            controller.skinWidth = 0.035f;
            controller.minMoveDistance = 0f;
            controller.stepOffset = 0.24f;
            controller.slopeLimit = 36.87f;
            Resize(StandHeight);
        }

        public void StartMovementReview(Vector3 position, bool lowerStance)
        {
            movementReview = true;
            reviewStandHeight = lowerStance ? 1.65f : 1.70f;
            reviewEye = reviewEyeStand = lowerStance ? 1.5125f : 1.5236f;
            controller.stepOffset = 0f;
            controller.slopeLimit = 90f;
            Restore(position, 0f, 1);
        }

        public void StopMovementReview()
        {
            movementReview = false;
            controller.stepOffset = .24f;
            controller.slopeLimit = 36.87f;
            Resize(StandHeight);
        }

        public void UpdateReviewEye(float delta)
        {
            reviewEye = Mathf.MoveTowards(reviewEye, crouched ? 1f : reviewEyeStand,
                (reviewEyeStand - 1f) * delta / .1f);
        }

        public void Restore(Vector3 position, float velocityY, byte flags, float? height = null)
        {
            grounded = (flags & 1) != 0;
            crouched = (flags & 2) != 0;
            jumpHeld = (flags & 4) != 0;
            vertical = velocityY;
            controller.enabled = false;
            controller.transform.position = position;
            Resize(height ?? (crouched ? CrouchHeight : StandBodyHeight));
            controller.enabled = true;
        }

        public void StepInput(MoveInput input)
        {
            bool duck = (input.Flags & 2) != 0;
            var physics = controller.gameObject.scene.GetPhysicsScene();
            if (duck != crouched && (duck || !physics.SphereCast(
                Position + Vector3.up * (CrouchHeight - 0.35f), 0.34f, Vector3.up,
                out _, StandBodyHeight - CrouchHeight, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)))
            {
                crouched = duck;
                if (!movementReview)
                    Resize(crouched ? CrouchHeight : StandBodyHeight);
            }
            if (movementReview)
                Resize(Mathf.MoveTowards(controller.height, crouched ? CrouchHeight : StandBodyHeight,
                    (StandBodyHeight - CrouchHeight) * Step / .1f));
            bool jumping = (input.Flags & 1) != 0;
            vertical = jumping && !jumpHeld && grounded && !crouched
                ? Mathf.Sqrt(20f) : (grounded ? 0f : vertical) - 10f * Step;
            jumpHeld = jumping;
            float speed = crouched ? 1.75f : (input.Flags & 4) != 0 ? 3.5f : 7f;
            Vector3 motion = Quaternion.Euler(0f, input.Yaw, 0f) *
                new Vector3(input.Axis.x * speed, vertical, input.Axis.y * speed);
            LastCollision = controller.Move(motion * Step);
            grounded = (LastCollision & CollisionFlags.Below) != 0 && vertical <= 0f;
            if (grounded || (LastCollision & CollisionFlags.Above) != 0)
                vertical = 0f;
        }

        private void Resize(float height)
        {
            // Height and center are always set together here. Avoid rebuilding an unchanged capsule on replay.
            if (controller.height == height && controller.center.y == height * .5f) return;
            controller.height = height;
            controller.center = Vector3.up * (height / 2f);
        }
    }
}
