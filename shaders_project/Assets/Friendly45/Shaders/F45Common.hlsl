// Friendly 45 Range: helpers shared by the mod's full-screen shaders (written for this mod; see notes\DESIGN.md 3.1).
//
// Everything works in the render target's pixel grid (SV_POSITION and LOAD), so no texture-coordinate flip is involved.
// World positions come from per-eye vectors the plugin computes from the eye's own view and projection matrices, so the
// shaders do not depend on which camera matrices URP has bound at that point of the frame:
//   ray(pixel) = _F45RayBase + ndc.x * _F45RayX + ndc.y * _F45RayY      (world space, scaled so the eye depth is 1)
//   position   = eye + ray * eyeDepth                                   (eyeDepth = distance along the view axis)
// ndc.y is multiplied by _F45ZParams.z: -1 when the target is stored top-down (a back buffer on Vulkan / D3D), else 1.
#ifndef F45_COMMON_INCLUDED
#define F45_COMMON_INCLUDED

TEXTURE2D_FLOAT(_F45Depth);

float4 _F45Eye;        // xyz: the eye's world position
float4 _F45RayBase;    // xyz: world ray through the image center region (see above)
float4 _F45RayX;       // xyz: world ray change per unit of ndc.x
float4 _F45RayY;       // xyz: world ray change per unit of ndc.y
float4 _F45Screen;     // x, y: depth texture size in pixels; z, w: 1 / size
float4 _F45ZParams;    // x, y: 1 / eyeDepth = x * raw + y; z: ndc.y sign; w: raw depth of the far plane (cleared value)

struct F45V
{
    float4 pos : SV_POSITION;
};

// one triangle that covers the whole target; z 0.5 is inside the clip range of every API
F45V F45FullscreenVert(uint id : SV_VertexID)
{
    F45V o;
    float2 p = float2((id << 1) & 2, id & 2);
    o.pos = float4(p * 2.0 - 1.0, 0.5, 1.0);
    return o;
}

float F45RawDepth(int2 p)
{
    p = clamp(p, int2(0, 0), int2(_F45Screen.xy) - 1);
    return LOAD_TEXTURE2D(_F45Depth, p).r;
}

bool F45IsFar(float raw)
{
    return abs(raw - _F45ZParams.w) < 1e-7;
}

float F45EyeDepth(float raw)
{
    return 1.0 / (_F45ZParams.x * raw + _F45ZParams.y);
}

// world-space ray (eye depth 1) through a point given in target pixels (pixel centers are at +0.5)
float3 F45ViewRay(float2 pix)
{
    float2 ndc = float2(pix.x * _F45Screen.z * 2.0 - 1.0, (pix.y * _F45Screen.w * 2.0 - 1.0) * _F45ZParams.z);
    return _F45RayBase.xyz + ndc.x * _F45RayX.xyz + ndc.y * _F45RayY.xyz;
}

// position relative to the eye of the depth-buffer surface at pixel p
float3 F45RelPos(int2 p, out float eyeDepth)
{
    eyeDepth = F45EyeDepth(F45RawDepth(p));
    return F45ViewRay(float2(p) + 0.5) * eyeDepth;
}

// the surface normal from the depth buffer, facing the eye. Per axis:
//   - where the surface is continuous over 2 pixels each way (small second differences), the central difference of the
//     samples 2 pixels away, which leaves out the center pixel: the ground's alpha-tested layers lie 1.5 mm apart and
//     their dithered edges make 1-pixel slivers whose one-pixel normals tilted far enough to face away from the sun
//     (round 2: bright 1-pixel squiggles inside shadows);
//   - otherwise (an edge between objects) the neighbor whose depth is closer to the center's, 1 pixel away.
float3 F45Normal(int2 p, float3 rel, float z)
{
    float zl, zr, zd, zu, zl2, zr2, zd2, zu2;
    float3 pl = F45RelPos(p + int2(-1, 0), zl);
    float3 pr = F45RelPos(p + int2(1, 0), zr);
    float3 pd = F45RelPos(p + int2(0, -1), zd);
    float3 pu = F45RelPos(p + int2(0, 1), zu);
    float3 pl2 = F45RelPos(p + int2(-2, 0), zl2);
    float3 pr2 = F45RelPos(p + int2(2, 0), zr2);
    float3 pd2 = F45RelPos(p + int2(0, -2), zd2);
    float3 pu2 = F45RelPos(p + int2(0, 2), zu2);
    float tol = 0.02 * z + 0.005;
    bool smoothX = abs(zl2 + zr2 - 2.0 * z) < tol && abs(zl + zr - 2.0 * z) < tol;
    bool smoothY = abs(zd2 + zu2 - 2.0 * z) < tol && abs(zd + zu - 2.0 * z) < tol;
    float3 dx = smoothX ? pr2 - pl2 : (abs(zr - z) < abs(zl - z) ? pr - rel : rel - pl);
    float3 dy = smoothY ? pu2 - pd2 : (abs(zu - z) < abs(zd - z) ? pu - rel : rel - pd);
    float3 n = cross(dy, dx);
    float len2 = dot(n, n);
    n = len2 > 1e-20 ? n * rsqrt(len2) : -normalize(rel);
    return dot(n, rel) > 0.0 ? -n : n;
}

#endif
