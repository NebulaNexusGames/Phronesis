using UnityEngine;

/// <summary>
/// Procedural seller animation for the cartographer. The Mapper is built from
/// plain cubes, so there is no Animator controller to drive. This component
/// plays the same four beats as <see cref="ShopSellerAnimator"/> (greeting, talk,
/// thank-you, farewell) by tilting the head and tipping the hat.
///
/// All motion is additive on top of the authored local transforms, so the model
/// never drifts even after many dialogue sessions.
/// </summary>
[DisallowMultipleComponent]
public sealed class MapperBoneAnimator : MonoBehaviour
{
    private Transform head;
    private Transform hat;
    private Transform torso;

    private Vector3 headBasePos;
    private Quaternion headBaseRot;
    private Vector3 hatBasePos;
    private Quaternion hatBaseRot;
    private Vector3 torsoBasePos;
    private Quaternion torsoBaseRot;

    private ShopSellerAnimation action = ShopSellerAnimation.Talk;
    private float actionTime;
    private float actionDuration;
    private bool playing;
    private float animationTime;

    private void Awake()
    {
        head = FindDeep(transform, "Head");
        torso = FindDeep(transform, "Troso");
        hat = head != null ? FindDeep(head, "Hat") : FindDeep(transform, "Hat");

        if (head != null)
        {
            headBasePos = head.localPosition;
            headBaseRot = head.localRotation;
        }
        if (hat != null)
        {
            hatBasePos = hat.localPosition;
            hatBaseRot = hat.localRotation;
        }
        if (torso != null)
        {
            torsoBasePos = torso.localPosition;
            torsoBaseRot = torso.localRotation;
        }
    }

    public void Play(ShopSellerAnimation kind)
    {
        if (EntityAnimationGroup.IsFrozen) return;

        action = kind;
        actionTime = 0f;
        playing = true;
        actionDuration = kind == ShopSellerAnimation.Greeting ? 1.35f
            : kind == ShopSellerAnimation.ThankYou ? 1.1f
            : kind == ShopSellerAnimation.Farewell ? 1.25f
            : 0.9f;
    }

    private void LateUpdate()
    {
        if (EntityAnimationGroup.IsFrozen) return;

        float dt = Time.unscaledDeltaTime;
        // Accumulate only active animation time. Using unscaledTime directly
        // would make the idle pose jump after a pause/photo-mode interval.
        animationTime += dt;
        float idle = Mathf.Sin(animationTime * 1.6f);
        float hatIdle = Mathf.Sin(animationTime * 1.05f + 0.7f);

        float headTilt = idle * 2f;
        float headNod = 0f;
        float headLift = 0f;
        float hatTilt = hatIdle * 3f;
        float hatLift = Mathf.Abs(hatIdle) * 0.05f;
        float torsoBounce = 0f;
        float torsoBow = 0f;

        if (playing)
        {
            actionTime += dt;
            float k = Mathf.Clamp01(actionTime / Mathf.Max(0.01f, actionDuration));
            float pulse = Mathf.Sin(k * Mathf.PI);

            switch (action)
            {
                case ShopSellerAnimation.Greeting:
                    // A polite bow and a lifted hat.
                    headNod = -12f * pulse;
                    hatLift = 0.45f * pulse;
                    hatTilt = 18f * pulse;
                    torsoBow = 5f * pulse;
                    break;

                case ShopSellerAnimation.Talk:
                    headNod = Mathf.Sin(actionTime * 9f) * 4f * (1f - k);
                    break;

                case ShopSellerAnimation.ThankYou:
                    headNod = Mathf.Sin(actionTime * 12f) * 8f * (1f - k);
                    torsoBounce = Mathf.Abs(Mathf.Sin(actionTime * 9f)) * 0.18f * (1f - k);
                    break;

                case ShopSellerAnimation.Farewell:
                    hatLift = 0.35f * pulse;
                    hatTilt = -24f * pulse;
                    headTilt += 6f * pulse;
                    break;
            }

            if (k >= 1f) playing = false;
        }

        if (head != null)
        {
            head.localPosition = headBasePos + new Vector3(0f, headLift, 0f);
            head.localRotation = headBaseRot * Quaternion.Euler(0f, 0f, headTilt + headNod);
        }
        if (hat != null)
        {
            hat.localPosition = hatBasePos + new Vector3(0f, hatLift, 0f);
            hat.localRotation = hatBaseRot * Quaternion.Euler(0f, 0f, hatTilt);
        }
        if (torso != null)
        {
            torso.localPosition = torsoBasePos + new Vector3(0f, torsoBounce, 0f);
            torso.localRotation = torsoBaseRot * Quaternion.Euler(0f, 0f, torsoBow);
        }
    }

    private static Transform FindDeep(Transform root, string name)
    {
        if (root == null) return null;
        if (root.name == name) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform found = FindDeep(root.GetChild(i), name);
            if (found != null) return found;
        }
        return null;
    }
}
