// UNITY_SHADER_NO_UPGRADE
// SUBSURFACE SCATTERING MASK FOR STYLIZED WATER
// Generates a mask indicating where sunlight shines through wave crests.

#ifndef SUBSURFACE_MASK_INCLUDED
#define SUBSURFACE_MASK_INCLUDED

// ─────────────────────────────────────────────────────────────────────
// Main Function
// Computes a stylized SSS mask based on view direction, light direction,
// and wave height (to restrict SSS to wave tips).
// ─────────────────────────────────────────────────────────────────────
void SubsurfaceMask_float(
    float3 WorldNormal,          // Wave-perturbed normal
    float3 ViewDirection,        // Normalized direction from surface to camera
    float3 LightDirection,       // Normalized direction TO the light
    float  NormalDistortion,     // How much the normal distorts the light wrap (0.0 - 1.0)
    float  Power,                // Sharpness of the scattering (higher = tighter spot)
    float  Scale,                // Overall intensity multiplier
    float  WaveHeight,           // Height of the wave at this pixel (from WaveGenerator)
    float  HeightMaskStrength,   // How strongly to mask SSS to the tips (0 = valid everywhere, 1 = tips only)
    float  HeightMaskOffset,     // Offset for the height mask (controls "how deep" the SSS goes)
    float  ShadowAttenuation,    // 0 = in shadow, 1 = fully lit
    out float Mask               // Final SSS intensity (0-1)
)
{
    // 1. Normalize Vectors
    float3 N = normalize(WorldNormal);
    float3 V = normalize(ViewDirection);
    float3 L = normalize(LightDirection);

    // 2. Distorted Back-Light Vector
    // We distort the light vector by the normal to simulate light wrapping around the wave volume.
    // H represents the "perfect" direction for SSS.
    // The sum cancels to zero when the sun is overhead, the water is flat and NormalDistortion = 1,
    // so guard the normalize and fall back to the normal.
    float3 Hraw = -L + N * NormalDistortion;
    float HlenSq = dot(Hraw, Hraw);
    float3 H = (HlenSq > 1e-8) ? Hraw * rsqrt(HlenSq) : N;

    // 3. View-Dependent Scattering (The "Core" SSS)
    // Measures how much we are looking "through" the wave towards the light.
    // The floor keeps pow() away from pow(0, 0), which is undefined (NaN) on some GPUs.
    float VdotH = saturate(dot(V, H));
    float scattering = pow(max(VdotH, 1e-5), Power);

    // 4. Height Masking
    // Restricts SSS to the upper parts of the waves (crests).
    // Assumes WaveHeight is generally positive (e.g., -1 to 1 or 0 to 1 range).
    // We want higher values to have SSS, lower values to have none.
    float heightMask = saturate((WaveHeight + HeightMaskOffset) * HeightMaskStrength);
    
    // Optional: Smoothstep for softer height transition
    heightMask = smoothstep(0.0, 1.0, heightMask);

    // 5. Back-Face Logic
    // SSS should primarily be visible when looking *into* the light.
    // If the light is behind the viewer (dot(V, L) > 0), SSS should diminish.
    // (Optional: simple version just uses VdotH, but we can enforce back-lighting)
    // float backLightLogic = saturate(-dot(V, L)); // 1 when looking at light, 0 when looking away

    // 6. Combine
    // Scattering * Intensity * HeightMask * Shadow * LightColorLogic (handled externally or here)
    float mask = scattering * Scale * heightMask * ShadowAttenuation;

    Mask = mask;
}

// Half precision overload for Shader Graph. Does the work in float so the small epsilons
// above survive, and narrows only the output.
void SubsurfaceMask_half(
    half3 WorldNormal,
    half3 ViewDirection,
    half3 LightDirection,
    half  NormalDistortion,
    half  Power,
    half  Scale,
    half  WaveHeight,
    half  HeightMaskStrength,
    half  HeightMaskOffset,
    half  ShadowAttenuation,
    out half Mask
)
{
    float mask;
    SubsurfaceMask_float(WorldNormal, ViewDirection, LightDirection, NormalDistortion, Power, Scale,
                         WaveHeight, HeightMaskStrength, HeightMaskOffset, ShadowAttenuation, mask);
    Mask = (half)mask;
}

#endif
