#version 300 es
// H.I.B landscapes, first of two: the land and the sky (docs/SPACE.md §33). It is drawn into a picture of its own, at most
// 30 times a second and smaller than the window; landscapes-desk.frag lays the desk over it, as often as the desk moves.
// The phone and Windows run this text as it is; the Mac's Metal version is written from it. Everything it is given comes
// from landscapes.json and the pure functions of §33: nothing in here knows what time it is.
precision highp float; precision highp int;
in vec2 s; out vec4 color;
uniform int scene;          // 0 blue, 1 meadow, 2 peaks, 3 shore, 4 dunes, 5 aurora
uniform float wide;         // the picture's width over its height
uniform float horizon;      // where sky and land meet, 0 (bottom) … 1 (top) of the picture (§33.3)
uniform float edge;         // the far edge of the desk, the same way
uniform highp sampler2D grain;    // 256 × 256 dice of §33.4, nearest, repeating
uniform float dot_;         // one point of this picture, as a part of its height
uniform float time;         // seconds of motion (stands still when it rests)
uniform float air;          // how far the wind has gone (§33.4)
uniform float wind;         // 0 … 1
uniform vec4 sun;           // x, y from the middle of the horizon in the land's own measures (§33.4), how much of it is there, 1 = moon; the aurora has none
uniform float stars;        // 0 … 1
uniform vec3 tone[6];       // top, mid, low (sky), far, near (land), light

// Set once per point: what a tall, narrow picture shows is drawn smaller, so it has a sky too; how far down the land goes
// before the desk begins; one point in those measures.
float zoom, deep, px;

float soft(float r) { float k = clamp(1.0 - r, 0.0, 1.0); return k * k * (3.0 - 2.0 * k); }

// ---- the shared noise (§33.4). The dice are thrown once, on the processor, so they are the same everywhere; each point of
// `grain` holds its own and its three neighbours', which makes a noise one look instead of four.
vec4 dice(ivec2 p) { return texelFetch(grain, p & 255, 0); }
float hash(ivec2 p) { return dice(p).x; }
float noise(vec2 p) {
    vec2 i = floor(p), f = p - i; f = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    vec4 d = dice(ivec2(i)); return mix(mix(d.x, d.y, f.x), mix(d.z, d.w, f.x), f.y);
}
float fbm(vec2 p, int octaves) {
    float v = 0.0, a = 0.5, all = 0.0;
    for (int k = 0; k < octaves; k++) { v += a * noise(p); all += a; a *= 0.5; p = mat2(1.6, 1.2, -1.2, 1.6) * p + 17.3; }
    return v / all;
}
// How hard the wind pushes at a place: long soft waves that travel to the right.
float gust(float x, float depth) { return wind * (0.30 + 0.70 * fbm(vec2(x * 1.1 - air * 0.55, depth * 2.3 + time * 0.035), 2)); }

