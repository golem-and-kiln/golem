// Decoupled hardware ray-query firelight shadow and RTAO pass (half-res compute).
// Kept isolated from pcr_prim.h so all 42 raster shaders stay untouched and fast.
#extension GL_EXT_ray_query : require

layout(local_size_x = 8, local_size_y = 8) in;

#ifdef PCR_RT_MS
layout(set = 0, binding = 0) uniform sampler2DMS u_depth;
layout(set = 0, binding = 1) uniform sampler2DMS u_colour;
#else
layout(set = 0, binding = 0) uniform sampler2D u_depth;
layout(set = 0, binding = 1) uniform sampler2D u_colour;
#endif
layout(set = 0, binding = 2) uniform accelerationStructureEXT u_tlas;

struct RtLight {
    vec4 pos;  // xyz world position, w = 1 / R^2
    vec4 col;  // rgb intensity (0..255+), w = duration
    ivec4 meta;
};

layout(set = 0, binding = 3, std430) readonly buffer RtFrame {
    mat4 inv_view;
    vec4 cam_pos;      // xyz = frame camera eye in world space
    vec4 screen_xy;    // sx, sy, cx, cy
    vec4 screen_z;     // cz, az, 0, 0
    vec4 ambient;      // rgb base ambient (0..255 scale)
    uvec4 counts;      // x = light_count, y = mode (1 = shadows, 2 = shadows + AO)
    ivec4 target_info; // x = full_w, y = full_h, z = scale_x, w = scale_y
    ivec4 offset_place;// x = xyoffset_x (12.4), y = xyoffset_y (12.4), z = place_x, w = place_y
    RtLight lights[32];
} u_rt;

// Matches PictureHeader in pcr_between.cpp (zeros outside a picture between)
layout(set = 0, binding = 4, std430) readonly buffer Picture {
    vec4 move[3];
    vec4 mid[3];
    vec4 screen[2];
    vec4 zt;
} u_pic;

layout(set = 0, binding = 5, rgba16f) writeonly uniform image2D u_mul_out;
layout(set = 0, binding = 6, rgba16f) writeonly uniform image2D u_add_out;

layout(push_constant, std430) uniform Push {
    ivec2 half_size;  // half-res ROI size
    ivec2 roi_origin; // full-res ROI top-left in target pixels
    ivec2 roi_size;   // full-res ROI extent in target pixels
    ivec2 xyoffset;   // current draw's XYOFFSET (12.4)
    ivec2 place;      // current draw's surface place (GS pixels)
    uint flags;       // bit 0: between_active, bit 1: is_msaa
    float zscale;
    uint mode;        // 1 = shadows, 2 = shadows + AO
    uint pad0;
} pc;

float ign(ivec2 p, uint seed) {
    vec2 f = vec2(p) + float(seed & 15u) * vec2(5.588238, 17.1319);
    return fract(52.9829189 * fract(dot(f, vec2(0.06711056, 0.00583715))));
}

