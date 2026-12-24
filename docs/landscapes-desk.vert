#version 300 es
// Goes with landscapes-desk.frag: one triangle over the whole picture, as `room.vert`, and how much darker the land has to be
// under each of the words (§33.5). Worked out here because here it is three times a picture, not once for every point.
precision highp float; precision highp int;
uniform highp sampler2D land; uniform float wide; uniform int names; uniform vec4 name[12];
out vec2 s; flat out vec4 need[3];
float bright(vec3 c) { return dot(pow(max(c, 0.0), vec3(2.2)), vec3(0.2126, 0.7152, 0.0722)); }
void main() {
    s = vec2(gl_VertexID == 1 ? 3.0 : -1.0, gl_VertexID == 2 ? 3.0 : -1.0); gl_Position = vec4(s, 0.0, 1.0);
    need[0] = vec4(1.0); need[1] = vec4(1.0); need[2] = vec4(1.0);
    for (int i = 0; i < names; i++) {
        float top = 0.0, all = 0.0;
        for (int k = 0; k < 9; k++) { float b = bright(textureLod(land, name[i].xy + vec2(float(k % 3 - 1) * name[i].z / wide, float(k / 3 - 1) * name[i].w), 0.0).rgb); top = max(top, b); all += b / 9.0; }
        need[i / 4][i % 4] = pow(min(1.0, 0.170 / max(mix(all, top, 0.5), 0.001)), 1.0 / 2.2);
    }
}
