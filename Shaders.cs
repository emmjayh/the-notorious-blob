namespace LavaLamp;

internal static class Shaders
{
    public const string Vertex = @"#version 330
void main() {
    // Fullscreen triangle generated from the vertex id (no vertex buffers needed).
    vec2 p = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
    gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
}
";

    /// <summary>
    /// 2.5D metaball renderer. The scalar field of all blobs is evaluated once per pixel (plus two offset samples
    /// for the gradient). The field is turned into a dome-shaped height map whose normals drive physically-inspired
    /// shading (wax subsurface glow, glass refraction, chrome reflections, ...). This looks convincingly 3D at a
    /// fraction of the cost of ray marching.
    /// </summary>
    public const string Fragment = @"#version 330
#define MAXB 64
#define MAXC 24
out vec4 fragColor;

uniform vec2  uRes;        // render target size (pixels)
uniform vec2  uWorld;      // world size (shorter side = 1)
uniform float uTime;
uniform int   uCount;
uniform vec4  uBlobA[MAXB]; // xy pos, z radius, w temperature
uniform vec4  uBlobB[MAXB]; // xy velocity, z angle, w seed
uniform int   uCutCount;
uniform vec4  uCut[MAXC];   // xy pos, z radius, w strength
uniform vec3  uHot;
uniform vec3  uCool;
uniform vec3  uGlow;
uniform vec3  uBgTop;
uniform vec3  uBgBottom;
uniform int   uShape;
uniform int   uMaterial;
uniform float uInvSpread2;  // 1 / spread^2
uniform float uReach;       // culling radius multiplier
uniform float uThreshold;
uniform float uHeightK;     // converts field to dome height
uniform float uGlowAmt;
uniform float uGloss;
uniform float uOuterGlass;
uniform float uBackgroundOpacity;
uniform int uDesktopPass;
uniform sampler2D uImages;
uniform usampler2D uTiles;
uniform bool uUseTiles;
uniform int uImageCount;
uniform float uImageAmount;
uniform float uRadius;      // typical blob radius
uniform vec2  uUp;          // world up

float hash12(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}
float vnoise(vec2 p) {
    vec2 i = floor(p), f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    float a = hash12(i), b = hash12(i + vec2(1, 0)), c = hash12(i + vec2(0, 1)), d = hash12(i + vec2(1, 1));
    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}
float fbm(vec2 p) {
    float s = 0.0, a = 0.5;
    for (int i = 0; i < 4; i++) { s += a * vnoise(p); p = p * 2.03 + vec2(1.7, 9.2); a *= 0.5; }
    return s;
}

// Squared normalised distance from a blob centre; 1.0 is the surface of an isolated blob.
float shapeQ(vec2 d, vec4 A, vec4 B) {
    float r = A.z;
    if (uShape == 0) {
        float strain2 = dot(B.xy, B.xy);
        if (strain2 < .000004) return dot(d, d) / (r * r);
        float invLen = inversesqrt(strain2);
        float p = dot(d, B.xy) * invLen;
        float stretch2 = 1.0 + strain2 * invLen;
        stretch2 *= stretch2;
        return max(0.0, (p*p / stretch2 + max(0.0, dot(d,d)-p*p) * stretch2) / (r*r));
    }
    if (uShape == 2 || uShape == 3) {
        vec2 vel = B.xy;
        vec2 dir = normalize(vel + uUp * 0.02);
        vec2 per = vec2(-dir.y, dir.x);
        float sp = length(vel);
        float st = 1.0 + clamp(sp * 5.0, 0.0, 1.4);
        float a = dot(d, dir) / r, b = dot(d, per) / r;
        if (uShape == 2) { a /= st; b *= sqrt(st); }
        else {
            if (a < 0.0) { a /= st * 1.3; b *= 1.0 + 0.9 * min(-a, 1.5); }   // tapering tail
            else a /= mix(1.0, st, 0.3);
            b *= sqrt(st) * 0.92;
        }
        return a * a + b * b;
    }
    float c = cos(B.z), s = sin(B.z);
    vec2 v = vec2(c * d.x + s * d.y, -s * d.x + c * d.y) / r;
    if (uShape == 1) { v *= 1.086; vec2 v2 = v * v; return sqrt(v2.x * v2.x + v2.y * v2.y); }
    float ang = atan(v.y, v.x);
    float m = 1.0 + 0.30 * cos(5.0 * ang);
    return dot(v, v) / (m * m);
}

float g_temp;
float g_w1, g_w2;
int   g_i1, g_i2;

// Field at p, p+(e,0), p+(0,e) in a single pass over the blobs.
vec3 evalField(vec2 p, float e) {
    vec3 F = vec3(0.0);
    float ws = 0.0, ts = 0.0;
    g_w1 = 0.0; g_w2 = 0.0; g_i1 = -1; g_i2 = -1;
    int row = 0;
    int count = uCount;
    if (uUseTiles) {
        ivec2 tile = clamp(ivec2(p * vec2(16.0,12.0) / uWorld),ivec2(0),ivec2(15,11));
        row = tile.y*16+tile.x;
        count = int(texelFetch(uTiles,ivec2(0,row),0).r);
    }
    uvec4 packIdx = uvec4(0);
    for (int slot = 0; slot < MAXB; slot++) {
        if (slot >= count) break;
        int i = slot;
        if(uUseTiles) {
            if((slot & 3)==0) packIdx=texelFetch(uTiles,ivec2(1+slot/4,row),0);
            i = int(packIdx[slot & 3]);
        }
        vec4 A = uBlobA[i];
        vec2 d = p - A.xy;
        float reach = A.z * uReach;
        if (dot(d, d) > reach * reach) continue;
        vec4 B = uBlobB[i];
        vec3 q = vec3(shapeQ(d, A, B), shapeQ(d + vec2(e, 0.0), A, B), shapeQ(d + vec2(0.0, e), A, B)) * uInvSpread2;
        vec3 k = max(vec3(1.0) - q, 0.0);
        k = k * k * k;
        F += k;
        ws += k.x; ts += k.x * A.w;
        if (k.x > g_w1) { g_w2 = g_w1; g_i2 = g_i1; g_w1 = k.x; g_i1 = i; }
        else if (k.x > g_w2) { g_w2 = k.x; g_i2 = i; }
    }
    g_temp = ws > 1e-6 ? ts / ws : 0.0;
    for (int j = 0; j < MAXC; j++) {
        if (j >= uCutCount) break;
        vec4 C = uCut[j];
        vec2 d = p - C.xy;
        float rr = C.z * C.z;
        if (dot(d, d) > rr * 1.2) continue;
        vec2 dx = d + vec2(e, 0.0), dy = d + vec2(0.0, e);
        vec3 q = vec3(dot(d, d), dot(dx, dx), dot(dy, dy)) / rr;
        vec3 k = max(vec3(1.0) - q, 0.0);
        F -= k * k * C.w;
    }
    return F;
}

vec2 rightVec() { return vec2(uUp.y, -uUp.x); }

float height01(vec2 p) {
    float ext = abs(uUp.x) * uWorld.x + abs(uUp.y) * uWorld.y;
    return dot(p - 0.5 * uWorld, uUp) / ext + 0.5;
}

vec3 background(vec2 p) {
    float h = height01(p);
    vec3 c = mix(uBgBottom, uBgTop, smoothstep(0.0, 1.0, h));
    c += uGlow * uGlowAmt * (0.16 * exp(-h * 5.0) + 0.03 * exp(-h * 1.5));   // heat lamp at the bottom
    return c;
}

// Fake studio environment for reflections, oriented to gravity.
vec3 envMap(vec3 R) {
    vec2 rt = rightVec();
    float y = dot(R.xy, uUp), x = dot(R.xy, rt);
    vec3 sky = mix(uBgBottom * 0.5, mix(uBgTop, vec3(0.9), 0.45), smoothstep(-0.7, 0.9, y));
    float box1 = smoothstep(0.12, 0.02, abs(y - 0.55)) * smoothstep(0.75, 0.45, abs(x + 0.15));
    float box2 = smoothstep(0.22, 0.05, abs(x - 0.72)) * smoothstep(0.55, 0.2, abs(y - 0.05));
    float horizon = smoothstep(0.06, 0.0, abs(y + 0.05)) * 0.35;
    vec3 c = sky + vec3(1.0) * box1 * 2.0 + vec3(0.9, 0.95, 1.0) * box2 * 0.9 + vec3(horizon);
    c += uGlow * smoothstep(-0.25, -0.95, y) * 1.3;   // warm bulb from below
    return c;
}

float marbleAt(vec2 p, int i) {
    vec4 A = uBlobA[i], B = uBlobB[i];
    vec2 d = (p - A.xy) / A.z;
    float c = cos(B.z * 0.5), s = sin(B.z * 0.5);
    d = vec2(c * d.x + s * d.y, -s * d.x + c * d.y);
    float n = fbm(d * 1.4 + B.w * 17.0 + vec2(0.0, uTime * 0.04));
    return 0.5 + 0.5 * sin(d.x * 2.2 + d.y * 0.8 + n * 7.0 + B.w * 6.2831);
}

vec3 shade(vec2 p, vec3 n, float H, vec3 base, vec3 bgCol) {
    vec2 rt = rightVec();
    vec3 V = vec3(0.0, 0.0, 1.0);
    vec3 L = normalize(vec3(-0.45 * rt + 0.7 * uUp, 0.75));      // key light, top-left-front
    vec3 Lb = normalize(vec3(-uUp * 0.9, 0.4));                  // heat lamp below
    vec3 Hv = normalize(L + V);
    float ndl = max(dot(n, L), 0.0);
    float ndb = max(dot(n, Lb), 0.0);
    float ndv = clamp(n.z, 0.0, 1.0);
    float fres = pow(1.0 - ndv, 3.0);
    float thick = clamp(H / (uRadius * 1.25), 0.0, 1.0);
    float hgt = height01(p);
    float bulb = mix(1.3, 0.6, clamp(hgt, 0.0, 1.0));
    float shin = mix(12.0, 220.0, uGloss);
    float spec = pow(max(dot(n, Hv), 0.0), shin) * (0.15 + 1.6 * uGloss);
    vec3 R = reflect(-V, n);
    vec3 col;

    if (uMaterial == 0) {                 // glossy wax: wrap lighting + subsurface glow
        float wrap = clamp((dot(n, L) + 0.45) / 1.45, 0.0, 1.0);
        vec3 sss = base * pow(1.0 - thick, 1.5) * 1.2 * bulb;
        col = base * (0.16 + 0.72 * wrap) * bulb + sss + base * ndb * 0.45 * bulb;
        col += vec3(1.0) * spec * 0.8 + envMap(R) * fres * 0.22 * uGloss + uGlow * fres * 0.25;
    } else if (uMaterial == 1) {          // matte clay
        float wrap = clamp((dot(n, L) + 0.2) / 1.2, 0.0, 1.0);
        float ao = mix(0.55, 1.0, ndv);
        col = base * (0.2 + 0.85 * wrap) * ao * mix(1.1, 0.85, hgt) + base * ndb * 0.2;
        col += vec3(1.0) * spec * 0.12;
    } else if (uMaterial == 2) {          // glass: refraction, absorption, reflection
        vec2 off = n.xy * (0.05 + 0.12 * thick);
        vec3 refr = background(p - off);
        vec3 absorb = exp(-(vec3(1.0) - base) * (0.6 + 2.6 * thick));
        col = refr * absorb * 1.25 + base * 0.06;
        col += base * pow(1.0 - thick, 2.0) * 0.35 * bulb;       // light caught in the rim
        col += envMap(R) * mix(0.04, 0.9, fres) + vec3(1.0) * spec * 1.4;
    } else if (uMaterial == 3) {          // polished metal
        vec3 env = envMap(R);
        vec3 f0 = mix(vec3(0.6), base, 0.75);
        vec3 F = f0 + (vec3(1.0) - f0) * fres;
        col = env * F * 0.95 + base * ndl * 0.06 + vec3(1.0) * spec * 1.3;
    } else if (uMaterial == 4) {          // pearl / iridescent
        float film = thick * 2.0 + ndv * 1.6 + dot(p, vec2(0.3, 0.7));
        vec3 irid = 0.5 + 0.5 * cos(6.2831 * (vec3(0.0, 0.33, 0.67) + film));
        float wrap = clamp((dot(n, L) + 0.35) / 1.35, 0.0, 1.0);
        vec3 tint = mix(base, irid * mix(vec3(1.0), base, 0.35), 0.45 + 0.4 * fres);
        col = tint * (0.25 + 0.75 * wrap) * bulb * 0.95 + envMap(R) * fres * 0.45 + vec3(1.0) * spec * 0.9;
    } else if (uMaterial == 5) {          // marbled wax (handled with base color), shaded like wax
        float wrap = clamp((dot(n, L) + 0.45) / 1.45, 0.0, 1.0);
        vec3 sss = base * pow(1.0 - thick, 1.5) * 0.9 * bulb;
        col = base * (0.18 + 0.75 * wrap) * bulb + sss + base * ndb * 0.3;
        col += vec3(1.0) * spec * 0.7 + envMap(R) * fres * 0.18 * uGloss;
    } else {                              // neon: emissive core, hot rim
        float core = pow(ndv, 1.5);
        col = base * (0.55 + 1.1 * core) + mix(base, uGlow, 0.6) * fres * 1.8 + vec3(1.0) * spec * 0.5;
    }
    return col;
}

// Reflection of soft room lights in the front of a curved glass vessel.
 // This is in screen coordinates, so it never moves along with the wax or cursor.
float glassBand(float x, float center, float width) {
    float d = abs(x - center) / width;
    return 1.0 - smoothstep(0.0, 1.0, d);
}

vec3 outerGlass(vec3 transmitted, vec2 uv) {
    float x = uv.x, y = uv.y;
    float fromMiddle = 2.0 * x - 1.0;
    float curve = (y - 0.49) * (y - 0.49);
    float taper = smoothstep(0.035, 0.29, y) * (1.0 - smoothstep(0.75, 0.99, y));

    // Broad softbox reflection plus a narrow, slightly shifted second internal bounce.
    float left = 0.112 + 0.089 * curve + 0.008 * (y - 0.5);
    float right = 0.925 - 0.071 * curve;
    float window = glassBand(x, left, 0.055) * (0.28 + 0.72 * y);
    float windowCore = glassBand(x, left - 0.010, 0.012);
    float ghost = glassBand(x, left + 0.032, 0.014);
    float fill = glassBand(x, right, 0.035);
    float farEdge = smoothstep(0.78, 0.997, abs(fromMiddle));

    // Grazing reflection is stronger at the rim. Keep the middle of the workspace clear.
    vec3 reflection = vec3(0.60, 0.73, 0.94) *
        (window * 0.060 + windowCore * 0.075 + ghost * 0.032 + fill * 0.027) * taper;
    float warm = glassBand(x, 0.935 - 0.061 * curve, 0.016)
        * smoothstep(0.02, 0.12, y) * (1.0 - smoothstep(0.15, 0.42, y));
    reflection += mix(vec3(0.83, 0.49, 0.26), uGlow, 0.32) * warm * 0.052;
    reflection += vec3(0.23, 0.31, 0.42) * farEdge * taper * 0.058;
    float reflectionMask = (window * 0.075 + windowCore * 0.13 + fill * 0.09 + ghost * 0.05) * taper;
    return transmitted * (1.0 - uOuterGlass * (reflectionMask + farEdge * 0.075))
         + reflection * uOuterGlass;
}

// The visible image follows the blob, rolls with it, and softly stretches
// into its curvature. Tile padding prevents bleeding into the adjacent image.
vec4 blobImageAt(int i, vec2 p) {
    vec4 a = uBlobA[i], b = uBlobB[i];
    vec2 d = (p - a.xy) / max(a.z, 0.0002);
    float angle = b.z * .52;
    float c = cos(angle), s = sin(angle);
    d = mat2(c, -s, s, c) * d;
    vec2 uv = vec2(.5) + vec2(d.x, -d.y) * (.50 + .051 * dot(d,d));
    if (any(lessThan(uv,vec2(0.0))) || any(greaterThan(uv,vec2(1.0)))) return vec4(0.0);
    float iTex = min(float(uImageCount - 1), floor(b.w * float(uImageCount)));
    vec2 cell = vec2(mod(iTex, 2.0), floor(iTex * .5));
    vec4 sRgb = texture(uImages, (cell + mix(vec2(.002),vec2(.998),uv)) * .5);
    return vec4(pow(max(sRgb.rgb,vec3(0.0)),vec3(2.2)) * sRgb.a,sRgb.a);
}

vec3 softClip(vec3 c) {
    vec3 hi = 0.8 + 0.2 * (1.0 - exp(-(c - 0.8) / 0.2));
    return mix(c, hi, step(0.8, c));
}

void main() {
    vec2 uv = gl_FragCoord.xy / uRes;
    if(uDesktopPass==3)uv.y=1.0-uv.y; // DXGI upload is top-down
    vec2 p = uv * uWorld;
    if (uDesktopPass == 2) {
        vec2 q=(uv-.5)*uWorld/max(uWorld.x,uWorld.y);
        vec3 tint=background(p)*mix(1.0,.72,smoothstep(.25,.85,length(q)));
        if(uOuterGlass>.001)tint=outerGlass(tint,uv);
        fragColor=vec4(pow(softClip(max(tint,0.0)),vec3(1.0/2.2)),1.0);
        return;
    }
    float px = uWorld.y / uRes.y;           // world size of one pixel
    float e = px;

    vec3 F = evalField(p, e);
    float s = F.x - uThreshold;
    vec2 g = (F.yz - F.x) / e;
    float glen = length(g);

    vec3 bg = background(p);
    float tempMix = smoothstep(0.15, 0.85, g_temp);
    vec3 base = mix(uCool, uHot, tempMix);
    if (uMaterial == 5 && g_i1 >= 0) {
        float m = marbleAt(p, g_i1);
        if (g_i2 >= 0) m = mix(m, marbleAt(p, g_i2), g_w2 / (g_w1 + g_w2));
        base = mix(uCool, uHot, smoothstep(0.25, 0.75, m) * 0.85 + tempMix * 0.15);
        base = mix(base, vec3(1.0), smoothstep(0.92, 1.0, m) * 0.35);
    }

    // soft luminous halo around the wax
    float halo = clamp(F.x / uThreshold, 0.0, 1.0);
    float haloAmt = uGlowAmt * (uMaterial == 6 ? 1.0 : 0.5);
    vec3 glowColor = mix(uGlow, base, 0.4);
    float glowPower = pow(halo, 2.6) * haloAmt;
    bool transparent = uBackgroundOpacity < 0.999;
    // GL outputs premultiplied BGRA for Windows. Background, wax halo,
    // wax body and glass are separate opacity layers.
    float coverage = transparent ? uBackgroundOpacity : 1.0;
    vec3 col = bg * coverage + glowColor * glowPower;
    if (transparent)
        coverage = mix(coverage, 1.0, clamp(glowPower * .66, 0.0, .74));

    float alpha = clamp(s / (glen * px + 1e-6) + 0.5, 0.0, 1.0);
    if (alpha > 0.0) {
        float sc = max(s, 0.0);
        float H = uHeightK * sqrt(sc);
        vec2 gH = uHeightK * g / (2.0 * sqrt(max(sc, 2e-4)));
        vec3 n = normalize(vec3(-gH, 1.0));
        vec3 wax = shade(p, n, H, base, bg);
        if (uImageCount > 0 && uImageAmount > .001 && g_i1 >= 0)
        {
            vec4 img = blobImageAt(g_i1,p);
            if (g_i2 >= 0 && g_w2 > .14 * g_w1)
            {
                float w2 = .5 * smoothstep(.14, 1.0, g_w2 / max(g_w1, .0001));
                img = mix(img,blobImageAt(g_i2,p),w2);
            }
            // Preserve highlights, curvature and glow rather than pasting a flat decal.
            float wrap = .48 + .51 * clamp(dot(n, normalize(vec3(-.36,.53,.81))),0.0,1.0);
            float lum = dot(wax,vec3(.2126,.7152,.0722));
            vec3 litImage = img.rgb * wrap + img.a * vec3(.19) * smoothstep(.42,1.1,lum);
            wax = wax * (1.0 - img.a * uImageAmount) + litImage * uImageAmount;
        }
        col = mix(col, wax, alpha);
        if (transparent) coverage = mix(coverage, 1.0, alpha);
    }

    // vignette
    vec2 vc = (uv - 0.5) * vec2(uWorld.x / max(uWorld.x, uWorld.y), uWorld.y / max(uWorld.x, uWorld.y));
    col *= mix(1.0, 0.72, smoothstep(0.25, 0.85, length(vc)));

    if (uOuterGlass > 0.001) {
        vec3 withGlass = outerGlass(col, uv);
        if (transparent) {
            vec3 reflected = max(vec3(0), withGlass - col);
            float glint = max(reflected.r,max(reflected.g,reflected.b));
            coverage = mix(coverage, 1.0, clamp(glint * 1.85,0.0,.30));
        }
        col = withGlass;
    }
    if (transparent) col /= max(coverage,0.0001);
    col = softClip(max(col,0.0));
    col = pow(col,vec3(1.0/2.2));
    col += (hash12(gl_FragCoord.xy + fract(uTime)*61.0)-.5)/255.0;
    if(uDesktopPass==1) {
        // Compatibility mode: never screen-door a soft glow into a dot
        // pattern. Keep warm highlights just inside the solid wax edge;
        // outer glass is part of the continuously faded tint layer.
        vec3 key=vec3(3,251,7)/255.0;
        vec3 solid=clamp(col,0.0,1.0);
        solid=mix(solid,clamp(mix(uGlow,base,.50),0.0,1.0),.13*(1.0-smoothstep(.58,1.0,alpha))*uGlowAmt);
        if(all(lessThanEqual(abs(solid-key),vec3(.5/255.0))))solid.b=11.0/255.0;
        fragColor=vec4(alpha>.50?solid:key,1.0);
    } else {
        fragColor=transparent?vec4(clamp(col,0.0,1.0)*coverage,coverage):vec4(col,1.0);
    }
}
";
}