// ---- what every sky has
vec3 sky(vec2 p) {
    vec3 c = mix(tone[2], tone[1], smoothstep(0.0, 0.24, p.y)); c = mix(c, tone[0], smoothstep(0.16, 0.62, p.y));
    vec2 o = p - sun.xy; float d = length(o * vec2(1.0, 1.15));
    if (sun.w > 0.5) {   // the moon, with its darker seas
        c += tone[5] * sun.z * (0.07 * exp(-d * 4.0) + 0.16 * exp(-d * 15.0));
        return mix(c, mix(tone[5], vec3(1.0), 0.35) * (0.80 + 0.26 * fbm(o * 70.0 + 3.0, 3)), sun.z * smoothstep(0.0170, 0.0145, d));
    }
    return c + tone[5] * sun.z * (0.20 * exp(-d * 3.0) + 0.24 * exp(-d * 10.0) + 0.50 * exp(-d * d * 900.0));   // the sun is all light, no disc
}
vec3 starry(vec3 c, vec2 p, float n) {
    if (stars <= 0.0 || p.y < 0.0) return c;
    float all = 0.0;
    for (int k = 0; k < 2; k++) {
        float size = k == 0 ? 0.021 : 0.046; vec2 g = p / size; ivec2 at = ivec2(floor(g)) + k * 311;
        float r = hash(at); if (r > (k == 0 ? 0.34 : 0.16) * n) continue;
        vec2 o = fract(g) - 0.2 - 0.6 * vec2(hash(at + 71), hash(at + 137)); float big = 0.35 + 0.65 * hash(at + 29);
        float blink = 0.78 + 0.22 * sin(time * (0.5 + 1.3 * hash(at + 53)) + 40.0 * r);
        all += big * big * blink * smoothstep(0.085, 0.0, length(o) * (k == 0 ? 1.0 : 1.35));
    }
    return c + mix(vec3(0.72, 0.82, 1.0), vec3(1.0, 0.92, 0.82), hash(ivec2(floor(p / 0.046)))) * all * stars * smoothstep(0.0, 0.16, p.y);
}
vec3 clouds(vec3 c, vec2 p, float much, float high) {
    if (p.y < 0.0) return c;
    // Flatter near the horizon, as real ones are.
    vec2 g = vec2(p.x * 1.15 - air * 0.030, 0.0) / (0.32 + p.y) + vec2(0.0, 0.85 / (0.16 + p.y));
    float d = fbm(g + vec2(0.0, time * 0.004), 5), body = smoothstep(1.0 - much, 1.32 - much, d);
    float lit = clamp(0.5 + 2.2 * (d - fbm(g + vec2(0.11 * clamp((sun.x - p.x) * 2.5, -1.0, 1.0), 0.10), 4)), 0.0, 1.0);
    vec3 hue = mix(mix(tone[1], tone[2], 0.55), mix(tone[2], tone[5], 0.55), lit);
    float near = sun.z * exp(-length(p - sun.xy) * 8.0); hue += tone[5] * near * 0.45; body *= 1.0 - 0.6 * near;   // thin where the light comes through
    return mix(c, hue, body * high * smoothstep(0.02, 0.14, p.y) * (1.0 - 0.35 * smoothstep(0.35, 0.7, p.y)));
}
// The line of a hill or a ridge: x along, seed, how fine, how sharp.
float ridge(float x, float seed, float fine, float sharp, int octaves) {
    float a = sharp < 1.0 ? fbm(vec2(x * fine, seed), octaves) : 0.0; if (sharp <= 0.0) return a;
    float b = 1.0 - abs(2.0 * fbm(vec2(x * fine + 7.7, seed + 3.1), octaves) - 1.0); return mix(a, b * b, sharp);
}
// Everything below is laid down from the front to the back: `c` is what is there so far, `see` how much still shines through.
// Once nothing does, what lies behind isn't worked out.
void lay(inout vec3 c, inout float see, vec3 what, float much) { c += see * much * what; see *= 1.0 - much; }

