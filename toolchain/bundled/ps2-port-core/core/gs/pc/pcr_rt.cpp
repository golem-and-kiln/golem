// Decoupled hardware ray-query scene management (BLAS cache, hashed TLAS, light/camera UBO ring).
#include "pcr_rt.h"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstring>

using namespace Vulkan;

namespace pcr {

namespace {

constexpr uint32_t RT_RING_SLOTS = 256;
constexpr uint32_t RT_RING_STRIDE = 2048;
constexpr size_t RT_MAX_BLAS_CACHE = 16384;

struct RtGpuLight {
    float pos[4];
    float col[4];
    int32_t meta[4];
};

// Matches RtFrame in port/gs/pc/shaders/pcr_rt_shadows.h (std430)
struct RtGpuFrame {
    float inv_view[16];
    float cam_pos[4];
    float screen_xy[4];
    float screen_z[4];
    float ambient[4];
    uint32_t counts[4];
    int32_t target_info[4];
    int32_t offset_place[4];
    RtGpuLight lights[RD_MAX_RT_LIGHTS];
};
static_assert(sizeof(RtGpuFrame) == 1712, "RtGpuFrame must match pcr_rt_shadows.h RtFrame");
static_assert(sizeof(RtGpuFrame) <= RT_RING_STRIDE, "RtGpuFrame exceeds RT ring slot stride");

void fnv1a_bytes(uint64_t &h, const void *data, size_t size) {
    const auto *p = static_cast<const uint8_t *>(data);
    for (size_t i = 0; i < size; i++) {
        h ^= p[i];
        h *= 1099511628211ull;
    }
}

bool invert_mat4(const float m[16], float out[16]) {
    float inv[16];
    inv[0] = m[5] * m[10] * m[15] - m[5] * m[11] * m[14] - m[9] * m[6] * m[15] +
             m[9] * m[7] * m[14] + m[13] * m[6] * m[11] - m[13] * m[7] * m[10];
    inv[4] = -m[4] * m[10] * m[15] + m[4] * m[11] * m[14] + m[8] * m[6] * m[15] -
             m[8] * m[7] * m[14] - m[12] * m[6] * m[11] + m[12] * m[7] * m[10];
    inv[8] = m[4] * m[9] * m[15] - m[4] * m[11] * m[13] - m[8] * m[5] * m[15] +
             m[8] * m[7] * m[13] + m[12] * m[5] * m[11] - m[12] * m[7] * m[9];
    inv[12] = -m[4] * m[9] * m[14] + m[4] * m[10] * m[13] + m[8] * m[5] * m[14] -
              m[8] * m[6] * m[13] - m[12] * m[5] * m[10] + m[12] * m[6] * m[9];

    inv[1] = -m[1] * m[10] * m[15] + m[1] * m[11] * m[14] + m[9] * m[2] * m[15] -
             m[9] * m[3] * m[14] - m[13] * m[2] * m[11] + m[13] * m[3] * m[10];
    inv[5] = m[0] * m[10] * m[15] - m[0] * m[11] * m[14] - m[8] * m[2] * m[15] +
             m[8] * m[3] * m[14] + m[12] * m[2] * m[11] - m[12] * m[3] * m[10];
    inv[9] = -m[0] * m[9] * m[15] + m[0] * m[11] * m[13] + m[8] * m[1] * m[15] -
             m[8] * m[3] * m[13] - m[12] * m[1] * m[11] + m[12] * m[3] * m[9];
    inv[13] = m[0] * m[9] * m[14] - m[0] * m[10] * m[13] - m[8] * m[1] * m[14] +
              m[8] * m[2] * m[13] + m[12] * m[1] * m[10] - m[12] * m[2] * m[9];

    inv[2] = m[1] * m[6] * m[15] - m[1] * m[7] * m[14] - m[5] * m[2] * m[15] +
             m[5] * m[3] * m[14] + m[13] * m[2] * m[7] - m[13] * m[3] * m[6];
    inv[6] = -m[0] * m[6] * m[15] + m[0] * m[7] * m[14] + m[4] * m[2] * m[15] -
             m[4] * m[3] * m[14] - m[12] * m[2] * m[7] + m[12] * m[3] * m[6];
    inv[10] = m[0] * m[5] * m[15] - m[0] * m[7] * m[13] - m[4] * m[1] * m[15] +
              m[4] * m[3] * m[13] + m[12] * m[1] * m[7] - m[12] * m[3] * m[5];
    inv[14] = -m[0] * m[5] * m[14] + m[0] * m[6] * m[13] + m[4] * m[1] * m[14] -
              m[4] * m[2] * m[13] - m[12] * m[1] * m[6] + m[12] * m[2] * m[5];

    inv[3] = -m[1] * m[6] * m[11] + m[1] * m[7] * m[10] + m[5] * m[2] * m[11] -
             m[5] * m[3] * m[10] - m[9] * m[2] * m[7] + m[9] * m[3] * m[6];
    inv[7] = m[0] * m[6] * m[11] - m[0] * m[7] * m[10] - m[4] * m[2] * m[11] +
             m[4] * m[3] * m[10] + m[8] * m[2] * m[7] - m[8] * m[3] * m[6];
    inv[11] = -m[0] * m[5] * m[11] + m[0] * m[7] * m[9] + m[4] * m[1] * m[11] -
              m[4] * m[3] * m[9] - m[8] * m[1] * m[7] + m[8] * m[3] * m[5];
    inv[15] = m[0] * m[5] * m[10] - m[0] * m[6] * m[9] - m[4] * m[1] * m[10] +
              m[4] * m[2] * m[9] + m[8] * m[1] * m[6] - m[8] * m[2] * m[5];

    float det = m[0] * inv[0] + m[1] * inv[4] + m[2] * inv[8] + m[3] * inv[12];
    if (!(std::fabs(det) > 1.0e-12f)) {
        std::memset(out, 0, sizeof(float) * 16);
        out[0] = out[5] = out[10] = out[15] = 1.0f;
        return false;
    }
    float inv_det = 1.0f / det;
    for (int i = 0; i < 16; i++) {
        out[i] = inv[i] * inv_det;
    }
    return true;
}

} // namespace

RtScene::RtScene(Device &device) : device_(device) {
    const auto &f = device_.get_device_features();
    supported_ = f.rtas_features.accelerationStructure != VK_FALSE &&
                 f.ray_query_features.rayQuery != VK_FALSE &&
                 f.vk12_features.bufferDeviceAddress != VK_FALSE;
    if (supported_) {
        BufferCreateInfo info = {};
        info.domain = BufferDomain::Host;
        info.size = VkDeviceSize(RT_RING_SLOTS) * RT_RING_STRIDE;
        info.usage = VK_BUFFER_USAGE_STORAGE_BUFFER_BIT;
        ring_buf_ = device_.create_buffer(info, nullptr);
        if (!ring_buf_) {
            supported_ = false;
        }
    }
}

RtScene::~RtScene() = default;

void RtScene::begin_frame() {
    instances_.clear();
    if (blas_cache_.size() >= RT_MAX_BLAS_CACHE) {
        for (auto it = blas_cache_.begin(); it != blas_cache_.end();) {
            if (it->second->owner.expired()) {
                it = blas_cache_.erase(it);
            } else {
                ++it;
            }
        }
        if (blas_cache_.size() >= RT_MAX_BLAS_CACHE) {
            blas_cache_.clear();
            cached_tlas_.reset();
            cached_tlas_hash_ = 0;
            cached_inst_count_ = 0;
        }
    }
}

std::shared_ptr<RtScene::BlasEntry> RtScene::get_or_create_blas(const std::shared_ptr<const RdMeshData> &mesh) {
    if (!mesh || mesh->format != RD_VF_PACKED16) {
        return nullptr;
    }
    const RdMeshData *key = mesh.get();
    auto it = blas_cache_.find(key);
    if (it != blas_cache_.end()) {
        if (!it->second->owner.expired()) {
            return it->second;
        }
        blas_cache_.erase(it);
    }

    auto entry = std::make_shared<BlasEntry>();
    entry->owner = mesh;
    entry->state = mesh->vertices.size() < 16 ? BlasState::Empty : BlasState::Pending;
    blas_cache_.emplace(key, entry);
    return entry;
}

void RtScene::add_instance(const std::shared_ptr<const RdMeshData> &mesh, const float model[16]) {
    if (!supported_ || !mesh || !model) {
        return;
    }
    std::shared_ptr<BlasEntry> entry = get_or_create_blas(mesh);
    if (!entry || entry->state == BlasState::Empty) {
        return;
    }
    PendingInstance inst;
    inst.entry = std::move(entry);
    std::memcpy(inst.model, model, sizeof(inst.model));
    instances_.push_back(std::move(inst));
}

bool RtScene::build_pending_blases(CommandBuffer &cmd) {
    constexpr size_t MAX_BLAS_PER_FRAME = 24;
    constexpr size_t MAX_TRIS_PER_FRAME = 16384;

    if (++build_visit_gen_ == 0) {
        build_visit_gen_ = 1;
    }

    struct BuildItem {
        BlasEntry *entry;
        size_t v_off;
        size_t i_off;
        uint32_t num_vertices;
        uint32_t num_primitives;
    };

    std::vector<BuildItem> todo;
    todo.reserve(MAX_BLAS_PER_FRAME);
    std::vector<uint8_t> staging_bytes;
    std::vector<uint32_t> indices;
    std::vector<float> positions;
    size_t total_tris = 0;

    for (const PendingInstance &inst : instances_) {
        BlasEntry *e = inst.entry.get();
        if (!e || e->state != BlasState::Pending || e->visit_gen == build_visit_gen_) {
            continue;
        }
        e->visit_gen = build_visit_gen_;

        auto mesh = e->owner.lock();
        if (!mesh || mesh->format != RD_VF_PACKED16) {
            e->state = BlasState::Empty;
            continue;
        }
        const size_t total_verts = mesh->vertices.size() / 16;
        if (total_verts == 0) {
            e->state = BlasState::Empty;
            continue;
        }

        indices.clear();
        for (const RdBatch &b : mesh->batches) {
            // Only opaque triangles (ABE == 0) with visible alpha cast shadows into the BLAS.
            if (b.triangles.size() < 3) {
                continue;
            }
            if (((b.tag[0] >> 47) & (1u << 6)) != 0 || b.alpha_hi < 0x40) {
                continue;
            }
            const uint32_t base_v = b.first;
            const size_t ntris = b.triangles.size() / 3;
            for (size_t t = 0; t < ntris; t++) {
                const uint32_t i0 = base_v + b.triangles[t * 3 + 0];
                const uint32_t i1 = base_v + b.triangles[t * 3 + 1];
                const uint32_t i2 = base_v + b.triangles[t * 3 + 2];
                if (i0 < total_verts && i1 < total_verts && i2 < total_verts) {
                    indices.push_back(i0);
                    indices.push_back(i1);
                    indices.push_back(i2);
                }
            }
        }

        if (indices.empty()) {
            e->state = BlasState::Empty;
            continue;
        }

        positions.resize(total_verts * 3);
        for (size_t v = 0; v < total_verts; v++) {
            positions[v * 3 + 0] = float(mesh->vertices[v * 16 + 0]);
            positions[v * 3 + 1] = float(mesh->vertices[v * 16 + 1]);
            positions[v * 3 + 2] = float(mesh->vertices[v * 16 + 2]);
        }

        const size_t v_bytes = positions.size() * sizeof(float);
        const size_t i_bytes = indices.size() * sizeof(uint32_t);
        const size_t v_off = (staging_bytes.size() + 15u) & ~size_t(15u);
        const size_t i_off = (v_off + v_bytes + 15u) & ~size_t(15u);
        staging_bytes.resize(i_off + i_bytes);
        std::memcpy(staging_bytes.data() + v_off, positions.data(), v_bytes);
        std::memcpy(staging_bytes.data() + i_off, indices.data(), i_bytes);

        const size_t prims = indices.size() / 3;
        todo.push_back({e, v_off, i_off, uint32_t(total_verts), uint32_t(prims)});
        total_tris += prims;
        if (todo.size() >= MAX_BLAS_PER_FRAME || total_tris >= MAX_TRIS_PER_FRAME) {
            break;
        }
    }

    if (todo.empty()) {
        return false;
    }

    BufferCreateInfo binfo = {};
    binfo.domain = BufferDomain::LinkedDeviceHost;
    binfo.size = staging_bytes.size();
    binfo.usage = VK_BUFFER_USAGE_ACCELERATION_STRUCTURE_BUILD_INPUT_READ_ONLY_BIT_KHR |
                  VK_BUFFER_USAGE_SHADER_DEVICE_ADDRESS_BIT;
    BufferHandle build_buf = device_.create_buffer(binfo, staging_bytes.data());
    if (!build_buf) {
        binfo.domain = BufferDomain::Host;
        build_buf = device_.create_buffer(binfo, staging_bytes.data());
    }
    if (!build_buf) {
        return false;
    }
    build_buf_ring_[build_buf_slot_++ % RT_BUILD_RING_SLOTS] = build_buf;
    const VkDeviceAddress base_bda = build_buf->get_device_address();

    std::vector<BottomRTASGeometry> geoms(todo.size());
    std::vector<BottomRTASCreateInfo> infos(todo.size());
    for (size_t i = 0; i < todo.size(); i++) {
        BottomRTASGeometry &g = geoms[i];
        g.format = VK_FORMAT_R32G32B32_SFLOAT;
        g.vbo = base_bda + todo[i].v_off;
        g.num_vertices = todo[i].num_vertices;
        g.stride = 3 * sizeof(float);
        g.ibo = base_bda + todo[i].i_off;
        g.index_type = VK_INDEX_TYPE_UINT32;
        g.num_primitives = todo[i].num_primitives;
        g.transform = 0;

        infos[i].mode = BLASMode::Skinned;
        infos[i].geometries = &geoms[i];
        infos[i].count = 1;
    }

    cmd.begin_rtas_batch();
    for (size_t i = 0; i < todo.size(); i++) {
        todo[i].entry->blas = device_.create_rtas(infos[i], &cmd, nullptr);
        todo[i].entry->state = todo[i].entry->blas ? BlasState::Built : BlasState::Empty;
    }
    cmd.end_rtas_batch();

    cmd.barrier(VK_PIPELINE_STAGE_2_ACCELERATION_STRUCTURE_BUILD_BIT_KHR,
                VK_ACCESS_2_ACCELERATION_STRUCTURE_WRITE_BIT_KHR,
                VK_PIPELINE_STAGE_2_ACCELERATION_STRUCTURE_BUILD_BIT_KHR,
                VK_ACCESS_2_ACCELERATION_STRUCTURE_READ_BIT_KHR);
    return true;
}

RtPassRef RtScene::prepare(CommandBuffer &cmd, const RdRtFrame &frame,
                           int32_t full_w, int32_t full_h, int32_t scale_x, int32_t scale_y,
                           int32_t xyoff_x, int32_t xyoff_y, int32_t place_x, int32_t place_y,
                           uint32_t mode) {
    if (!supported_ || mode == 0 || instances_.empty() || !ring_buf_) {
        return {};
    }

    const bool built_blas = build_pending_blases(cmd);

    std::vector<VkAccelerationStructureInstanceKHR> vk_insts;
    vk_insts.reserve(instances_.size());
    uint64_t hash = 14695981039346656037ull;

    for (const PendingInstance &src : instances_) {
        if (!src.entry || src.entry->state != BlasState::Built || !src.entry->blas) {
            continue;
        }
        VkAccelerationStructureInstanceKHR dst = {};
        // RdDraw::model is column-major (m[c*4 + r]); VkTransformMatrixKHR is row-major 3x4.
        for (int r = 0; r < 3; r++) {
            for (int c = 0; c < 4; c++) {
                dst.transform.matrix[r][c] = src.model[c * 4 + r];
            }
        }
        dst.instanceCustomIndex = 0;
        dst.mask = 0xFF;
        dst.instanceShaderBindingTableRecordOffset = 0;
        dst.flags = VK_GEOMETRY_INSTANCE_TRIANGLE_FACING_CULL_DISABLE_BIT_KHR |
                    VK_GEOMETRY_INSTANCE_FORCE_OPAQUE_BIT_KHR;
        dst.accelerationStructureReference = src.entry->blas->get_device_address();
        fnv1a_bytes(hash, &dst.accelerationStructureReference, sizeof(dst.accelerationStructureReference));
        fnv1a_bytes(hash, &dst.transform, sizeof(dst.transform));
        vk_insts.push_back(dst);
    }

    if (vk_insts.empty()) {
        return {};
    }

    if (!cached_tlas_ || built_blas || hash != cached_tlas_hash_ || vk_insts.size() != cached_inst_count_) {
        std::vector<RTASInstance> rtas_insts(vk_insts.size());
        for (size_t i = 0; i < vk_insts.size(); i++) {
            rtas_insts[i].instance = &vk_insts[i];
            rtas_insts[i].bda = 0;
        }
        TopRTASCreateInfo tci = {};
        tci.instances = rtas_insts.data();
        tci.count = rtas_insts.size();
        cmd.begin_rtas_batch();
        cached_tlas_ = device_.create_rtas(tci, &cmd);
        cmd.end_rtas_batch();
        if (!cached_tlas_) {
            cached_tlas_hash_ = 0;
            cached_inst_count_ = 0;
            return {};
        }
        cmd.barrier(VK_PIPELINE_STAGE_2_ACCELERATION_STRUCTURE_BUILD_BIT_KHR,
                    VK_ACCESS_2_ACCELERATION_STRUCTURE_WRITE_BIT_KHR,
                    VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT,
                    VK_ACCESS_2_ACCELERATION_STRUCTURE_READ_BIT_KHR | VK_ACCESS_2_SHADER_READ_BIT);
        cached_tlas_hash_ = hash;
        cached_inst_count_ = vk_insts.size();
    }

    RtGpuFrame gpu = {};
    invert_mat4(&frame.view[0][0], gpu.inv_view);
    gpu.cam_pos[0] = gpu.inv_view[12];
    gpu.cam_pos[1] = gpu.inv_view[13];
    gpu.cam_pos[2] = gpu.inv_view[14];
    gpu.cam_pos[3] = 1.0f;

    gpu.screen_xy[0] = frame.screen[0][0];
    gpu.screen_xy[1] = frame.screen[1][1];
    gpu.screen_xy[2] = frame.screen[2][0];
    gpu.screen_xy[3] = frame.screen[2][1];
    gpu.screen_z[0] = frame.screen[2][2];
    gpu.screen_z[1] = frame.screen[3][2];

    std::memcpy(gpu.ambient, frame.ambient, sizeof(gpu.ambient));
    const uint32_t light_count = std::min<uint32_t>(frame.light_count, RD_MAX_RT_LIGHTS);
    gpu.counts[0] = light_count;
    gpu.counts[1] = mode;
    gpu.target_info[0] = full_w;
    gpu.target_info[1] = full_h;
    gpu.target_info[2] = scale_x;
    gpu.target_info[3] = scale_y;
    gpu.offset_place[0] = xyoff_x;
    gpu.offset_place[1] = xyoff_y;
    gpu.offset_place[2] = place_x;
    gpu.offset_place[3] = place_y;

    for (uint32_t i = 0; i < light_count; i++) {
        std::memcpy(gpu.lights[i].pos, frame.lights[i].pos, sizeof(gpu.lights[i].pos));
        std::memcpy(gpu.lights[i].col, frame.lights[i].col, sizeof(gpu.lights[i].col));
        std::memcpy(gpu.lights[i].meta, frame.lights[i].meta, sizeof(gpu.lights[i].meta));
    }

    const uint32_t slot = ring_slot_ % RT_RING_SLOTS;
    ring_slot_++;
    const uint32_t offset = slot * RT_RING_STRIDE;

    auto *mapped = static_cast<uint8_t *>(device_.map_host_buffer(*ring_buf_, MEMORY_ACCESS_WRITE_BIT));
    if (!mapped) {
        return {};
    }
    std::memcpy(mapped + offset, &gpu, sizeof(gpu));
    device_.unmap_host_buffer(*ring_buf_, MEMORY_ACCESS_WRITE_BIT);

    RtPassRef ref;
    ref.tlas = cached_tlas_;
    ref.ubo = ring_buf_;
    ref.ubo_offset = offset;
    ref.ubo_size = sizeof(RtGpuFrame);
    ref.mode = mode;
    return ref;
}

} // namespace pcr
