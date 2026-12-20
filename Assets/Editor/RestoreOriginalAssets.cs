#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;

[InitializeOnLoad]
internal static class RestoreOriginalAssets
{
    private const string Output = @"C:\Temp\opencode\original_artifacts.txt";

    static RestoreOriginalAssets()
    {
        // Recovery probing is opt-in through executeMethod only. It must never
        // rewrite project data while the editor is opening a scene.
    }

    public static void DumpPathHashes()
    {
        string[] paths = { "Model", "Model/AttackPivot", "Model/AttackPivot/WeaponMount", "WeaponMount" };
        for (int i = 0; i < paths.Length; i++)
            Debug.Log("[RestoreOriginalAssets] " + paths[i] + " = " + Animator.StringToHash(paths[i]));
    }

    private static readonly string[] OriginalGuids =
    {
        "4a15473ba375c0276d0c09802fbfd773", // Idle
        "c5e99183de86cfcbc68abe272c456d9a", // Jump
        "d8208a7764fb7c1f8efceea7d1e4890f", // Land
        "49b16dd44b637f4bb1316afc0b479ce8", // HardLand
        "cd22b37f55b9af385f329da890f0545a", // Merge
        "e0939d3116f3cfe2961370aa354c64aa", // Split
        "dc93b49dc72cf7dc8be1b72ab38c7dea", // Love.controller
    };