// ---- 1: grassland, moved by the wind
vec3 meadow(vec2 p) {
    vec3 c = vec3(0.0); float see = 1.0, far = clamp(-p.y / deep, 0.0, 1.6), away = 1.0 / (0.16 + far);
    // Blades, the near rows first. Each leans with the wind where it stands and springs back a little.
    if (p.y < 0.03) for (int k = 10; k >= 0 && see > 0.02; k--) {
        float f = float(k) / 10.0, foot = -deep * mix(0.16, 1.55, f * f * 0.65 + f * 0.35), tall = mix(0.018, 0.150, f * f), thick = mix(0.0017, 0.0062, f);
        if (p.y > foot + tall * 1.25 || p.y < foot - tall * 0.6) continue;
        float step = thick * mix(1.15, 1.9, f), push = gust(p.x * 2.2, f); int at = int(floor(p.x / step)); vec3 row = mix(tone[3], tone[4], 0.35 + 0.65 * f);
        for (int n = 3; n >= -3 && see > 0.02; n--) {
            vec4 d = dice(ivec2(at + n, k * 97 + 11)); float r = d.x, q = d.w, root = (float(at + n) + 0.15 + 0.7 * q) * step;
            float h = tall * (0.45 + 0.75 * r) * (0.75 + 0.5 * d.z), v = (p.y - foot) / h + 0.12 * q;
            if (v < 0.0 || v > 1.0) continue;
            float bend = (0.20 * (q - 0.42) + 0.85 * push + 0.05 * wind * sin(time * (2.2 + 1.6 * r) + 30.0 * q)) * h;
            float on = smoothstep(px, -px, abs(p.x - root - bend * v * v) - thick * 0.5 * (1.0 - v * v * 0.92)) * smoothstep(1.0, 0.9, v);
            if (on <= 0.0) continue;
            vec3 leaf = row * (0.30 + 0.78 * v) * (0.78 + 0.44 * q); leaf += tone[5] * v * v * (0.10 + 0.24 * push) * mix(0.45, 1.0, sun.z);
            if (r > 0.965 && k > 3) leaf = mix(leaf, tone[5], smoothstep(0.86, 0.93, v) * 0.8);
            lay(c, see, leaf, on * mix(0.55, 1.0, f));
        }
    }
    // The meadow itself: soft, with the wind running over it as light.
    if (see > 0.02 && p.y < 0.016) {
        float run = fbm(vec2(p.x * away * 1.35 - air * 1.5, away * 1.6 + time * 0.03), 3), tuft = fbm(vec2(p.x * away * 9.0, away * 26.0), 3);
        vec3 g = mix(tone[3], tone[4], smoothstep(0.0, 1.1, far)) * (0.95 + 0.30 * (tuft - 0.5) * smoothstep(0.04, 0.40, far));
        g += (tone[5] * 0.20 + tone[4] * 0.35) * smoothstep(0.50, 0.78, run) * wind * (0.35 + 0.65 * smoothstep(0.0, 0.4, far));
        lay(c, see, g, smoothstep(0.012, 0.004, p.y + 0.010 * (noise(vec2(p.x * 9.0, 9.0)) - 0.5)));
    }
    if (p.y < 0.16) for (int k = 2; k >= 0 && see > 0.02; k--) {
        float f = float(k), top = 0.070 - 0.024 * f + 0.075 * (ridge(p.x + f * 3.7, 4.0 + f, 1.05 + 0.35 * f, 0.0, 4) - 0.45);
        vec3 hill = mix(mix(tone[2], tone[3], 0.42 + 0.24 * f), tone[3] * 1.08, clamp((top - p.y) * 5.0, 0.0, 0.5));
        hill += tone[5] * 0.05 * sun.z * (1.0 - sun.w) * smoothstep(0.05, 0.0, top - p.y);
        lay(c, see, hill, smoothstep(-px, px, top - p.y));
    }
    return see > 0.02 ? c + see * clouds(starry(sky(p), p, 1.0), p, 0.60, 0.72) : c;
}

