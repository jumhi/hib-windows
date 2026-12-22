#version 300 es
layout(location=0) in vec3 p; layout(location=1) in vec3 n; layout(location=2) in vec2 t;
uniform mat4 world, eye; uniform vec3 low, size; uniform vec4 stretch, glass; uniform int type;
out vec3 at, normal; out vec2 uv;
void main() {
    vec3 q = low + p * size, m = n;
    if (stretch.w > 0.5) {   // one monitor becomes any monitor: wider, higher, bent
        q.x += sign(q.x) * stretch.x * clamp((abs(q.x) - 1.2) / 1.2, 0.0, 1.0);
        q.y += stretch.y * clamp((q.y - 1.0) / 2.6, 0.0, 1.0);
        q.z += q.x * q.x * 0.5 * stretch.z; if (stretch.z > 0.0 && type > 1) q.z += type == 3 ? 0.012 : 0.03; m.x -= q.x * stretch.z * m.z;
    }
    uv = type == 2 ? vec2((q.x - glass.x) / glass.z, (q.y - glass.y) / glass.w) * 0.5 + 0.5 : t;
    vec4 w = world * vec4(q, 1.0);
    at = w.xyz; normal = mat3(world) * m;
    gl_Position = eye * vec4(q, 1.0);
    // Thin things on top of each other keep their order also from far away.
    float over = type == 3 ? 0.00015 : type == 2 ? 0.0005 : type == 4 || type == 5 ? 0.0006 : type == 1 || type == 7 ? 0.0009 : type == 6 ? 0.0011 : 0.0;
    gl_Position.z -= over * gl_Position.w;
}
