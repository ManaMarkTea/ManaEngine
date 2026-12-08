// ManaRenderer's additions to wgpu-native for OpenXR (PC VR over Link): the raw Vulkan handles an XR session is
// created with, and a wgpu texture over a swapchain image the runtime owns. Built in by Tools/Native/build-wgpu.ps1.
use crate::{conv, native, TextureData, WGPUDeviceImpl, WGPUTextureImpl};
use ash::vk::{self, Handle};
use std::{os::raw::c_void, sync::Arc};

#[repr(C)]
pub struct WGPUManaVulkanHandles {
    pub instance: *mut c_void,
    pub physical_device: *mut c_void,
    pub device: *mut c_void,
    pub queue: *mut c_void,
    pub queue_family_index: u32,
    pub queue_index: u32,
}

/// Fills `out` and returns 1 when the device runs on Vulkan; 0 otherwise.
#[no_mangle]
pub unsafe extern "C" fn wgpuManaDeviceGetVulkanHandles(
    device: native::WGPUDevice,
    out: *mut WGPUManaVulkanHandles,
) -> native::WGPUBool {
    let device: &WGPUDeviceImpl = device.as_ref().expect("invalid device");
    if out.is_null() {
        return 0;
    }
    let Some(d) = device.context.device_as_hal::<hal::api::Vulkan>(device.id) else {
        return 0;
    };
    *out = WGPUManaVulkanHandles {
        instance: d.shared_instance().raw_instance().handle().as_raw() as usize as *mut c_void,
        physical_device: d.raw_physical_device().as_raw() as usize as *mut c_void,
        device: d.raw_device().handle().as_raw() as usize as *mut c_void,
        queue: d.raw_queue().as_raw() as usize as *mut c_void,
        queue_family_index: d.queue_family_index(),
        queue_index: d.queue_index(),
    };
    1
}

/// A texture over `image`, which stays the caller's: wgpu never frees its memory or destroys it. The image is taken as
/// uninitialized on first use (a render pass clears it) and as a colour target after.
#[no_mangle]
pub unsafe extern "C" fn wgpuManaDeviceCreateTextureFromVulkanImage(
    device: native::WGPUDevice,
    image: u64,
    descriptor: Option<&native::WGPUTextureDescriptor>,
) -> native::WGPUTexture {
    let device: &WGPUDeviceImpl = device.as_ref().expect("invalid device");
    let descriptor = descriptor.expect("invalid descriptor");
    if image == 0 {
        return std::ptr::null();
    }

    let format = conv::map_texture_format(descriptor.format).expect("invalid texture format");
    let usage: wgt::TextureUsages = conv::from_u64_bits(descriptor.usage).expect("invalid texture usage");
    let desc = wgt::TextureDescriptor {
        label: None,
        size: conv::map_extent3d(&descriptor.size),
        mip_level_count: descriptor.mipLevelCount,
        sample_count: descriptor.sampleCount,
        dimension: conv::map_texture_dimension(descriptor.dimension).unwrap_or(wgt::TextureDimension::D2),
        format,
        usage,
        view_formats: Vec::new(),
    };
    let hal_desc = hal::TextureDescriptor {
        label: None,
        size: desc.size,
        mip_level_count: desc.mip_level_count,
        sample_count: desc.sample_count,
        dimension: desc.dimension,
        format,
        usage: wgt::TextureUses::COLOR_TARGET,
        memory_flags: hal::MemoryFlags::empty(),
        view_formats: Vec::new(),
    };
    let hal_texture = {
        let Some(hal_device) = device.context.device_as_hal::<hal::api::Vulkan>(device.id) else {
            return std::ptr::null();
        };
        // External memory and a no-op drop callback: the runtime owns both the image and its memory.
        hal_device.texture_from_raw(
            vk::Image::from_raw(image),
            &hal_desc,
            Some(Box::new(|| {})),
            hal::vulkan::TextureMemory::External,
        )
    };
    let (texture_id, error) =
        device
            .context
            .create_texture_from_hal(Box::new(hal_texture), device.id, &desc, None);
    if let Some(cause) = error {
        log::error!("wgpuManaDeviceCreateTextureFromVulkanImage: {cause}");
        return std::ptr::null();
    }

    Arc::into_raw(Arc::new(WGPUTextureImpl {
        context: device.context.clone(),
        id: texture_id,
        error_sink: device.error_sink.clone(),
        surface_id: None,
        has_surface_presented: Arc::default(),
        data: TextureData {
            usage: descriptor.usage,
            dimension: descriptor.dimension,
            size: descriptor.size,
            format: descriptor.format,
            mip_level_count: descriptor.mipLevelCount,
            sample_count: descriptor.sampleCount,
        },
    }))
}