bool reconstruct_world(ivec2 full_xy, out vec3 wpos, out float view_z, out vec3 cam_world) {
    ivec2 cxy = clamp(full_xy, pc.roi_origin, pc.roi_origin + pc.roi_size - 1);
#ifdef PCR_RT_MS
    float d = texelFetch(u_depth, cxy, 0).r;
#else
    float d = texelFetch(u_depth, cxy, 0).r;
#endif
    if (d <= 1.0e-7) {
        wpos = vec3(0.0);
        view_z = 0.0;
        cam_world = u_rt.cam_pos.xyz;
        return false;
    }
    float gs_z = d / pc.zscale;
    float cz = u_rt.screen_z.x;
    float az = u_rt.screen_z.y;
    float denom_z = gs_z - cz;
    if (denom_z <= 1.0e-3 || abs(az) <= 1.0e-3) {
        wpos = vec3(0.0);
        view_z = 0.0;
        cam_world = u_rt.cam_pos.xyz;
        return false;
    }
    float mz = az / denom_z;
    if (!(mz > 0.5 && mz < 50000.0)) {
        wpos = vec3(0.0);
        view_z = 0.0;
        cam_world = u_rt.cam_pos.xyz;
        return false;
    }

    bool is_ms = (pc.flags & 2u) != 0u;
    vec2 xy_gs = (is_ms ? (vec2(cxy) + 0.5) : vec2(cxy)) / max(vec2(u_rt.target_info.zw), vec2(1.0));
    float X = xy_gs.x - float(pc.place.x) + float(pc.xyoffset.x) / 16.0;
    float Y = xy_gs.y - float(pc.place.y) + float(pc.xyoffset.y) / 16.0;

    vec3 m = vec3(
        (X - u_rt.screen_xy.z) * mz / u_rt.screen_xy.x,
        (Y - u_rt.screen_xy.w) * mz / u_rt.screen_xy.y,
        mz
    );

    vec3 v = m;
    vec3 eye_frame_view = vec3(0.0);
    if ((pc.flags & 1u) != 0u) {
        mat3 r_pic = mat3(
            vec3(1.0 + u_pic.move[0].x, u_pic.move[1].x, u_pic.move[2].x),
            vec3(u_pic.move[0].y, 1.0 + u_pic.move[1].y, u_pic.move[2].y),
            vec3(u_pic.move[0].z, u_pic.move[1].z, 1.0 + u_pic.move[2].z)
        );
        mat3 inv_r = inverse(r_pic);
        vec3 t_pic = vec3(u_pic.move[0].w, u_pic.move[1].w, u_pic.move[2].w);
        v = inv_r * (m - t_pic);
        eye_frame_view = inv_r * (-t_pic);
    }

    wpos = (u_rt.inv_view * vec4(v, 1.0)).xyz;
    cam_world = (u_rt.inv_view * vec4(eye_frame_view, 1.0)).xyz;
    view_z = mz;
    return true;
}

vec3 compute_normal(ivec2 full_xy, vec3 wpos, float z0, vec3 cam_world) {
    vec3 p_l, p_r, p_u, p_d, dummy_cam;
    float z_l, z_r, z_u, z_d;
    bool ok_l = reconstruct_world(full_xy - ivec2(2, 0), p_l, z_l, dummy_cam);
    bool ok_r = reconstruct_world(full_xy + ivec2(2, 0), p_r, z_r, dummy_cam);
    bool ok_u = reconstruct_world(full_xy - ivec2(0, 2), p_u, z_u, dummy_cam);
    bool ok_d = reconstruct_world(full_xy + ivec2(0, 2), p_d, z_d, dummy_cam);

    vec3 dpx = vec3(1.0, 0.0, 0.0);
    if (ok_l && ok_r) {
        dpx = abs(z_r - z0) < abs(z0 - z_l) ? (p_r - wpos) : (wpos - p_l);
    } else if (ok_r) {
        dpx = p_r - wpos;
    } else if (ok_l) {
        dpx = wpos - p_l;
    }

    vec3 dpy = vec3(0.0, 1.0, 0.0);
    if (ok_u && ok_d) {
        dpy = abs(z_d - z0) < abs(z0 - z_u) ? (p_d - wpos) : (wpos - p_u);
    } else if (ok_d) {
        dpy = p_d - wpos;
    } else if (ok_u) {
        dpy = wpos - p_u;
    }

    vec3 n = cross(dpx, dpy);
    float nlen = length(n);
    if (nlen < 1.0e-5) {
        return normalize(cam_world - wpos);
    }
    n /= nlen;
    if (dot(n, cam_world - wpos) < 0.0) {
        n = -n;
    }
    return n;
}