// ---- 2: mountains with drifting mist
vec3 peaks(vec2 p) {
    vec3 c = vec3(0.0); float see = 1.0, side = clamp((sun.x - p.x) * 3.0, -1.0, 1.0);
    // The last slope before the desk, with a dark line of firs.
    float wood = -0.045 - 0.35 * (deep - 0.05) + 0.045 * (ridge(p.x, 31.0, 1.3, 0.0, 3) - 0.5), cell = 0.0125, i = floor(p.x / cell), best = 0.0;
    if (p.y < wood + 0.05) {
        for (int n = -1; n <= 1; n++) {
            vec4 r = dice(ivec2(int(i) + n, 77)); float x = (i + float(n) + 0.5 + 0.5 * (r.w - 0.5)) * cell, h = 0.016 + 0.030 * r.x, v = (p.y - wood) / h;
            if (v < 1.0) best = max(best, smoothstep(px, -px, abs(p.x - x) - 0.0052 * (1.0 - v) * (0.72 + 0.28 * abs(fract(v * 5.0) * 2.0 - 1.0))));
        }
        lay(c, see, tone[4] * (0.62 + 0.25 * fbm(p * 30.0, 2)), max(best * step(wood, p.y), smoothstep(px, -px, p.y - wood)));
    }
    if (p.y < 0.45) for (int k = 4; k >= 0 && see > 0.02; k--) {
        float f = float(k) / 4.0, fine = mix(1.15, 2.3, f), high = mix(0.345, 0.085, pow(f, 0.72)), x = p.x + f * 5.3 + 0.35, seed = 2.0 + 5.0 * f, foot = -0.030 - 0.055 * f;
        if (p.y > foot + high * 1.22 + 0.12 * f) continue;
        float top = high * (0.18 + 1.02 * ridge(x, seed, fine, 0.86, 5)) + foot, d = top - p.y;
        // Mist between this row and the one before it.
        float lie = top * 0.30 - 0.020 - 0.02 * f, band = exp(-pow((p.y - lie) / (0.060 + 0.045 * (1.0 - f)), 2.0));
        if (band > 0.02) lay(c, see, mix(tone[2], tone[1], 0.12) * 0.98, band * mix(0.88, 0.62, f) * smoothstep(0.30, 0.66, fbm(vec2(p.x * (1.5 + f) - air * (0.10 + 0.09 * f) + f * 9.0, (p.y - lie) * 5.5 + time * 0.012), 3)));
        if (d < -px || see < 0.02) continue;
        float near = ridge(x + 0.012, seed, fine, 1.0, 3) - ridge(x - 0.012, seed, fine, 1.0, 3);
        float rock = fbm(vec2(x * 15.0 + d * 11.0, d * 9.0 + f * 9.0) + 1.4 * fbm(vec2(x * 7.0, d * 14.0), 2), 4), rib = 1.0 - abs(2.0 * fbm(vec2(x * 11.0 - d * 6.0, d * 5.0 + f * 3.0), 3) - 1.0);
        float face = clamp(0.48 - side * near * 5.6 + (rock - 0.5) * 1.1 + (rib - 0.72) * 1.3, 0.0, 1.0);
        vec3 hill = mix(mix(tone[2], tone[3], 0.40 + 0.38 * f), mix(tone[3], tone[4], 0.35 + 0.65 * f), smoothstep(0.0, 0.9, f));
        float snow = smoothstep(0.09, 0.24, p.y + 0.16 * (rock - 0.5)) * (1.0 - f) * smoothstep(0.36, 0.60, rib * 0.62 + 0.30 * face - 0.10 * rock);
        hill = hill * (0.78 + 0.36 * face) + mix(tone[2], tone[5], 0.45) * snow * (0.06 + 0.32 * face) * mix(0.50, 0.85, sun.z);
        // It dissolves towards its foot: there the mist lies.
        float low = smoothstep(0.02, 0.10 + 0.13 * (1.0 - f), d); hill = mix(hill, mix(tone[2], tone[3], 0.30 + 0.25 * f), low * 0.62 * (1.0 - 0.55 * f));
        lay(c, see, hill, smoothstep(-px, px, d));
    }
    return see > 0.02 ? c + see * clouds(starry(sky(p), p, 0.9), p, 0.42, 0.45) : c;
}

