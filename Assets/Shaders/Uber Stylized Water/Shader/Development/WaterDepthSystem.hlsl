#ifndef WATER_DEPTH_SYSTEM_INCLUDED
#define WATER_DEPTH_SYSTEM_INCLUDED

// =====================================================================
// Modular water depth / projection system for URP. Ortho + perspective safe.
// Three independent nodes so you can branch and post-process between them.
// World-space ground UV (flowing-water foam + caustics) is just the .xz of
// the position from node 1 — use a Split, no extra node needed.
// All run in the fragment stage. Keep node Precision = Single.
// =====================================================================

// ---------------------------------------------------------------------
// 1. Reconstruct the opaque ground world position behind a water pixel.
//    Call it twice: with the plain screen UV (depth/foam) and with your
//    refracted UV (caustics/shadow). IsValid = 0 on sky / no geometry.
//    Inverse view-projection handles the perspective divide and the
//    platform depth convention; same path for ortho (w==1) and perspective.
// ---------------------------------------------------------------------
void ReconstructGroundWS_float(float2 ScreenUV, float RawDepth,
                               out float3 GroundWorldPos, out float IsValid)
{
    // The depth texture holds device depth in the platform's own convention, which the
    // inverse view-projection already matches, so reversed-Z needs no handling. Without
    // reversed Z (OpenGL/GLES/WebGL) clip-space depth is [-1,1] while the texture is
    // [0,1], so remap it first. IsValid below compares the unmodified raw value.
    #if UNITY_REVERSED_Z
        float deviceDepth = RawDepth;
    #else
        float deviceDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, RawDepth);
    #endif
    GroundWorldPos = ComputeWorldSpacePosition(ScreenUV, deviceDepth, UNITY_MATRIX_I_VP);
    IsValid = (RawDepth == UNITY_RAW_FAR_CLIP_VALUE) ? 0.0 : 1.0;
}

void ReconstructGroundWS_half(float2 ScreenUV, float RawDepth,
                              out float3 GroundWorldPos, out float IsValid)
{
    ReconstructGroundWS_float(ScreenUV, RawDepth, GroundWorldPos, IsValid);
}
// ---------------------------------------------------------------------
// 2. Map a ground XZ back to the MESH UV of the surface point above it,
//    so mesh-UV foam (basin water) and its projected shadow stay in sync.
//    Straight overhead: LightDirWS = (0,-1,0), Depth ignored.
//    Angled sun: pass the real (downward) light dir to skew the caster.
//    Locally inverts (world XZ -> mesh UV) via screen-space derivatives:
//    exact on a flat planar-UV surface, first-order accurate otherwise.
//    Feed GroundXZ from the REFRACTED reconstruction so it matches the
//    refracted ground the player sees.
// ---------------------------------------------------------------------
void GroundToMeshUV_float(float2 GroundXZ, float2 SurfaceWorldXZ, float2 SurfaceUV,
                          float3 LightDirWS, float Depth,
                          out float2 ProjectedUV)
{
    float down = max(-LightDirWS.y, 1e-3);
    float2 targetXZ = GroundXZ - (LightDirWS.xz / down) * Depth;

    float2 dUVx = ddx(SurfaceUV);
    float2 dUVy = ddy(SurfaceUV);

    float2 dWx  = ddx(SurfaceWorldXZ);
    float2 dWy  = ddy(SurfaceWorldXZ);

    float det    = dWx.x * dWy.y - dWx.y * dWy.x;
    float invDet = 1.0 / (det + (det >= 0 ? 1e-8 : -1e-8));
    float2x2 invW = float2x2(dWy.y, -dWy.x, -dWx.y, dWx.x) * invDet;

    float2 screenDelta = mul(invW, targetXZ - SurfaceWorldXZ);
    ProjectedUV = SurfaceUV + dUVx * screenDelta.x + dUVy * screenDelta.y;
}

// ---------------------------------------------------------------------
// 3. Both depths from the same two world points (call after reconstruction).
//    VerticalDepth : camera-independent  -> edge / intersection foam
//    ViewDepth     : ray path length     -> color absorption blend
// ---------------------------------------------------------------------
void WaterDepths_float(float3 SurfaceWorldPos, float3 GroundWorldPos,
                       out float VerticalDepth, out float ViewDepth)
{
    ViewDepth = distance(SurfaceWorldPos, GroundWorldPos);
    
    // Reconstruct world-space normal of the water surface using screen-space derivatives
    float3 dX = ddx(SurfaceWorldPos);
    float3 dY = ddy(SurfaceWorldPos);
    // Degenerate quads (zero-area derivatives) would make normalize() return NaN, so fall
    // back to a flat, upward normal. Flip to face up with an explicit test: sign(0) is 0.
    float3 crossXY = cross(dX, dY);
    float  lenSq   = dot(crossXY, crossXY);
    float3 normalWS = (lenSq > 1e-12) ? crossXY * rsqrt(lenSq) : float3(0, 1, 0);
    normalWS *= (normalWS.y >= 0.0) ? 1.0 : -1.0;
    
    // Project ground position vertically to the sloped water surface plane
    float denom = max(abs(normalWS.y), 0.0001);
    float Y_water = SurfaceWorldPos.y - (normalWS.x * (GroundWorldPos.x - SurfaceWorldPos.x) + normalWS.z * (GroundWorldPos.z - SurfaceWorldPos.z)) / denom;
    
    VerticalDepth = max(Y_water - GroundWorldPos.y, 0.0);
}

#endif
