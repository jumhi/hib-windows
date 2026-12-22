#version 300 es
precision highp float; precision highp int;
in vec2 s; out vec4 color;
uniform vec3 eye, ahead, right, up; uniform float shift; uniform int count; uniform vec4 place[16], tint[16]; uniform vec2 turned[16];
float soft(float r) { float k = clamp(1.0 - r, 0.0, 1.0); return k * k * (3.0 - 2.0 * k); }
void main() {
    vec2 q = s * 0.5 + 0.5;
    vec3 ink = vec3(0.035, 0.047, 0.13), night = vec3(0.060, 0.078, 0.20);
    vec3 c = mix(ink, night, smoothstep(0.35, 0.75, q.y)); c = mix(c, vec3(0.040, 0.055, 0.145), smoothstep(0.8, 1.0, q.y));
    c += vec3(0.10, 0.46, 0.80) * 0.20 * soft(length((q - vec2(0.98, 0.80)) * vec2(1.0, 1.7)) / 0.85);
    c += vec3(0.38, 0.30, 1.00) * 0.20 * soft(length((q - vec2(0.02, 0.72)) * vec2(1.0, 1.7)) / 0.85);
    vec3 d = ahead + right * s.x + up * (s.y - shift);
    if (d.y < -0.001) {
        vec3 w = eye - d * (eye.y / d.y); float far = length(w - eye), here = 1.0 - smoothstep(16.0, 40.0, far);
        vec3 desk = mix(vec3(0.050, 0.075, 0.215), ink, smoothstep(2.0, 7.0, w.z));
        c = mix(c, desk, here * 0.85);
        float dark = 1.0; vec3 glow = vec3(0.0);
        for (int i = 0; i < count; i++) {
            vec2 o = w.xz - place[i].xy; o = vec2(o.x * turned[i].x - o.y * turned[i].y, o.x * turned[i].y + o.y * turned[i].x) / place[i].zw;
            float r = length(o); if (r >= 1.0) continue;
            if (tint[i].a > 0.0) dark *= 1.0 - tint[i].a * soft(r); else { float k = soft(r); glow += tint[i].rgb * k * k; }
        }
        c = c * dark + glow * here;
    }
    // A grain finer than the eye keeps the dark from showing steps.
    c += (fract(sin(dot(gl_FragCoord.xy, vec2(12.9898, 78.233))) * 43758.5453) - 0.5) / 255.0;
    color = vec4(c, 1.0);
}
