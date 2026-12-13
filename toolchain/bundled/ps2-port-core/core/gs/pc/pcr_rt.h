// Decoupled hardware ray-query scene management (BLAS cache, hashed TLAS, light/camera UBO ring).
#pragma once

#include <cstddef>
#include <cstdint>
#include <memory>
#include <unordered_map>
#include <vector>

#include "buffer.hpp"
#include "command_buffer.hpp"
#include "device.hpp"
#include "rtas.hpp"
#include "../../render/render_internal.hpp"

extern "C" {
#include "port/render.h"
}

namespace pcr {

struct RtPassRef {
    Vulkan::RTASHandle tlas;
    Vulkan::BufferHandle ubo;
    uint32_t ubo_offset = 0;
    uint32_t ubo_size = 0;
    uint32_t mode = 0;

    bool valid() const {
        return bool(tlas) && bool(ubo) && ubo_size > 0 && mode > 0;
    }
};

class RtScene {
public:
    explicit RtScene(Vulkan::Device &device);
    ~RtScene();
    RtScene(const RtScene &) = delete;
    RtScene &operator=(const RtScene &) = delete;

    bool supported() const { return supported_; }

    void begin_frame();
    void add_instance(const std::shared_ptr<const RdMeshData> &mesh, const float model[16]);

    RtPassRef prepare(Vulkan::CommandBuffer &cmd, const RdRtFrame &frame,
                      int32_t full_w, int32_t full_h, int32_t scale_x, int32_t scale_y,
                      int32_t xyoff_x, int32_t xyoff_y, int32_t place_x, int32_t place_y,
                      uint32_t mode);

private:
    enum class BlasState : uint8_t { Pending, Built, Empty };

    struct BlasEntry {
        std::weak_ptr<const RdMeshData> owner;
        Vulkan::RTASHandle blas;
        uint32_t visit_gen = 0;
        BlasState state = BlasState::Pending;
    };

    struct PendingInstance {
        std::shared_ptr<BlasEntry> entry;
        float model[16] = {};
    };

    std::shared_ptr<BlasEntry> get_or_create_blas(const std::shared_ptr<const RdMeshData> &mesh);
    bool build_pending_blases(Vulkan::CommandBuffer &cmd);

    static constexpr size_t RT_BUILD_RING_SLOTS = 8;

    Vulkan::Device &device_;
    bool supported_ = false;
    std::unordered_map<const RdMeshData *, std::shared_ptr<BlasEntry>> blas_cache_;
    std::vector<PendingInstance> instances_;

    Vulkan::RTASHandle cached_tlas_;
    uint64_t cached_tlas_hash_ = 0;
    size_t cached_inst_count_ = 0;

    Vulkan::BufferHandle ring_buf_;
    uint32_t ring_slot_ = 0;
    Vulkan::BufferHandle build_buf_ring_[RT_BUILD_RING_SLOTS];
    uint32_t build_buf_slot_ = 0;
    uint32_t build_visit_gen_ = 0;
};

} // namespace pcr
