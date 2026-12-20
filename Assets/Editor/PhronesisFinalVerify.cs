#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

internal static class PhronesisFinalVerify
{
    [MenuItem("Phronesis/Verify Everything")]
    public static void Run()
    {
        WeaponPrefabAdapter.Verify();
        WeaponBehaviorSetup.Verify();
        WeaponTimingSetup.Verify();
        WeaponAnimationDisplaySetup.Verify();
        RequestedGameplaySetup.Verify();
        ShieldAbilitySetup.Verify();
        ScenePolishSetup.Verify();
        RestoreWeaponsAndAnimations.Verify();
        DummyDamageSoundSetup.Verify();
        CrystalRollerSetup.Verify();
        Debug.Log("[PhronesisFinalVerify] All checks passed.");
    }
}
#endif
