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
float4 _F45NormalMode; // x above 0.5: 3.1's pixel normals everywhere (the self-test's comparison picture)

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

float3 F45FacingNormal(float3 dx, float3 dy, float3 rel)
{
    float3 n = cross(dy, dx);
    float len2 = dot(n, n);
    n = len2 > 1e-20 ? n * rsqrt(len2) : -normalize(rel);
    return dot(n, rel) > 0.0 ? -n : n;
}

// 3.1's normal, from samples 1-2 pixels apart. Per axis:
//   - where the surface is continuous over 2 pixels each way (small second differences), the central difference of the
//     samples 2 pixels away, which leaves out the center pixel: the ground's alpha-tested layers lie 1.5 mm apart and
//     their dithered edges make 1-pixel slivers whose one-pixel normals tilted far enough to face away from the sun
//     (round 2: bright 1-pixel squiggles inside shadows);
//   - otherwise (an edge between objects) the neighbor whose depth is closer to the center's, 1 pixel away.
// 3.4: kept for edges and small objects only (F45Normal below). Where pixels are small on the ground (close range,
// grazing view), samples 2 pixels apart still straddle the layers' edges; across a layer edge the depth jumps along
// the view ray (1.5-4.5 mm of height at a grazing angle is several centimeters of depth), which tips a normal built
// from millimeter-apart samples sideways by tens of degrees, away from the sun: bright bands along the far edges of
// the grass patches inside shadows (3.3's close grip pictures).
float3 F45NormalPixel(int2 p, float3 rel, float z)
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
    return F45FacingNormal(dx, dy, rel);
}

// 3.4: the surface normal from the depth buffer, facing the eye, from samples a fixed distance apart in the world
// rather than in pixels: k pixels each way, k chosen so that k pixels span 8 cm across the view at this depth (2-24
// pixels). The four samples must lie on the plane they define through the center within 12 mm plus 3 % of their
// distance from it (the ground's layers lie up to 4.5 mm apart; the 3 % allows for the terrain's curvature over a long
// baseline): then a layer edge tips the normal by at most about 3 degrees, however the ground is magnified. Where they
// do not (an object's edge, a small or strongly curved object), half the spacing is tried, twice, and then 3.1's
// pixel normal is used. _F45NormalMode.x above 0.5 forces 3.1's normal everywhere (the self-test's comparison picture).
float3 F45Normal(int2 p, float3 rel, float z)
{
    if (_F45NormalMode.x > 0.5) return F45NormalPixel(p, rel, z);
    float pix = z * length(_F45RayX.xyz) * 2.0 * _F45Screen.z;          // meters per pixel across the view at depth z
    int k = (int)clamp(0.08 / max(pix, 1e-7), 2.0, 24.0);
    [loop] for (int it = 0; it < 3; it++)
    {
        if (k < 3) break;
        float zl, zr, zd, zu;
        float3 pl = F45RelPos(p + int2(-k, 0), zl);
        float3 pr = F45RelPos(p + int2(k, 0), zr);
        float3 pd = F45RelPos(p + int2(0, -k), zd);
        float3 pu = F45RelPos(p + int2(0, k), zu);
        float3 n = F45FacingNormal(pr - pl, pu - pd, rel);
        float reach = max(max(length(pl - rel), length(pr - rel)), max(length(pd - rel), length(pu - rel)));
        float tol = 0.012 + 0.03 * reach;
        if (abs(dot(pl - rel, n)) < tol && abs(dot(pr - rel, n)) < tol && abs(dot(pd - rel, n)) < tol && abs(dot(pu - rel, n)) < tol)
            return n;
        k = k / 2;
    }
    return F45NormalPixel(p, rel, z);
}

#endif
