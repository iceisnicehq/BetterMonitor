// The only texture is the captured desktop. WPF draws the frosted interior
// underneath and all the foreground content above this pass.
sampler2D desktop : register(s0);
float4 canvas : register(c0);   // DIP size and its reciprocal
float4 core : register(c1);     // centre and inset half size
float4 optics : register(c2);   // radius, inverse rim width, displacement, transmission
float4 axis : register(c3);     // shade direction, offset and edge light
float openness : register(c4);
float rimGain : register(c5);

float4 main(float2 uv : TEXCOORD0) : COLOR0
{
    float2 p = uv * canvas.xy;
    float2 local = p - core.xy;
    float2 offset = local - clamp(local, -core.zw, core.zw);
    float r2 = dot(offset, offset) + 0.0001;
    float invR = rsqrt(r2);
    float2 normal = offset * invR;
    float depth = saturate((optics.x - r2 * invR) * optics.y);
    float bevel = 1.0 - depth;
    float b2 = bevel * bevel;

    // Fit to a convex fourth-power cross section. The slope is bounded so
    // lettering stretches towards the polished edge without folding over.
    float shift = optics.z * b2 * saturate(1.0 - 1.6 * depth * depth);
    float2 ray = uv - normal * (shift * openness) * canvas.zw;
    float3 detail = tex2D(desktop, ray).rgb;
    float sharp = b2 * (3.0 - 2.0 * bevel);

    // Keep black where the surface attaches. The shoulder catches more
    // light than the frosted interior, even halfway up the side walls.
    float t = saturate(dot(uv, axis.xy) + axis.z);
    float diffuse = optics.w * openness * t * t * sqrt(t);
    float light = axis.w * openness * saturate(2.6 * t - 0.22);
    float clear = lerp(diffuse, 1.0, light * rimGain);
    float alpha = 1.0 - diffuse * (1.0 - sharp);
    float3 result = detail * (sharp * clear);

    // A narrow reflection at grazing angles and a softer band beneath it.
    // The local background controls how much headroom the glint has.
    float facing = dot(normal, float2(-0.54, -0.84));
    float b4 = b2 * b2;
    float b8 = b4 * b4;
    float shine = 0.74 * b8 + 0.26 * b4;
    float contrast = 1.5 - dot(detail, float3(0.15, 0.50, 0.05));
    float specular = saturate(shine * light * (0.50 + 0.50 * facing * facing) * contrast);
    return float4(lerp(result, alpha.xxx, specular), alpha);
}