void build_basis(vec3 n, out vec3 t, out vec3 b) {
    vec3 up = abs(n.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
    t = normalize(cross(up, n));
    b = cross(n, t);
}

void main() {
    ivec2 hxy = ivec2(gl_GlobalInvocationID.xy);
    if (hxy.x >= pc.half_size.x || hxy.y >= pc.half_size.y) {
        return;
    }
    ivec2 full_xy = clamp(pc.roi_origin + hxy * 2, pc.roi_origin, pc.roi_origin + pc.roi_size - 1);

    vec3 wpos, cam_world;
    float view_z;
    if (!reconstruct_world(full_xy, wpos, view_z, cam_world)) {
        imageStore(u_mul_out, hxy, vec4(1.0, 1.0, 1.0, 0.0));
        imageStore(u_add_out, hxy, vec4(0.0));
        return;
    }

    vec3 N = compute_normal(full_xy, wpos, view_z, cam_world);
    vec3 V = normalize(cam_world - wpos);
    float near_fade = 1.0 - smoothstep(1800.0, 3600.0, view_z);

    uint nlights = min(u_rt.counts.x, 32u);
    vec3 l_vtx = vec3(0.0);
    vec3 l_rt = vec3(0.0);
    vec3 add_spec = vec3(0.0);
    float min_light_dist = 1.0e9;

    float bias = clamp(view_z * 0.005, 3.0, 16.0);
    vec3 origin = wpos + N * bias;

    for (uint li = 0u; li < nlights; li++) {
        vec4 lp = u_rt.lights[li].pos;
        vec3 to_l = lp.xyz - wpos;
        float d2 = dot(to_l, to_l);
        float r2_norm = d2 * lp.w;
        if (r2_norm >= 1.0) {
            continue;
        }
        float dist = sqrt(max(d2, 1.0e-4));
        min_light_dist = min(min_light_dist, dist);

        vec3 lcol = u_rt.lights[li].col.xyz;
        float u_dist = max(1.0 - sqrt(clamp(r2_norm, 0.0, 1.0)), 0.0);
        float att_vtx = pow(u_dist, 1.65);
        l_vtx += lcol * att_vtx;

        vec3 ldir = to_l / dist;
        float vis = 1.0;
        if (dist > 48.0) {
            float signed_d = dot(N, to_l);
            float wall_lift = (signed_d > -8.0 && signed_d < 22.0)
                ? (22.0 - max(signed_d, 0.0)) * smoothstep(-8.0, 1.0, signed_d)
                : 0.0;
            vec3 lp_ray = lp.xyz + N * wall_lift;

            vec3 lt, lb;
            build_basis(ldir, lt, lb);
            float h0 = ign(hxy, li * 17u);
            float h1 = ign(hxy + ivec2(11, 23), li * 31u);
            float ang = h0 * 6.2831853;
            float rad = 10.0 * sqrt(h1);
            vec3 jitter = (lt * cos(ang) + lb * sin(ang)) * rad;
            float jn = dot(jitter, N);
            if (jn < 0.0) {
                jitter -= N * jn;
            }
            vec3 target = lp_ray + jitter;
            vec3 rvec = target - origin;
            float rdist = length(rvec);
            float t_max = max(rdist - 50.0, 0.0);
            if (t_max > 2.0) {
                rayQueryEXT rq;
                rayQueryInitializeEXT(rq, u_tlas,
                    gl_RayFlagsTerminateOnFirstHitEXT | gl_RayFlagsOpaqueEXT,
                    0xFFu, origin, 1.0, rvec / rdist, t_max);
                while (rayQueryProceedEXT(rq)) {}
                if (rayQueryGetIntersectionTypeEXT(rq, true) != gl_RayQueryCommittedIntersectionNoneEXT) {
                    vis = 0.0;
                }
            }
        }

        float att_rt = pow(u_dist, 1.65);
        float raw_dot = dot(N, ldir);
        float ndl = mix(0.28, 1.0, smoothstep(-0.45, 0.05, raw_dot)) + 0.18 * max(raw_dot, 0.0);
        l_rt += lcol * (att_rt * ndl * mix(0.06, 1.32, vis));

        if (vis > 0.5 && raw_dot > -0.05) {
            vec3 H = normalize(ldir + V);
            float spec = pow(max(dot(N, H), 0.0), 16.0) * att_rt * smoothstep(-0.05, 0.25, raw_dot);
            add_spec += (lcol / 255.0) * (spec * 0.34);
        }
    }

    float ao = 1.0;
    if (pc.mode >= 2u && near_fade > 0.01) {
        vec3 nt, nb;
        build_basis(N, nt, nb);
        float occ_sum = 0.0;
        float ao_bias = clamp(view_z * 0.004, 2.0, 10.0);
        vec3 ao_origin = wpos + N * ao_bias;
        for (uint ai = 0u; ai < 4u; ai++) {
            float u1 = ign(hxy + ivec2(int(ai) * 7, int(ai) * 13), ai * 29u);
            float u2 = ign(hxy + ivec2(19 - int(ai) * 5, 3 + int(ai) * 11), ai * 53u);
            float phi = u1 * 6.2831853;
            float cos_t = sqrt(max(1.0 - u2, 0.0));
            float sin_t = sqrt(max(u2, 0.0));
            vec3 rdir = normalize(nt * (cos(phi) * sin_t) + nb * (sin(phi) * sin_t) + N * cos_t);

            rayQueryEXT rq_ao;
            rayQueryInitializeEXT(rq_ao, u_tlas,
                gl_RayFlagsTerminateOnFirstHitEXT | gl_RayFlagsOpaqueEXT,
                0xFFu, ao_origin, 3.0, rdir, 165.0);
            while (rayQueryProceedEXT(rq_ao)) {}
            if (rayQueryGetIntersectionTypeEXT(rq_ao, true) != gl_RayQueryCommittedIntersectionNoneEXT) {
                float ht = rayQueryGetIntersectionTEXT(rq_ao, true);
                occ_sum += 1.0 - smoothstep(6.0, 165.0, ht);
            }
        }
        float occ_shaped = pow(clamp(occ_sum * 0.25, 0.0, 1.0), 0.85);
        ao = mix(1.0, 0.34, occ_shaped * near_fade);
    }

#ifdef PCR_RT_MS
    vec3 c_fb = texelFetch(u_colour, full_xy, 0).rgb;
#else
    vec3 c_fb = texelFetch(u_colour, full_xy, 0).rgb;
#endif

    vec3 amb = max(u_rt.ambient.rgb, vec3(28.0));
    float fire_sum = l_rt.r + l_rt.g + l_rt.b;
    float fire_weight = smoothstep(0.0, 1.0, fire_sum / (fire_sum + 95.0));

    float vtx_max = max(l_vtx.r, max(l_vtx.g, l_vtx.b));
    float vtx_min = min(l_vtx.r, min(l_vtx.g, l_vtx.b));
    float l_sat = vtx_max > 1.0 ? (vtx_max - vtx_min) / vtx_max : 0.0;
    float fb_max = max(c_fb.r, max(c_fb.g, c_fb.b));
    float fb_min = min(c_fb.r, min(c_fb.g, c_fb.b));
    float fb_sat = fb_max > 0.02 ? (fb_max - fb_min) / fb_max : 0.0;
    float align = vtx_max > 1.0
        ? dot(normalize(c_fb + vec3(1.0e-4)), normalize(l_vtx + vec3(1.0e-4)))
        : 0.0;
    float colored_match = smoothstep(0.10, 0.35, fb_sat) * smoothstep(0.78, 0.94, align);
    float neutral_match = smoothstep(0.08, 0.25, fb_max);
    float light_present = mix(neutral_match, colored_match, smoothstep(0.15, 0.45, l_sat));

    vec3 ch_ratio = clamp((amb + l_rt) / max(amb + l_vtx, vec3(24.0)), vec3(0.20), vec3(1.55));
    vec3 shadow_ratio = mix(vec3(1.0), ch_ratio, mix(0.20, 1.0, light_present));
    vec3 fire_ratio = mix(ch_ratio, shadow_ratio, step(ch_ratio, vec3(1.0)));

    // Neutral dark cave stone in unlit areas; soft warm golden lift near fire with smooth gradient
    vec3 mood = mix(vec3(1.0), mix(vec3(0.78, 0.79, 0.81), vec3(1.04, 1.02, 0.96), fire_weight), near_fade);
    vec3 mul_rgb = fire_ratio * mood * ao;

    float bright = max(max(c_fb.r, c_fb.g), c_fb.b);
    float emissive = smoothstep(0.82, 0.95, bright);
    if (min_light_dist < 42.0) {
        emissive = max(emissive, 1.0 - smoothstep(22.0, 42.0, min_light_dist));
    }
    mul_rgb = mix(mul_rgb, vec3(1.0), emissive);
    add_spec *= (1.0 - emissive);

    imageStore(u_mul_out, hxy, vec4(mul_rgb, view_z));
    imageStore(u_add_out, hxy, vec4(add_spec, 0.0));
}
