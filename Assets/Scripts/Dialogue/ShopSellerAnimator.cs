using UnityEngine;

public enum ShopSellerAnimation
{
    Greeting,
    Talk,
    ThankYou,
    Farewell
}

/// <summary>
/// Plays the four seller animations configured in the disconnected
/// "Анимации продавца" graph node. Supports both Animator states/triggers and
/// plain AnimationClips when the seller has no controller.
/// </summary>
[DisallowMultipleComponent]
public class ShopSellerAnimator : MonoBehaviour
{
    private Animator animator;
    private string greetingState;
    private string talkState;
    private string thankYouState;
    private string farewellState;
    private AnimationClip greetingClip;
    private AnimationClip talkClip;
    private AnimationClip thankYouClip;
    private AnimationClip farewellClip;
    private Animation legacyAnimation;
    private MapperBoneAnimator boneAnimator;

    public void Configure(ShopSellerAnimationSettings settings)
    {
        if (settings == null) return;

        animator = settings.animator != null ? settings.animator : GetComponentInChildren<Animator>(true);
        boneAnimator = GetComponentInChildren<MapperBoneAnimator>(true);
        greetingState = settings.greetingState;
        talkState = settings.talkState;
        thankYouState = settings.thankYouState;
        farewellState = settings.farewellState;
        greetingClip = settings.greetingClip;
        talkClip = settings.talkClip;
        thankYouClip = settings.thankYouClip;
        farewellClip = settings.farewellClip;
    }

    public void Play(ShopSellerAnimation kind)
    {
        if (EntityAnimationGroup.IsFrozen) return;

        // The cartographer has no controller; its motion is procedural.
        if (boneAnimator != null) boneAnimator.Play(kind);

        string state = StateFor(kind);
        AnimationClip clip = ClipFor(kind);

        if (animator != null && !string.IsNullOrEmpty(state))
            AnimatorSafety.PlayTriggerOrState(animator, state);

        if (clip != null)
        {
            if (legacyAnimation == null) legacyAnimation = GetComponent<Animation>();
            if (legacyAnimation == null) legacyAnimation = gameObject.AddComponent<Animation>();
            if (legacyAnimation.GetClip(clip.name) == null) legacyAnimation.AddClip(clip, clip.name);
            legacyAnimation.Play(clip.name);
        }
    }

    private string StateFor(ShopSellerAnimation kind)
    {
        switch (kind)
        {
            case ShopSellerAnimation.Greeting: return greetingState;
            case ShopSellerAnimation.Talk: return talkState;
            case ShopSellerAnimation.ThankYou: return thankYouState;
            case ShopSellerAnimation.Farewell: return farewellState;
            default: return string.Empty;
        }
    }

    private AnimationClip ClipFor(ShopSellerAnimation kind)
    {
        switch (kind)
        {
            case ShopSellerAnimation.Greeting: return greetingClip;
            case ShopSellerAnimation.Talk: return talkClip;
            case ShopSellerAnimation.ThankYou: return thankYouClip;
            case ShopSellerAnimation.Farewell: return farewellClip;
            default: return null;
        }
    }
}
