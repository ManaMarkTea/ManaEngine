// ManaRenderer's additions to wgpu-native for OpenXR (PC VR over Link): the raw Vulkan handles an XR session is
// created with, and a wgpu texture over a swapchain image the runtime owns. Built in by Tools/Native/build-wgpu-xr.ps1.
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
    let device = device.as_ref().expect("invalid device");
    if device.id.backend() != wgt::Backend::Vulkan || out.is_null() {
        return 0;
    }
    let handles = device
        .context
        .device_as_hal::<hal::api::Vulkan, _, _>(device.id, |hal_device| {
            hal_device.map(|d| WGPUManaVulkanHandles {
                instance: d.shared_instance().raw_instance().handle().as_raw() as usize as *mut c_void,
                physical_device: d.raw_physical_device().as_raw() as usize as *mut c_void,
                device: d.raw_device().handle().as_raw() as usize as *mut c_void,
                queue: d.raw_queue().as_raw() as usize as *mut c_void,
                queue_family_index: d.queue_family_index(),
                queue_index: d.queue_index(),
            })
        });
    match handles {
        Some(handles) => {
            *out = handles;
            1
        }
        None => 0,
    }
}

/// A texture over `image`, which stays the caller's: dropping the texture never destroys it. The image is taken as
/// uninitialized on first use (a render pass clears it) and as a colour target after.
#[no_mangle]
pub unsafe extern "C" fn wgpuManaDeviceCreateTextureFromVulkanImage(
    device: native::WGPUDevice,
    image: u64,
    descriptor: Option<&native::WGPUTextureDescriptor>,
) -> native::WGPUTexture {
    let device = device.as_ref().expect("invalid device");
    let descriptor = descriptor.expect("invalid descriptor");
    if device.id.backend() != wgt::Backend::Vulkan || image == 0 {
        return std::ptr::null();
    }

    let format = conv::map_texture_format(descriptor.format).expect("invalid texture format");
    let usage = wgt::TextureUsages::from_bits(descriptor.usage).expect("invalid texture usage");
    let desc = wgt::TextureDescriptor {
        label: None,
        size: conv::map_extent3d(&descriptor.size),
        mip_level_count: descriptor.mipLevelCount,
        sample_count: descriptor.sampleCount,
        dimension: conv::map_texture_dimension(descriptor.dimension),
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
        usage: hal::TextureUses::COLOR_TARGET,
        memory_flags: hal::MemoryFlags::empty(),
        view_formats: Vec::new(),
    };
    // A drop guard tells hal the image is not its own to destroy.
    let hal_texture = hal::vulkan::Device::texture_from_raw(
        vk::Image::from_raw(image),
        &hal_desc,
        Some(Box::new(())),
    );
    let (texture_id, error) = device.context.create_texture_from_hal::<hal::api::Vulkan>(
        hal_texture,
        device.id,
        &desc,
        (),
    );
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

/// The Vulkan physical device under `adapter` (0 when it is not Vulkan): which GPU the headset must be on.
#[no_mangle]
pub unsafe extern "C" fn wgpuManaAdapterGetVulkanPhysicalDevice(adapter: native::WGPUAdapter) -> u64 {
    let adapter = adapter.as_ref().expect("invalid adapter");
    if adapter.id.backend() != wgt::Backend::Vulkan {
        return 0;
    }
    adapter
        .context
        .adapter_as_hal::<hal::api::Vulkan, _, _>(adapter.id, |hal_adapter| {
            hal_adapter.map(|a| a.raw_physical_device().as_raw())
        })
        .unwrap_or(0)
}
