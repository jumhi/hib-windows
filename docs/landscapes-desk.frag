#version 300 es
// H.I.B landscapes, second of two: the desk before the landscape (docs/SPACE.md §33). It takes the place of `room.frag`,
// which the phone and Windows share; with `scene` 0 it draws the same picture as that did.
precision highp float; precision highp int;
in vec2 s; out vec4 color;
uniform vec3 eye, ahead, right, up; uniform float shift; uniform int count; uniform vec4 place[16], tint[16]; uniform vec2 turned[16];
uniform int scene;
uniform sampler2D land;     // what landscapes.frag drew; linear, clamped to its edges
uniform float wide, edge;   // as there
uniform vec3 tone[6];
uniform int names; uniform vec4 name[12];   // the words over it: middle x, y (0 … 1), half width, half height (parts of the height)

float soft(float r) { float k = clamp(1.0 - r, 0.0, 1.0); return k * k * (3.0 - 2.0 * k); }
float bright(vec3 c) { return dot(pow(max(c, 0.0), vec3(2.2)), vec3(0.2126, 0.7152, 0.0722)); }

void main() {
    vec2 q = s * 0.5 + 0.5; vec3 ink = vec3(0.035, 0.047, 0.13), c = texture(land, q).rgb;
    // Under words the land is never brighter than white letters can stand (§33.5): as much darker as its brightness there
    // asks for, fading out so slowly that nobody sees where. Where it is dark already nothing changes.
    if (scene > 0) for (int i = 0; i < names; i++) {
        vec2 o = max(abs(vec2((q.x - name[i].x) * wide, q.y - name[i].y)) - name[i].zw, 0.0); float near = exp(-dot(o, o) * 75.0), top = 0.0, all = 0.0;
        if (near < 0.01) continue;
        for (int k = 0; k < 9; k++) { float b = bright(texture(land, name[i].xy + vec2(float(k % 3 - 1) * name[i].z / wide, float(k / 3 - 1) * name[i].w)).rgb); top = max(top, b); all += b / 9.0; }
        top = mix(all, top, 0.5);
        c *= mix(1.0, pow(min(1.0, 0.200 / max(top, 0.001)), 1.0 / 2.2), near);
    }
    vec3 d = ahead + right * s.x + up * (s.y - shift);
    if (d.y < -0.001) {
        vec3 w = eye - d * (eye.y / d.y); float far = length(w - eye), here = 1.0 - smoothstep(16.0, 40.0, far), solid = 0.85;
        vec3 desk = mix(vec3(0.050, 0.075, 0.215), ink, smoothstep(2.0, 7.0, w.z));
        if (scene > 0) {
            // Dark glass that ends at `edge` and gives back a little of what stands behind it.
            here = smoothstep(edge, edge - 0.012, q.y); solid = 1.0; float slant = smoothstep(0.40, 0.0, edge - q.y);
            vec3 back = vec3(0.0); for (int i = -2; i <= 2; i++) back += texture(land, vec2(q.x + float(i) * 0.010, min(0.995, 2.0 * edge - q.y + 0.004 * float(i)))).rgb * 0.2;
            desk = mix(desk, mix(tone[2], tone[1], 0.4) * 0.30, 0.42); desk = mix(desk, back * 0.72, 0.08 + 0.42 * slant * slant);
            desk += mix(tone[2], tone[5], 0.4) * 0.30 * smoothstep(0.0055, 0.0, abs(q.y - edge + 0.008));   // the light on its far edge
        }
        c = mix(c, desk, here * solid);
        float dark = 1.0; vec3 glow = vec3(0.0);
        for (int i = 0; i < count; i++) {
            vec2 o = w.xz - place[i].xy; o = vec2(o.x * turned[i].x - o.y * turned[i].y, o.x * turned[i].y + o.y * turned[i].x) / place[i].zw;
            float r = length(o); if (r >= 1.0) continue;
            if (tint[i].a > 0.0) dark *= 1.0 - tint[i].a * soft(r) * (scene > 0 ? here : 1.0); else { float k = soft(r); glow += tint[i].rgb * k * k; }
        }
        c = c * dark + glow * here;
    }
    // A grain finer than the eye keeps the dark from showing steps.
    c += (fract(sin(dot(gl_FragCoord.xy, vec2(12.9898, 78.233))) * 43758.5453) - 0.5) / 255.0;
    color = vec4(c, 1.0);
}