// ---- 3: a calm sea and its shore
vec3 shore(vec2 p) {
    vec3 c = tone[2];
    if (p.y > -px) {
        float side = wide / zoom, land = 0.052 * ridge(p.x * 0.8 + 2.0, 12.0, 1.3, 0.35, 4) * smoothstep(0.10 * side, 0.42 * side, -p.x) + 0.026 * ridge(p.x + 9.0, 13.0, 2.0, 0.2, 4) * smoothstep(0.24 * side, 0.44 * side, p.x) - 0.001;
        c = mix(clouds(starry(sky(p), p, 1.0), p, 0.50, 0.62), mix(tone[2], tone[3], 0.55), smoothstep(-px, px, land - p.y) * step(0.0, p.y));
        if (p.y > 0.0) return c;
    }
    float far = -p.y / deep, away = 1.0 / (far + 0.045);
    vec2 g = vec2(p.x * away * 2.1, away * 3.4);
    float a = noise(g * vec2(1.0, 2.1) + vec2(time * 0.10, -time * 0.32)), b = noise(g * vec2(2.3, 4.7) + vec2(-time * 0.16, -time * 0.47) + 9.0), slope = (a - 0.5) * 0.65 + (b - 0.5) * 0.45, calm = smoothstep(0.0, 0.10, far);
    // The water gives back the sky above it, broken by the small waves, and gets its own colour towards you.
    vec2 up_ = vec2(p.x + slope * 0.05 * calm, clamp(-p.y * 1.15 + slope * 0.11 * calm, 0.0, 1.0));
    vec3 mirror = clouds(sky(up_), up_, 0.50, 0.42);
    vec3 sea = mix(mirror, mix(tone[3], tone[4], smoothstep(0.0, 0.9, far)), 0.34 + 0.38 * smoothstep(0.0, 0.8, far)) * (0.93 + 0.22 * slope);
    // The way of light under the sun or the moon.
    float path = exp(-pow((p.x - sun.x) / (0.030 + 0.20 * -p.y + 0.028 * far), 2.0)), glint = smoothstep(0.50, 0.86, a * 0.55 + b * 0.62);
    sea += tone[5] * path * sun.z * (0.10 + 0.95 * glint) * mix(0.75, 0.5, sun.w);
    sea = mix(sea, tone[2], 0.45 * exp(far * -14.0));
    c = mix(c, sea, smoothstep(px, -px, p.y));
    // It comes up the sand and goes back, one breath in eleven seconds.
    float breath = sin(time * 0.571), line = -deep * (0.80 + 0.055 * breath + 0.13 * (fbm(vec2(p.x * 1.5 + 3.0, time * 0.02), 3) - 0.5)) , wet = line - 0.020 - 0.012 * (1.0 - breath), d = line - p.y;
    vec3 sand = mix(tone[4], tone[5], 0.17) * (0.92 + 0.16 * fbm(p * vec2(60.0, 160.0), 3)), damp = mix(sand * 0.62, mirror, 0.30);
    c = mix(c, mix(damp, sand, smoothstep(line - wet, (line - wet) * 2.4, d)), smoothstep(-px, px * 2.0, d));
    float lace = fbm(vec2(p.x * 34.0, p.y * 80.0 - time * 0.12), 3), foam = smoothstep(0.011, 0.0, abs(d + 0.004)) * smoothstep(0.34, 0.62, lace) + 0.55 * smoothstep(0.0035, 0.0, abs(d + 0.001));
    return mix(c, mix(tone[2], tone[5], 0.5) * 1.12, clamp(foam, 0.0, 1.0) * 0.72);
}