    public static void ProbeArtifactIds()
    {
        try
        {
            Assembly asm = typeof(AssetDatabase).Assembly;
            Type db = asm.GetType("UnityEditor.Experimental.AssetDatabaseExperimental");
            Type idType = asm.GetType("UnityEditor.Experimental.ImportResultID");
            MethodInfo paths = FindMethod(db, "GetArtifactPaths", 2);
            using (StreamWriter w = new StreamWriter(@"C:\Temp\opencode\artifact_id_paths.txt", false))
            {
                foreach (string line in File.ReadAllLines(@"C:\Temp\opencode\artifact_ids.txt"))
                {
                    string[] parts = line.Split('\t');
                    if (parts.Length < 3) continue;
                    string hex = parts[2];
                    Hash128 hash = new Hash128(
                        ParseChunkReversed(hex, 0),
                        ParseChunkReversed(hex, 8),
                        ParseChunkReversed(hex, 16),
                        ParseChunkReversed(hex, 24));
                    ConstructorInfo ctor = idType.GetConstructor(
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                        null, new[] { typeof(Hash128) }, null);
                    object id = ctor.Invoke(new object[] { hash });
                    object[] args = { id, null };
                    w.WriteLine("  hash.ToString=" + hash + " id.ToString=" + id);
                    bool ok = (bool)paths.Invoke(null, args);
                    w.WriteLine(parts[0] + " #" + parts[1] + " " + parts[2] + " found=" + ok);
                    string[] result = (string[])args[1];
                    if (result != null)
                        for (int p = 0; p < result.Length; p++) w.WriteLine("  " + result[p]);
                }
            }
            Debug.Log("[RestoreOriginalAssets] Probed artifact IDs.");
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
    }

    public static void InspectModels()
    {
        using (StreamWriter w = new StreamWriter(@"C:\Temp\opencode\model_info.txt", false))
        {
            string[] names = { "Sword", "Hammer", "Frisbee", "Acid", "Scythe", "Knife" };
            for (int i = 0; i < names.Length; i++)
            {
                string path = "Assets/Models/" + names[i] + ".fbx";
                GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                string fileGuid;
                long fileId;
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(go, out fileGuid, out fileId);
                w.WriteLine("=== " + path + " loaded=" + (go != null) + " guid=" + AssetDatabase.AssetPathToGUID(path) + " fileID=" + fileId);
                if (go == null) continue;
                Bounds bounds = new Bounds(go.transform.position, Vector3.zero);
                Renderer[] renderers = go.GetComponentsInChildren<Renderer>(true);
                for (int r = 0; r < renderers.Length; r++) bounds.Encapsulate(renderers[r].bounds);
                w.WriteLine("  bounds=" + bounds.size + " scale=" + go.transform.localScale + " lossy=" + go.transform.lossyScale);
                Transform[] transforms = go.GetComponentsInChildren<Transform>(true);
                for (int t = 0; t < transforms.Length; t++)
                {
                    MeshFilter mf = transforms[t].GetComponent<MeshFilter>();
                    MeshRenderer mr = transforms[t].GetComponent<MeshRenderer>();
                    w.WriteLine("  " + transforms[t].name + " mesh=" + (mf != null && mf.sharedMesh != null ? mf.sharedMesh.name : "none") +
                        " renderer=" + (mr != null) + " pos=" + transforms[t].localPosition + " rot=" + transforms[t].localEulerAngles);
                }
            }
        }
        Debug.Log("[RestoreOriginalAssets] Inspected models.");
    }

    public static void DumpArtifactApi()
    {
        Assembly asm = typeof(AssetDatabase).Assembly;
        using (StreamWriter w = new StreamWriter(@"C:\Temp\opencode\artifact_api_reflect.txt", false))
        {
            foreach (string name in new[] { "UnityEditor.Experimental.ImportResultID", "UnityEditor.Experimental.ArtifactKey", "UnityEditor.Experimental.AssetDatabaseExperimental" })
            {
                Type t = asm.GetType(name);
                w.WriteLine("=== " + name + " found=" + (t != null));
                if (t == null) continue;
                foreach (MemberInfo m in t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    w.WriteLine("  " + m.MemberType + " " + m);
            }
        }
        Debug.Log("[RestoreOriginalAssets] Dumped reflection API.");
    }

    public static void LookupOriginalArtifacts()
    {
        try
        {
            Assembly asm = typeof(AssetDatabase).Assembly;
            Type db = asm.GetType("UnityEditor.Experimental.AssetDatabaseExperimental");
            Type keyType = asm.GetType("UnityEditor.Experimental.ArtifactKey");
            Type idType = asm.GetType("UnityEditor.Experimental.ImportResultID");
            MethodInfo create = FindMethod(db, "CreateArtifactKey", 1);
            MethodInfo lookup = FindMethod(db, "LookupArtifact", 1);
            MethodInfo paths = FindMethod(db, "GetArtifactPaths", 2);

            using (StreamWriter w = new StreamWriter(Output, false))
            {
                w.WriteLine("methods: create=" + create + " lookup=" + lookup + " paths=" + paths);
                for (int i = 0; i < OriginalGuids.Length; i++)
                {
                    GUID guid = new GUID(OriginalGuids[i]);
                    w.WriteLine("=== " + OriginalGuids[i] + " path=" + AssetDatabase.GUIDToAssetPath(OriginalGuids[i]));
                    object key = create.Invoke(null, new object[] { guid });
                    object id = lookup.Invoke(null, new[] { key });
                    w.WriteLine("  key=" + key + " id=" + id);
                    object[] args = { id, null };
                    bool ok = (bool)paths.Invoke(null, args);
                    w.WriteLine("  found=" + ok);
                    string[] result = (string[])args[1];
                    if (result != null)
                        for (int p = 0; p < result.Length; p++) w.WriteLine("    " + result[p]);
                }
            }
            Debug.Log("[RestoreOriginalAssets] Dumped original artifact lookup to " + Output);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
    }

    private static uint ParseChunkReversed(string hex, int start)
    {
        byte[] bytes = new byte[4];
        for (int i = 0; i < 4; i++)
            bytes[i] = Convert.ToByte(hex.Substring(start + i * 2, 2), 16);
        return BitConverter.ToUInt32(bytes, 0);
    }

    private static MethodInfo FindMethod(Type type, string name, int parameterCount)
    {
        if (type == null) return null;
        foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            if (method.Name == name && method.GetParameters().Length == parameterCount)
                return method;
        return null;
    }
}
#endif
