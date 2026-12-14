"""Small 3D math helpers (pure Python): Unity's left-handed conventions, column vectors, 4x4 matrices as 16-float
row-major lists (m[r*4+c])."""
import math

IDENT = [1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0]


def quat_to_m3(q):
    x, y, z, w = q
    n = x * x + y * y + z * z + w * w
    s = 2.0 / n if n > 0 else 0.0
    xx, yy, zz = x * x * s, y * y * s, z * z * s
    xy, xz, yz = x * y * s, x * z * s, y * z * s
    wx, wy, wz = w * x * s, w * y * s, w * z * s
    return [1 - (yy + zz), xy - wz, xz + wy,
            xy + wz, 1 - (xx + zz), yz - wx,
            xz - wy, yz + wx, 1 - (xx + yy)]


def trs(p, q, s):
    r = quat_to_m3(q)
    return [r[0] * s[0], r[1] * s[1], r[2] * s[2], p[0],
            r[3] * s[0], r[4] * s[1], r[5] * s[2], p[1],
            r[6] * s[0], r[7] * s[1], r[8] * s[2], p[2],
            0.0, 0.0, 0.0, 1.0]


def mul(a, b):
    out = [0.0] * 16
    for r in range(4):
        ar = a[r * 4:r * 4 + 4]
        for c in range(4):
            out[r * 4 + c] = ar[0] * b[c] + ar[1] * b[4 + c] + ar[2] * b[8 + c] + ar[3] * b[12 + c]
    return out


def point(m, v):
    x, y, z = v[0], v[1], v[2]
    return (m[0] * x + m[1] * y + m[2] * z + m[3], m[4] * x + m[5] * y + m[6] * z + m[7], m[8] * x + m[9] * y + m[10] * z + m[11])


def vector(m, v):
    x, y, z = v[0], v[1], v[2]
    return (m[0] * x + m[1] * y + m[2] * z, m[4] * x + m[5] * y + m[6] * z, m[8] * x + m[9] * y + m[10] * z)


def det3(m):
    return (m[0] * (m[5] * m[10] - m[6] * m[9]) - m[1] * (m[4] * m[10] - m[6] * m[8]) + m[2] * (m[4] * m[9] - m[5] * m[8]))


def inverse(m):
    """inverse of an affine 4x4"""
    a, b, c, d, e, f, g, h, i = m[0], m[1], m[2], m[4], m[5], m[6], m[8], m[9], m[10]
    det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g)
    if abs(det) < 1e-20:
        raise ValueError("singular matrix")
    inv = 1.0 / det
    r = [(e * i - f * h) * inv, (c * h - b * i) * inv, (b * f - c * e) * inv,
         (f * g - d * i) * inv, (a * i - c * g) * inv, (c * d - a * f) * inv,
         (d * h - e * g) * inv, (b * g - a * h) * inv, (a * e - b * d) * inv]
    t = (m[3], m[7], m[11])
    return [r[0], r[1], r[2], -(r[0] * t[0] + r[1] * t[1] + r[2] * t[2]),
            r[3], r[4], r[5], -(r[3] * t[0] + r[4] * t[1] + r[5] * t[2]),
            r[6], r[7], r[8], -(r[6] * t[0] + r[7] * t[1] + r[8] * t[2]),
            0.0, 0.0, 0.0, 1.0]


def normal_matrix(m):
    """inverse-transpose of the 3x3 part, as a 4x4 with no translation (for transforming normals)"""
    inv = inverse(m)
    return [inv[0], inv[4], inv[8], 0.0, inv[1], inv[5], inv[9], 0.0, inv[2], inv[6], inv[10], 0.0, 0, 0, 0, 1]


def normalize(v):
    l = math.sqrt(sum(c * c for c in v))
    return tuple(c / l for c in v) if l > 1e-20 else tuple(v)


def m3_to_quat(r):
    """rotation matrix (row-major 9) -> quaternion (x, y, z, w)"""
    m00, m01, m02, m10, m11, m12, m20, m21, m22 = r
    tr = m00 + m11 + m22
    if tr > 0:
        s = math.sqrt(tr + 1.0) * 2
        w, x, y, z = 0.25 * s, (m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s
    elif m00 > m11 and m00 > m22:
        s = math.sqrt(1.0 + m00 - m11 - m22) * 2
        w, x, y, z = (m21 - m12) / s, 0.25 * s, (m01 + m10) / s, (m02 + m20) / s
    elif m11 > m22:
        s = math.sqrt(1.0 + m11 - m00 - m22) * 2
        w, x, y, z = (m02 - m20) / s, (m01 + m10) / s, 0.25 * s, (m12 + m21) / s
    else:
        s = math.sqrt(1.0 + m22 - m00 - m11) * 2
        w, x, y, z = (m10 - m01) / s, (m02 + m20) / s, (m12 + m21) / s, 0.25 * s
    n = math.sqrt(x * x + y * y + z * z + w * w)
    return (x / n, y / n, z / n, w / n)


def decompose(m):
    """position, rotation (quaternion), scale of an affine matrix (scale sign folded into x when det < 0)"""
    p = (m[3], m[7], m[11])
    cols = [(m[0], m[4], m[8]), (m[1], m[5], m[9]), (m[2], m[6], m[10])]
    s = [math.sqrt(c[0] ** 2 + c[1] ** 2 + c[2] ** 2) for c in cols]
    if det3(m) < 0:
        s[0] = -s[0]
    r = []
    for row in range(3):
        for col in range(3):
            r.append(cols[col][row] / s[col] if s[col] != 0 else 0.0)
    return p, m3_to_quat(r), tuple(s)


def max_skew(m):
    """how far the 3x3 part is from rotation*scale (0 = no shear): largest |cos| between basis columns"""
    cols = [normalize((m[0], m[4], m[8])), normalize((m[1], m[5], m[9])), normalize((m[2], m[6], m[10]))]
    worst = 0.0
    for a in range(3):
        for b in range(a + 1, 3):
            worst = max(worst, abs(sum(cols[a][k] * cols[b][k] for k in range(3))))
    return worst


def quat_rotate(q, v):
    return vector(quat_to_m3_4(q), v)


def quat_to_m3_4(q):
    r = quat_to_m3(q)
    return [r[0], r[1], r[2], 0, r[3], r[4], r[5], 0, r[6], r[7], r[8], 0, 0, 0, 0, 1]


def yaw_degrees(fwd):
    """heading of a forward vector around +Y, degrees, 0 = +Z, 90 = +X"""
    return math.degrees(math.atan2(fwd[0], fwd[2]))
