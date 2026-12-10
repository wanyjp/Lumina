// Lumina widget glass material: GPU optical baking (P3-04 P1).
//
// Four passes, fixed pipeline:
//   1) PSDownsample  monitor frame -> target-size bitmap (2x2 box)
//   2) PSBlur        separable Gaussian, horizontal
//   3) PSBlur        separable Gaussian, vertical (sigma = 6 texels ~ 12px on screen)
//   4) PSGlass       edge displacement + R/B chroma + saturation, output is read back
//
// Scope: this file only does optics. Tint / rim stay on the WPF brushes so that
// theme switching keeps working through dynamic resources.
//
// IMPORTANT: keep this file ASCII-only. D3DCompile receives an ANSI string, and
// non-ASCII comments break tokenization on some code pages (truncated identifiers).

Texture2D<float4> Source : register(t0);
// Unblurred copy of the same crop. The refraction band mixes it back in so the
// bent edge keeps its detail instead of showing a doubly-blurred smear.
Texture2D<float4> Sharp : register(t1);
SamplerState LinearSampler : register(s0);

cbuffer Params : register(b0)
{
    float2 TargetSize;      // output texture size in pixels
    float2 CropSize;        // cropped source size in pixels
    float2 CardOffset;      // card top-left in output pixels
    float2 CardSize;        // card size in output pixels
    float CornerRadius;     // card corner radius in output pixels
    float RefractBand;      // refraction band width in pixels
    float RefractStrength;  // max edge displacement in pixels
    float Chroma;           // chroma strength: R/B offset relative to G
    float Saturation;       // saturation gain
    float2 BlurDirection;   // (1,0) horizontal, (0,1) vertical
    float TapSpacing;       // gaussian tap spacing in target texels (<= 0.5 * sigma)
    float TapCount;         // number of taps actually used (odd)
    float2 Frost;           // x = lift, y = gain (affine frosting)
    float Pad0;             // alignment: keeps Weights on a register boundary
    float2 Light;           // light direction in card space (unit vector)
    float EdgeGlow;         // rim light strength
    float EdgeGlowWidth;    // rim light falloff width in texels
    float EdgeShade;        // how much the away-from-light edge is darkened
    float3 Pad1;
    // Declared as float4[8] on purpose: a scalar array in a constant buffer is
    // addressed with a 16-byte stride by the compiler, so a plain float[32] ends up
    // reading every fourth weight (kernel sum 0.29 -> the whole pane went 3x dark).
    // Eight float4 blocks match the C# side one-to-one.
    float4 Weights[8];      // 32 normalized gaussian weights
};

struct VSOutput
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD0;
};

// Mirrored addressing: inside [0,1] it is the identity, outside it folds back.
// Clamp (the sampler default) would stretch the border texel into a streak; both
// reference implementations mirror for the same reason, so the glass edge never
// smears and we can keep the padding small.
float TapWeight(int index)
{
    return Weights[index >> 2][index & 3];
}

float2 MirrorUv(float2 uv)
{
    float2 folded = abs(uv);
    return 1.0 - abs(1.0 - fmod(folded, 2.0));
}

// Full-screen triangle generated from SV_VertexID: no vertex buffer needed.
VSOutput VSFullscreen(uint vertexId : SV_VertexID)
{
    VSOutput output;
    float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
    output.Uv = uv;
    output.Position = float4((uv.x * 2.0) - 1.0, 1.0 - (uv.y * 2.0), 0.0, 1.0);
    return output;
}

// 2x2 box downsample. The tap offsets must follow the actual sampling footprint
// (CropSize / TargetSize texels), not a fixed half texel: with a fixed offset the
// filter under-samples whenever the ratio is not exactly 2 and the result aliases
// into a visible pixel grid. 0.25 / TargetSize in UV equals footprint/4 in texels.
float4 PSDownsample(VSOutput input) : SV_Target
{
    float2 offset = 0.25 / TargetSize;
    float2 uv = input.Uv;

    float4 color = Source.Sample(LinearSampler, uv + float2(-offset.x, -offset.y));
    color += Source.Sample(LinearSampler, uv + float2(offset.x, -offset.y));
    color += Source.Sample(LinearSampler, uv + float2(-offset.x, offset.y));
    color += Source.Sample(LinearSampler, uv + float2(offset.x, offset.y));
    return color * 0.25;
}

