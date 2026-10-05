// Include in a .hlsl file, use via Custom Function node or #include
#ifndef UBER_SSR_INCLUDED
#define UBER_SSR_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

// View-space position -> screen UV (0-1, flipped on top-left-origin platforms).
// Works for perspective and orthographic projections (w is 1 in ortho).
float2 SSR_ViewToUV(float3 positionVS)
{
    float4 clip = mul(UNITY_MATRIX_P, float4(positionVS, 1.0));
    float2 uv = (clip.xy / clip.w) * 0.5 + 0.5;
    #if UNITY_UV_STARTS_AT_TOP
        uv.y = 1.0 - uv.y;
    #endif
    return uv;
}

// Raw depth buffer value -> eye depth. Perspective depth is non-linear, orthographic is linear.
float SSR_SceneEyeDepth(float2 uv)
{
    float raw = SampleSceneDepth(uv);
    if (unity_OrthoParams.w > 0.5)
        return LinearDepthToEyeDepth(raw);
    return LinearEyeDepth(raw, _ZBufferParams);
}

// positionVS: view-space position of water pixel
// reflectDirVS: normalized view-space reflection direction
// Returns: float4(color.rgb, hitMask)
float4 TraceSSR(float3 positionVS, float3 reflectDirVS, int steps, float maxDist, float thickness, float3 normalVS)
{
    if (steps < 1)
        return float4(0, 0, 0, 0);

    // View direction in view space (pointing towards camera from pixel).
    // Perspective rays fan out from the camera; orthographic rays are all parallel to the view axis.
    float3 viewDirVS = (unity_OrthoParams.w > 0.5) ? float3(0, 0, 1) : normalize(-positionVS);

    // cosTheta is 1.0 when looking straight down, 0.0 at grazing angles
    float cosTheta = saturate(dot(normalVS, viewDirVS));

    // Exponentiate cosTheta to make the transitions steeper/concentrated at normal angles
    float angleWeight = pow(cosTheta, 1.5);

    // Dynamic scale: shrink max distance at steep angles (down to 25%)
    float actualMaxDist = lerp(maxDist, maxDist * 0.25, angleWeight);

    // Dynamic scale: increase steps at steep angles (up to 2x)
    int actualSteps = max((int)lerp((float)steps, (float)steps * 2.0, angleWeight), 1);

    float stepSize = actualMaxDist / actualSteps;

    // Screen pixel coordinates for dithering
    float2 pixCoord = SSR_ViewToUV(positionVS) * _ScreenParams.xy;

    // Fast Interleaved Gradient Noise (IGN) for dithering
    float dither = frac(52.9829189 * frac(dot(pixCoord, float2(0.0605, 0.0598))));

    // Offset starting position of the ray by the dither factor to break up banding
    float3 rayPos = positionVS + reflectDirVS * stepSize * dither;
    float2 hitUV = 0.5; // valid fallback so a miss never samples a screen corner
    float hit = 0;

    UNITY_LOOP
    for (int i = 0; i < actualSteps; i++)
    {
        rayPos += reflectDirVS * stepSize;

        float2 uv = SSR_ViewToUV(rayPos);

        // Ray left the screen -> no hit
        if (any(uv < 0) || any(uv > 1)) break;

        // Compare ray depth vs scene depth (view space, -Z forward)
        float diff = -rayPos.z - SSR_SceneEyeDepth(uv);
        if (diff > 0 && diff < thickness)
        {
            // Binary search refinement for a sharper hit
            float3 lo = rayPos - reflectDirVS * stepSize;
            float3 hi = rayPos;
            for (int j = 0; j < 5; j++)
            {
                float3 mid = (lo + hi) * 0.5;
                if (-mid.z > SSR_SceneEyeDepth(SSR_ViewToUV(mid))) hi = mid; else lo = mid;
            }
            hitUV = SSR_ViewToUV(hi);
            hit = 1;
            break;
        }
    }

    // Fade near screen edges so misses blend smoothly into fallback
    float2 edge = smoothstep(0.0, 0.1, hitUV) * (1.0 - smoothstep(0.9, 1.0, hitUV));
    float fade = edge.x * edge.y * hit;

    // View-angle fade: smoothly fade out SSR when looking straight down (transitioning to fallback)
    // This hides residual blockiness when looking directly perpendicular to the water surface
    float viewAngleFade = 1.0 - pow(cosTheta, 3.0);
    fade *= viewAngleFade;

    float3 color = SampleSceneColor(hitUV) * hit;
    return float4(color, fade);
}

// Entry point for Unity Shader Graph Custom Function node (split Vector3 color and Vector1 mask)
void TraceSSR_float(
    float3 positionVS,
    float3 reflectDirVS,
    float steps,
    float maxDist,
    float thickness,
    float3 normalVS,
    out float3 OutColor,
    out float OutMask)
{
    float4 result = TraceSSR(positionVS, reflectDirVS, (int)steps, maxDist, thickness, normalVS);
    OutColor = result.rgb;
    OutMask = result.a;
}

// Half precision overload for Shader Graph. View-space positions and depth need full
// precision, so the work is done in float and only the outputs are narrowed.
void TraceSSR_half(
    half3 positionVS,
    half3 reflectDirVS,
    half steps,
    half maxDist,
    half thickness,
    half3 normalVS,
    out half3 OutColor,
    out half OutMask)
{
    float3 color;
    float mask;
    TraceSSR_float(positionVS, reflectDirVS, steps, maxDist, thickness, normalVS, color, mask);
    OutColor = (half3)color;
    OutMask = (half)mask;
}

#endif
