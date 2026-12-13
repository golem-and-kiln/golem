#version 450
layout(set = 0, binding = 0) uniform sampler2D u_mul;
layout(set = 0, binding = 1) uniform sampler2D u_add;
layout(push_constant, std430) uniform Push {
    vec4 uv_xform; // xy = 1/(2*half_size), zw = -roi_origin/(2*half_size)
} pc;

layout(location = 0, index = 0) out vec4 o_color;
layout(location = 0, index = 1) out vec4 o_factor;

void main() {
    vec2 uv = gl_FragCoord.xy * pc.uv_xform.xy + pc.uv_xform.zw;
    vec3 mul_rgb = textureLod(u_mul, uv, 0.0).rgb;
    vec3 add_rgb = textureLod(u_add, uv, 0.0).rgb;
    o_color = vec4(add_rgb, 0.0);
    o_factor = vec4(mul_rgb, 1.0);
}
