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
float4 _F45NormalMode; // x: 0 normal; 1: 3.1's pixel normals everywhere; 2: mark the pixels that fall back to them; 3: world up everywhere (self-test pictures)
                       // y: 1 when the foliage's mesh normals are in _F45FoliageN (F45Resolve, 3.7)
static bool g_F45Fallback = false;   // set by F45Normal: this pixel's normal is 3.1's pixel normal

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
// rather than in pixels. 3.5: the spacing is chosen per screen axis from the surface's own pixel footprint along that
// axis: kx and ky pixels each span about 8 cm (2-24 pixels).
// 3.4 used one spacing from the footprint across the view for both axes; at a grazing angle a pixel's step down the
// screen covers many times more ground (13 cm at 6 m from a camera 0.36 m up), so the vertical samples landed a meter
// or more away, where the terrain's curvature can fail the plane test and send the pixel to the pixel normal (3.4's
// remaining bands were on mid-distance ground; the self-test's fallback picture shows where this still happens). The
// four samples must lie on their plane through the center within 12 mm plus 3 % of their distance from it (the ground's
// layers lie up to 4.5 mm apart); otherwise both spacings are halved, twice, and then 3.1's pixel normal is used
// (object edges, small or strongly curved objects). One exit, so the compiler sees the result set on every path.
// _F45NormalMode.x 1 forces 3.1's normal everywhere, 2 marks the fallback pixels, 3 uses world up everywhere (the
// self-test's pictures).
float3 F45Normal(int2 p, float3 rel, float z)
{
    float3 result = float3(0.0, 1.0, 0.0);
    bool found = false;
    if (_F45NormalMode.x > 2.5)
    {
        result = float3(0.0, 1.0, 0.0);   // the self-test's control picture: the flat ground's true normal
        found = true;
    }
    else if (_F45NormalMode.x <= 0.5 || _F45NormalMode.x > 1.5)
    {
        // across the view a pixel spans z x the ray's width (no foreshortening on the ground); down the screen the
        // shorter of the two one-pixel steps, so that a layer's depth jump on one side does not count
        float pix = z * length(_F45RayX.xyz) * 2.0 * _F45Screen.z;
        float zt;
        float3 ay0 = F45RelPos(p + int2(0, -1), zt), ay1 = F45RelPos(p + int2(0, 1), zt);
        float stepX = max(pix, 1e-6), stepY = max(pix, min(length(ay1 - rel), length(rel - ay0)));
        uint kx = (uint)clamp(0.08 / stepX, 2.0, 24.0);
        uint ky = (uint)clamp(0.08 / stepY, 2.0, 24.0);
        [loop] for (uint it = 0u; it < 3u && !found; it++)
        {
            int ix = (int)kx, iy = (int)ky;
            float zl, zr, zd, zu;
            float3 pl = F45RelPos(p + int2(-ix, 0), zl);
            float3 pr = F45RelPos(p + int2(ix, 0), zr);
            float3 pd = F45RelPos(p + int2(0, -iy), zd);
            float3 pu = F45RelPos(p + int2(0, iy), zu);
            float3 n = F45FacingNormal(pr - pl, pu - pd, rel);
            // 3.8.9: the samples must lie on the pixel's own surface. Next to an object in front (a steel plate before the
            // ground, a pot on a stump) one sample landed on that object, a meter nearer along almost the same view ray.
            // The allowance grew with that distance, the four samples passed as a plane standing edge-on to the eye, and
            // its normal faced away from the sun: the resolve left a ring as wide as the sample spacing around every
            // such object unshadowed. On one surface the two samples of an axis lie at similar distances from the
            // center (perspective alone stays well under 4 to 1); a jump to another object does not. The allowance now
            // grows with the nearer sample of each axis only.
            float dl = length(pl - rel), dr = length(pr - rel), dd = length(pd - rel), du = length(pu - rel);
            bool oneSurface = max(dl, dr) < 4.0 * min(dl, dr) && max(dd, du) < 4.0 * min(dd, du);
            float reach = max(min(dl, dr), min(dd, du));
            float tol = 0.012 + 0.03 * reach;
            if (oneSurface && abs(dot(pl - rel, n)) < tol && abs(dot(pr - rel, n)) < tol && abs(dot(pd - rel, n)) < tol && abs(dot(pu - rel, n)) < tol)
            {
                result = n;
                found = true;
            }
            kx = max(kx >> 1, 2u);
            ky = max(ky >> 1, 2u);
        }
    }
    if (!found) result = F45NormalPixel(p, rel, z);
    g_F45Fallback = !found;
    return result;
}

#endif
