using UnityEngine;

/// <summary>
/// Shared allocation-free camera and frustum queries for the visibility passes.
/// The frustum cache is validated by the exact view-projection matrix, so a
/// camera can move between queries without leaving a stale frustum behind.
/// </summary>
internal static class CameraVisibility
{
    private static Camera[] cameraBuffer = new Camera[16];
    private static readonly Plane[] CachedPlanes = new Plane[6];

    private static Camera frustumCamera;
    private static Matrix4x4 frustumViewProjection;
    private static bool frustumValid;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        frustumCamera = null;
        frustumValid = false;
        for (int i = 0; i < cameraBuffer.Length; i++) cameraBuffer[i] = null;
    }

    /// <summary>
    /// Resolves the same camera as the previous per-pass implementation, but
    /// fills a reusable buffer instead of allocating Camera.allCameras.
    /// </summary>
    public static Camera ResolveCamera(ref Camera cachedCamera)
    {
        Camera main = Camera.main;
        if (main != null && main.isActiveAndEnabled)
        {
            cachedCamera = main;
            return main;
        }

        if (cachedCamera != null && cachedCamera.isActiveAndEnabled) return cachedCamera;

        int count = Camera.allCamerasCount;
        if (count <= 0)
        {
            cachedCamera = null;
            return null;
        }

        if (cameraBuffer.Length < count) cameraBuffer = new Camera[count];
        try
        {
            int filled = Camera.GetAllCameras(cameraBuffer);
            cachedCamera = filled > 0 ? cameraBuffer[0] : null;
        }
        catch (System.ArgumentException)
        {
            // The camera count can change between the count and fill calls.
            // Preserve the old behavior for that rare case.
            Camera[] cameras = Camera.allCameras;
            cachedCamera = cameras.Length > 0 ? cameras[0] : null;
        }
        return cachedCamera;
    }

    /// <summary>
    /// Copies the current six frustum planes into caller-owned storage. The
    /// cached planes are never exposed, so callers can safely apply their own
    /// margins without contaminating another visibility pass.
    /// </summary>
    public static void CalculateFrustum(Camera camera, Plane[] destination)
    {
        if (destination == null || destination.Length != 6)
            throw new System.ArgumentException("A camera frustum requires exactly six planes.", nameof(destination));

        Matrix4x4 viewProjection = camera.projectionMatrix * camera.worldToCameraMatrix;
        if (!frustumValid || frustumCamera != camera ||
            !viewProjection.Equals(frustumViewProjection))
        {
            GeometryUtility.CalculateFrustumPlanes(viewProjection, CachedPlanes);
            frustumCamera = camera;
            frustumViewProjection = viewProjection;
            frustumValid = true;
        }

        for (int i = 0; i < 6; i++) destination[i] = CachedPlanes[i];
    }
}