// ---- 4: dunes under the stars
vec3 dunes(vec2 p) {
    vec3 c = vec3(0.0); float see = 1.0;
    if (p.y < 0.23) for (int k = 3; k >= 0 && see > 0.02; k--) {
        float f = float(k) / 3.0, x = p.x * mix(1.5, 0.62, f) + f * 4.9 + 1.7, high = mix(0.075, 0.17, f), foot = mix(0.012, -0.96 * deep - 0.055, pow(f, 1.15));
        if (p.y > foot + high * 1.1 + 0.03) continue;
        // A long back on one side and a steep fall on the other.
        float w = x + 0.16 * (noise(vec2(x * 1.7, 5.0 + f)) - 0.5), cell = floor(w), u = w - cell, tip = 0.60 + 0.16 * (hash(ivec2(int(cell), 40 + k)) - 0.5);
        float peak = 0.55 + 0.45 * hash(ivec2(int(cell), 60 + k)), l = u < tip ? pow(u / tip, 1.45) : pow(1.0 - (u - tip) / (1.0 - tip), 1.9), top = foot + high * peak * l, d = top - p.y;
        if (d < -0.03) continue;
        // The crest runs down towards you in a curve; light on one side of it, night on the other.
        float crest = tip - 0.20 * (1.0 - exp(-max(d, 0.0) / (high * 0.55))) + 0.045 * sin(d * 34.0 + f * 5.0) * smoothstep(0.0, 0.10, d);
        float lit = mix(0.42, smoothstep(0.030, -0.030, u - crest), smoothstep(0.0, 0.16, u) * smoothstep(1.0, 0.84, u)); if (sun.x < 0.0) lit = 1.0 - lit * 0.75;
        vec3 base = mix(mix(tone[2], tone[3], 0.45 + 0.35 * f), tone[4], smoothstep(0.30, 1.0, f) * 0.75);
        float ripple = sin((d * 520.0 + sin(x * 21.0) * 2.4 + sin(x * 53.0)) * mix(1.6, 0.8, f)) * smoothstep(0.25, 1.0, f) * exp(-d * 9.0);
        vec3 sand = base * (0.60 + 0.62 * lit + 0.045 * ripple) + tone[5] * lit * (0.055 + 0.12 * exp(-d * 26.0)) * (0.35 + 0.65 * sun.z);
        lay(c, see, sand * (1.0 - 0.22 * smoothstep(0.02, 0.22, d)), smoothstep(-px, px, d));
        // Sand smokes off the crests when the wind is up.
        if (d < 0.004) lay(c, see, mix(tone[2], tone[5], 0.5), 0.40 * smoothstep(0.50, 0.82, fbm(vec2(p.x * 7.0 - air * 2.6, p.y * 26.0 + f * 7.0), 3)) * smoothstep(-0.028, 0.0, d) * smoothstep(0.004, 0.0, d) * wind * l);
    }
    if (see < 0.02) return c;
    vec3 over = sky(p); vec2 t = mat2(0.83, 0.56, -0.56, 0.83) * (p - vec2(0.02, 0.26)); float river = 0.0;   // the Milky Way, leaning
    if (abs(t.y) < 0.24 && stars > 0.0) {
        river = exp(-pow(t.y / 0.105, 2.0)) * (0.35 + 0.65 * fbm(t * vec2(3.0, 6.5) + 4.0, 5)); float dust = smoothstep(0.44, 0.68, fbm(t * vec2(4.0, 11.0) + 21.0, 4)) * exp(-pow(t.y / 0.05, 2.0));
        over += mix(vec3(0.42, 0.50, 0.92), vec3(0.95, 0.74, 0.72), 0.35 * smoothstep(0.25, 0.8, river)) * river * (1.0 - 0.72 * dust) * 0.27 * stars * smoothstep(0.03, 0.22, p.y);
    }
    return c + see * starry(over, p, 1.0 + 1.6 * river);
}

// ---- 5: northern light over a still lake
vec3 lights(vec2 p) {
    vec3 all = vec3(0.0); if (p.y < 0.0) return all;
    for (int k = 0; k < 3; k++) {
        float f = float(k), x = p.x * (0.85 + 0.25 * f) + f * 3.1, slow = time * (0.020 + 0.006 * f);
        float bend = fbm(vec2(x * 0.75 + slow, f * 7.0 + time * 0.012), 3) - 0.5, foot = 0.120 + 0.105 * f + 0.36 * bend, v = p.y - foot; if (v < -0.016) continue;
        float across = x * 13.0 + bend * 24.0 + time * 0.10, rays = 0.40 + 0.60 * noise(vec2(across, f * 5.0 + time * 0.16)) * (0.55 + 0.45 * noise(vec2(across * 4.3, time * 0.30)));
        float alive = smoothstep(0.12, 0.60, fbm(vec2(x * 0.9 - slow * 1.6, 20.0 + f * 3.0 + time * 0.015), 2)), tall = (0.115 + 0.13 * rays) * (0.7 + 0.6 * alive);
        float body = smoothstep(-0.016, 0.012, v) * exp(-max(v, 0.0) / tall) * rays * alive;
        vec3 hue = mix(tone[5], vec3(0.20, 0.78, 0.86), smoothstep(0.05, 0.20, v)); hue = mix(hue, vec3(0.52, 0.30, 0.92), smoothstep(0.12, 0.36, v));
        hue = mix(hue, vec3(0.86, 0.34, 0.62), 0.55 * smoothstep(0.022, -0.012, v));
        all += hue * body * (0.80 - 0.17 * f);
    }
    return all;
}
vec3 aurora(vec2 p) {
    float bank = 0.0; vec2 at = p;
    if (p.y < 0.0) { float far = -p.y / deep, away = 1.0 / (far + 0.06); bank = 1.0; at = vec2(p.x + 0.010 * (noise(vec2(p.x * away * 3.0, away * 9.0 - time * 0.22)) - 0.5) * smoothstep(0.0, 0.3, far), -p.y * 1.06 + 0.030 * (noise(vec2(p.x * away * 1.4 + 5.0, away * 6.0 - time * 0.30)) - 0.5) * smoothstep(0.0, 0.25, far)); }
    vec3 c = starry(sky(at), at, bank > 0.5 ? 0.35 : 1.0);
    vec3 glow = lights(at); c = c * (1.0 - 0.25 * min(1.0, glow.g)) + glow * mix(0.35, 1.0, stars);
    c += tone[5] * 0.10 * exp(-abs(at.y - 0.03) * 9.0) * stars;
    if (at.y < 0.14) for (int k = 0; k < 3; k++) {
        float f = float(k), top = (0.085 - 0.022 * f) * (0.25 + 1.35 * ridge(p.x + 2.0 + f * 4.3, 50.0 + f, 1.35 + 0.55 * f, 0.75, 4)) - 0.010 * f, d = top - at.y; if (d < -px) continue;
        float rock = fbm(vec2(p.x * 16.0 + d * 9.0, at.y * 30.0 + f * 4.0), 3);
        vec3 hill = mix(mix(tone[2], tone[3], 0.45 + 0.2 * f), tone[4], 0.28 * f) * (0.72 + 0.5 * rock) + tone[5] * 0.10 * stars * smoothstep(0.44, 0.70, rock) * smoothstep(0.10, 0.0, d);
        c = mix(c, hill, smoothstep(-px, px, d));
    }
    if (bank > 0.5) { float far = -p.y / deep; c = mix(c * vec3(0.60, 0.68, 0.76), tone[4], 0.16 + 0.44 * smoothstep(0.25, 1.35, far)); c += tone[2] * 0.30 * exp(-far * 16.0); }
    return c;
}

