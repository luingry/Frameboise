// The three GPU passes of the engine. Compiled ahead of time so that starting a
// recording does not load the shader compiler; after editing, run shaders/build.cmd
// and commit the .cso files.

cbuffer Params : register(b0)
{
    int4 dest;        // x, y, width, height in the target; also the viewport
    int4 source;      // x, y, width, height in Source
    int2 size;        // rotate: size of the monitor as the user sees it
    int mode;         // rotate: DXGI_MODE_ROTATION; pointer: 0 blend, 1 masked
    int unused;
};

Texture2D<float4> Source : register(t0);
Texture2D<float4> Pointer : register(t1);

// One triangle that covers the viewport.
float4 vs_cover(uint id : SV_VertexID) : SV_Position
{
    return float4(id == 1 ? 3 : -1, id == 2 ? -3 : 1, 0, 1);
}

// Copies a region of a rotated monitor. Duplication delivers the panel's own
// orientation; the region is in the orientation the user sees.
float4 ps_rotate(float4 at : SV_Position) : SV_Target
{
    int2 p = int2(at.xy) - dest.xy + source.xy;
    int2 t = p;
    if (mode == 2) t = int2(p.y, size.x - 1 - p.x);
    else if (mode == 3) t = size - 1 - p;
    else if (mode == 4) t = int2(size.y - 1 - p.y, p.x);
    return float4(Source.Load(int3(t, 0)).rgb, 1);
}

// Area average: every source pixel counts by how much of it lies under the target
// pixel. Text stays even at any ratio, which bilinear does not guarantee below 1/2.
float4 ps_scale(float4 at : SV_Position) : SV_Target
{
    float2 step = float2(source.zw) / float2(dest.zw);
    float2 lo = source.xy + (floor(at.xy) - dest.xy) * step;
    float2 hi = lo + step;
    int2 first = int2(floor(lo + 1e-3));
    int2 last = min(int2(ceil(hi - 1e-3)) - 1, first + 15);
    last = max(last, first);
    float3 sum = 0;
    float total = 0;
    [loop] for (int y = first.y; y <= last.y; y++)
    {
        float wy = min(hi.y, y + 1.0) - max(lo.y, float(y));
        [loop] for (int x = first.x; x <= last.x; x++)
        {
            float w = wy * (min(hi.x, x + 1.0) - max(lo.x, float(x)));
            sum += w * Source.Load(int3(x, y, 0)).rgb;
            total += w;
        }
    }
    return float4(sum / max(total, 1e-6), 1);
}

// Draws the pointer over the screen content, which is read from Source.
float4 ps_pointer(float4 at : SV_Position) : SV_Target
{
    int2 p = int2(at.xy);
    float3 under = Source.Load(int3(p, 0)).rgb;
    float4 shape = Pointer.Load(int3(p - dest.xy, 0));
    if (mode == 0)
        return float4(lerp(under, shape.rgb, shape.a), 1);
    if (shape.a < 0.5)
        return float4(shape.rgb, 1);
    // Masked and monochrome pointers invert what is under them.
    uint3 mixed = uint3(under * 255 + 0.5) ^ uint3(shape.rgb * 255 + 0.5);
    return float4(mixed / 255.0, 1);
}
