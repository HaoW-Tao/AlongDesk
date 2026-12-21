// Only the cursor rectangle is rendered. No desktop pixels leave the GPU.
struct VertexOut { float4 position : SV_Position; float2 uv : TEXCOORD0; };
VertexOut Vertex(uint id : SV_VertexID) {
    VertexOut v;
    v.uv = float2((id << 1) & 2, id & 2);
    v.position = float4(v.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return v;
}

Texture2D<uint2> pointerShape : register(t0);
Texture2D<float4> background : register(t1);
float4 Pixel(VertexOut v) : SV_Target {
    uint width, height;
    pointerShape.GetDimensions(width, height);
    int3 texel = int3(v.uv * float2(width, height), 0);
    uint2 p = pointerShape.Load(texel);
    uint3 rgb = uint3(p.x >> 16, p.x >> 8, p.x) & 255;
    float3 bg = background.Load(texel).rgb;
    if (p.y != 0) return float4((uint3(round(bg * 255)) ^ rgb) / 255.0, 1);
    return float4(lerp(bg, rgb / 255.0, (p.x >> 24) / 255.0), 1);
}