// ---- 0: the original blue, exactly as it was
vec3 blue(vec2 q) {
    vec3 ink = vec3(0.035, 0.047, 0.13), night = vec3(0.060, 0.078, 0.20);
    vec3 c = mix(ink, night, smoothstep(0.35, 0.75, q.y)); c = mix(c, vec3(0.040, 0.055, 0.145), smoothstep(0.8, 1.0, q.y));
    c += vec3(0.10, 0.46, 0.80) * 0.20 * soft(length((q - vec2(0.98, 0.80)) * vec2(1.0, 1.7)) / 0.85);
    return c + vec3(0.38, 0.30, 1.00) * 0.20 * soft(length((q - vec2(0.02, 0.72)) * vec2(1.0, 1.7)) / 0.85);
}

float bright(vec3 c) { return dot(pow(max(c, 0.0), vec3(2.2)), vec3(0.2126, 0.7152, 0.0722)); }

vec3 landscape(vec2 q) {
    if (scene == 0) return blue(q);
    if (q.y < edge - 0.015) return tone[4];   // under the desk nobody looks
    zoom = clamp(wide / 1.2, 0.52, 1.0); deep = max(horizon - edge, 0.03) / zoom; px = dot_ / zoom;
    vec2 p = vec2((q.x - 0.5) * wide, q.y - horizon) / zoom;
    vec3 c = scene == 1 ? meadow(p) : scene == 2 ? peaks(p) : scene == 3 ? shore(p) : scene == 4 ? dunes(p) : aurora(p);
    // Developed like a dark film: what is dark stays as it is, what is bright comes down and nothing burns out, so the desk's
    // white words and the devices' own screens stay the brightest things there are.
    c *= pow(1.0 / (1.0 + 1.15 * bright(c)), 1.0 / 2.2); c = max(mix(vec3(dot(c, vec3(0.30, 0.59, 0.11))), c, 1.16), 0.0);
    return c * (1.0 - 0.16 * smoothstep(0.55, 1.15, length((q - vec2(0.5, 0.55)) * vec2(0.9, 1.0)) * 1.25));   // its corners a little darker
}

void main() { color = vec4(landscape(s * 0.5 + 0.5), 1.0); }
