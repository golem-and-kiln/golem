#version 450
layout(set = 0, binding = 0) uniform sampler2D u_mul;
layout(set = 0, binding = 1) uniform sampler2D u_add;
layout(push_constant, std430) uniform Push {
    vec4 uv_xform;
} pc;

layout(location = 0) out vec4 o_color;

void main() {
    vec2 uv = gl_FragCoord.xy * pc.uv_xform.xy + pc.uv_xform.zw;
    vec3 mul_rgb = textureLod(u_mul, uv, 0.0).rgb;
    o_color = vec4(mul_rgb, 1.0);
}
