#version 300 es
precision highp float; precision highp int;
in vec3 at, normal; in vec2 uv;
uniform vec3 from, paint, own, sidePaint, backPaint; uniform vec4 stuff; uniform vec2 has, shows, fitA, fitB;
uniform float mirror, power, seen; uniform int type, role;
uniform sampler2D studio, screen, arrived;
out vec4 color;
vec3 lamps(vec3 d, float strip) {
    vec2 q = vec2(atan(d.x, d.z) / 6.2831853, acos(clamp(d.y, -1.0, 1.0)) / 3.14159265);
    q.y = (strip + clamp(q.y, 0.008, 0.992)) / 5.0;
    vec4 s = textureLod(studio, q, 0.0); vec3 c = s.rgb * s.a; return c * c * 12.0;
}
vec3 shine(vec3 d, float rough) {
    float k = rough < 0.25 ? rough / 0.25 : rough < 0.45 ? 1.0 + (rough - 0.25) / 0.2 : 2.0 + min((rough - 0.45) / 0.25, 1.0);
    float a = floor(k); return mix(lamps(d, a), lamps(d, min(a + 1.0, 3.0)), k - a);
}
vec3 show(vec3 c) { c *= 1.12; c = c * (1.0 + c * 0.10) / (1.0 + c * 0.42); return pow(max(c, 0.0), vec3(1.0 / 2.2)); }
void main() {
    if (mirror > 0.5 && at.y > 0.0) discard;
    vec3 v = from - at; if (mirror > 0.5) { v.y = from.y - at.y; } v = normalize(v);
    vec3 n = normalize(normal);
    if (dot(n, v) < 0.0) { if (type == 2 || type > 3) discard; n = -n; }
    float a = seen; vec3 c;
    if (type == 0) {
        vec3 base = role == 1 ? sidePaint : role == 2 ? backPaint : paint; base *= (1.0 - stuff.z) * (1.0 - stuff.z);
        float metal = stuff.x, rough = stuff.y, nv = clamp(dot(n, v), 0.0, 1.0), edge = pow(1.0 - nv, 5.0);
        vec3 f0 = mix(vec3(0.04), base, metal), f = f0 + (max(vec3(1.0 - rough), f0) - f0) * edge, r = reflect(-v, n);
        c = lamps(n, 4.0) * base * (1.0 - metal) * 0.75 + shine(r, rough) * f * mix(0.72, 0.98, metal);
        vec3 l = normalize(vec3(-4.0, 11.0, 8.0)), hv = normalize(l + v); float nl = max(dot(n, l), 0.0), nh = max(dot(n, hv), 0.0), al = rough * rough, d = nh * nh * (al * al - 1.0) + 1.0;
        c += vec3(0.86, 0.92, 1.0) * nl * (base * (1.0 - metal) * 0.30 + f * min(al * al / (12.566 * d * d) * 0.9, 3.0));
        if (has.y > 0.5) c += shine(r, 0.05) * (0.04 + 0.96 * edge) * 0.5;
        c += own * (has.x > 0.5 ? power : 1.0);
    } else if (type == 1) c = paint * stuff.w * (has.x > 0.5 ? 0.04 + 0.96 * power : 1.0);
    else if (type == 2) {
        // Its wallpaper, else the original blue.
        vec2 q = vec2(uv.x, 1.0 - uv.y); float g = clamp(q.x * 0.55 + (1.0 - q.y) * 0.62, 0.0, 1.0);
        c = mix(vec3(0.03, 0.05, 0.30), mix(vec3(0.06, 0.24, 0.95), vec3(0.24, 0.72, 1.0), smoothstep(0.45, 1.1, g)), smoothstep(0.0, 0.62, g));
        c = mix(c, vec3(0.40, 0.30, 0.98), smoothstep(0.55, 0.0, length(q - vec2(0.02, 0.05))) * 0.6);
        if (shows.x > 0.5) c = texture(screen, (q - 0.5) * fitA + 0.5).rgb;
        if (shows.y > 0.001) { vec2 z = (q - 0.5) * fitB + 0.5; vec3 k = z.x < 0.0 || z.y < 0.0 || z.x > 1.0 || z.y > 1.0 ? c * 0.18 : texture(arrived, z).rgb; c = mix(c, k, shows.y); }
        c *= 0.13 + 0.87 * min(power, 1.0); c += vec3(0.30, 0.55, 1.0) * max(power - 1.0, 0.0) * 0.5;
        color = vec4(c, a); if (mirror > 0.5) color.a = a * 0.26 * exp(at.y * 1.5); return;
    } else if (type == 3) c = paint + vec3(0.02, 0.03, 0.06) * pow(1.0 - clamp(dot(n, v), 0.0, 1.0), 3.0);
    else if (type == 4) { c = vec3(0.70, 0.78, 0.98); a *= texture(screen, vec2(uv.x, 1.0 - uv.y)).r * 0.9; }
    else if (type == 5) { c = vec3(0.004); a *= texture(screen, vec2(uv.x, 1.0 - uv.y)).r * 0.9; }
    else if (type == 6) { float g = dot(uv - vec2(0.0, 1.0), vec2(1.0, -0.88)) / 1.774; a *= g < 0.42 ? mix(0.085, 0.022, g / 0.42) : 0.0; color = vec4(1.0, 1.0, 1.0, a); return; }
    else { c = vec3(0.0); a *= 0.35; }
    color = vec4(show(c), a);
    if (mirror > 0.5) color.a = a * 0.26 * exp(at.y * 1.5);
}
