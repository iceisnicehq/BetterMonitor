// The desktop sample is the only texture. WPF draws a softened copy beneath
// this pass, then draws the labels, pet and controls above both layers.
sampler2D desktop : register(s0);
float4 canvas : register(c0);   // DIP size and its reciprocal
float4 core : register(c1);     // centre and half size of the inset rectangle
float4 optics : register(c2);   // radius, inverse rim width, displacement, transmission
float4 axis : register(c3);     // normalized direction and offset from the trigger edge
float openness : register(c4);

float4 main(float2 uv : TEXCOORD0) : COLOR0
{
    // Distance and outward normal along the current rounded contour. The
    // inset rectangle collapses to a line or a point for capsules and circles.
    float2 p = uv * canvas.xy;
    float2 local = p - core.xy;
    float2 offset = local - clamp(local, -core.zw, core.zw);
    float r2 = max(dot(offset, offset), 0.0001);
    float invR = rsqrt(r2);
    float2 normal = offset * invR;
    float depth = optics.x - r2 * invR;
    float bevel = saturate(1.0 - depth * optics.y);

    // Pull detail towards the rim. The quadratic makes the local scale
    // strongest at the edge and joins the undistorted centre smoothly.
    float shift = optics.z * bevel * bevel * openness;
    float2 ray = uv - normal * shift * canvas.zw;
    float3 detail = tex2D(desktop, ray).rgb;
    float sharp = bevel * bevel * (3.0 - 2.0 * bevel);

    // A black start and progressively clearer glass at the far end. The
    // user's transparency is the transmission at full extension.
    float t = saturate(dot(p, axis.xy) + axis.z);
    float transmission = optics.w * openness * t * t * sqrt(t);

    // Less scattering at a polished edge makes the refracted letters
    // easier to distinguish, especially on a dark desktop.
    transmission += transmission * (1.0 - transmission) * sharp * 0.84;

    // A directional reflection at the surface. The blurred image below
    // supplies the remaining light.
    float light = dot(normal, float2(-0.54, -0.84));
    float specular = saturate(1.0 - depth * 0.65);
    float glint = specular * (0.07 + 0.37 * light * light) * openness * t;
    float alpha = 1.0 - transmission * (1.0 - sharp);
    float3 result = detail * (sharp * transmission) + glint;
    return float4(min(alpha, result), alpha);
}