// Separable Gaussian. Tap spacing is computed on the CPU (GlassBlurKernel) and kept
// at or below 0.25 * sigma: coarse taps turn the kernel into a handful of spikes and
// leave a comb pattern whose period equals the spacing (visible as 9px "grain").
float4 PSBlur(VSOutput input) : SV_Target
{
    float2 offset = (BlurDirection / TargetSize) * TapSpacing;
    float4 color = Source.Sample(LinearSampler, MirrorUv(input.Uv)) * TapWeight(0);

    int count = (int)TapCount;
    [loop]
    for (int i = 1; i < count; i++)
    {
        float weight = TapWeight(i);
        color += Source.Sample(LinearSampler, MirrorUv(input.Uv + (offset * i))) * weight;
        color += Source.Sample(LinearSampler, MirrorUv(input.Uv - (offset * i))) * weight;
    }

    return color;
}

// Signed distance to a rounded rectangle: negative inside, zero on the edge.
// Note: the parameter must not be named "point" - it is an HLSL reserved word.
float SdRoundRect(float2 position, float2 halfSize, float radius)
{
    float2 q = abs(position) - halfSize + radius;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
}

// Analytic normal: axis directions on straight edges, corner direction in the arcs.
// More stable than ddx/ddy on a distance field.
float2 RoundedRectNormal(float2 position, float2 halfSize, float radius)
{
    float2 q = abs(position) - halfSize + radius;
    if (q.x > 0.0 && q.y > 0.0)
    {
        return normalize((sign(position) * q) + 1e-6);
    }

    return q.x > q.y ? float2(sign(position.x), 0.0) : float2(0.0, sign(position.y));
}

// Saturation around luma: blur averages colors together and desaturates the
// backdrop, so we push chroma back out.
float3 ApplySaturation(float3 color, float amount)
{
    float luma = dot(color, float3(0.2126, 0.7152, 0.0722));
    return lerp(luma.xxx, color, amount);
}

float4 PSGlass(VSOutput input) : SV_Target
{
    float2 pixel = input.Uv * TargetSize;
    float2 local = pixel - CardOffset - (CardSize * 0.5);
    float2 halfSize = CardSize * 0.5;

    float distanceToEdge = SdRoundRect(local, halfSize, CornerRadius);

    // Only bend light near the edge: 1 at the border, falling to 0 inside the band.
    // The center stays flat so text behind the glass remains untouched.
    float edge = saturate(1.0 + (distanceToEdge / RefractBand));
    float bend = pow(edge, 1.6) * RefractStrength;

    float2 normal = RoundedRectNormal(local, halfSize, CornerRadius);
    float2 uv = input.Uv;

    // Per-channel offset gives a subtle chromatic dispersion, like real glass.
    float3 color;
    color.r = Source.Sample(LinearSampler, MirrorUv(uv + (normal * bend * (1.0 + Chroma) / TargetSize))).r;
    color.g = Source.Sample(LinearSampler, MirrorUv(uv + (normal * bend / TargetSize))).g;
    color.b = Source.Sample(LinearSampler, MirrorUv(uv + (normal * bend * (1.0 - Chroma) / TargetSize))).b;

    // In the band, blend back toward the sharper source: a bent edge that is also
    // blurred twice reads as a smudge, while a sharper bend reads as a lens.
    float3 sharp = Sharp.Sample(LinearSampler, MirrorUv(uv + (normal * bend / TargetSize))).rgb;
    color = lerp(color, sharp, saturate(edge) * 0.30);

    color = ApplySaturation(color, Saturation);

    // Frosting: real glass scatters light inside the sheet, so a pane over a dark
    // wallpaper is never as dark as the wallpaper itself. Without this term the
    // material degenerates into "a hole showing the desktop" and reads as black.
    color = (color * Frost.y) + Frost.x.xxx;

    // Over light: on a bright backdrop (a white document list, a light wallpaper) an
    // untinted pane turns into a flat white fog. Real glass restrains itself there,
    // so pull the panel down as the backdrop gets brighter.
    float backdropLuma = dot(color, float3(0.2126, 0.7152, 0.0722));
    color *= lerp(1.0, 0.86, smoothstep(0.5, 0.95, backdropLuma));

    // Rim: bright where the edge faces the light, darkened on the opposite side.
    // "Bright top edge + dark bottom edge" is what makes a pane read as a physical
    // sheet instead of a blurred hole.
    float rim = saturate(1.0 - abs(distanceToEdge) / max(1.0, EdgeGlowWidth));
    float facing = dot(normal, normalize(Light));
    color = lerp(color, float3(1.0, 1.0, 1.0), rim * EdgeGlow * saturate(facing));
    color *= 1.0 - (rim * EdgeShade * saturate(-facing));

    return float4(color, 1.0);
}
