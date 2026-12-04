cbuffer Placement : register(b0)
{
    int2 canvas, imageSize;
    float2 center, inverseScale;
    float cosine, sine;
    uint tile, masked;
    int4 bounds;
    uint groupCount;
    uint3 unused;
};
Texture2D<uint4> image : register(t0);
Texture2D<uint4> background : register(t1);
Texture2D<uint> mask : register(t2);
RWTexture2D<float4> outputPixels : register(u0);

[numthreads(8,8,1)]
void Place(uint3 id : SV_DispatchThreadID)
{
    int2 pixel = int2(id.xy);
    if (any(pixel >= canvas)) return;
    float4 below = background.Load(int3(pixel,0));
    if (any(pixel < bounds.xy) || any(pixel >= bounds.zw) || (masked && !mask.Load(int3(pixel,0)))) {
        outputPixels[pixel] = below / 255.0;
        return;
    }
    precise float2 d = pixel + 0.5 - center;
    precise float2 q = float2(d.x*cosine + d.y*sine, -d.x*sine + d.y*cosine) * inverseScale + imageSize*0.5 - 0.5;
    int2 origin = int2(floor(q));
    precise float2 f = q - floor(q);
    precise float4 sum = 0;
    [unroll] for (int k=0;k<4;k++) {
        int2 delta = int2(k & 1,k >> 1);
        int2 p = origin + delta;
        if (tile) p = (p % imageSize + imageSize) % imageSize;
        else if (any(p < 0) || any(p >= imageSize)) continue;
        float4 color = image.Load(int3(p,0));
        precise float a = color.a * ((delta.x ? f.x : 1-f.x) * (delta.y ? f.y : 1-f.y));
        sum += float4(color.rgb,1) * a;
    }
    float alpha = round(sum.a);
    if (alpha > 0) {
        precise float kept = below.a * (1-alpha/255.0);
        precise float total = alpha + kept;
        below = floor(float4((round(sum.rgb/sum.a)*alpha + below.rgb*kept)/total,total)+0.5);
    }
    outputPixels[pixel] = below / 255.0;
}

Texture2D<float4> flat : register(t3);
Buffer<uint> groups : register(t4); // destination, first source, count
Buffer<uint> donors : register(t5);
[numthreads(64,1,1)]
void Pad(uint3 id : SV_DispatchThreadID)
{
    uint i=id.x + id.y*65535u*64u;
    if (i>=groupCount) return;
    uint dest=groups[i*3], start=groups[i*3+1], count=groups[i*3+2];
    uint2 at=uint2(dest%canvas.x,dest/canvas.x);
    float4 best=flat.Load(int3(at,0));
    for(uint k=0;k<count;k++) {
        uint src=donors[start+k];
        float4 c=flat.Load(int3(src%canvas.x,src/canvas.x,0));
        if(c.a>best.a) best=c;
    }
    outputPixels[at]=best;
}
