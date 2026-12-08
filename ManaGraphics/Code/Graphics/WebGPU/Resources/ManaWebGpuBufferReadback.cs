using ManaGraphics.Code.Graphics.Bindings;
using WebGpuBuffer = ManaGraphics.Code.Graphics.Bindings.Buffer;

namespace ManaGraphics.Code.Graphics.Resources
{
    // Staging ownership transfers here; callbacks and shutdown release it before completing the task.
    internal static unsafe class ManaWebGpuBufferReadback
    {
        // A static native entry point rather than a delegate: iOS's ahead-of-time code cannot call back into one.
        [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
        private static void OnBufferMapped(MapAsyncStatus status, StringView message, void* userdata1, void* userdata2) =>
            ManaWebGpuReadbackRegistry.Complete((nint)userdata1, status, message.ToString());

        // Encodes the copy into the caller's open encoder, so it rides the same submit as the work that fills the buffer.
        public static WebGpuBuffer* EncodeCopyToStaging(
            WebGPU api,
            Device* device,
            CommandEncoder* commandEncoder,
            WebGpuBuffer* sourceBuffer,
            ulong byteSize)
        {
            var stagingBufferDescriptor = new BufferDescriptor
            {
                Usage = BufferUsage.MapRead | BufferUsage.CopyDst,
                Size = byteSize
            };
            var stagingBuffer = api.DeviceCreateBuffer(device, &stagingBufferDescriptor);
            if (stagingBuffer == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU readback staging buffer.");
            }

            api.CommandEncoderCopyBufferToBuffer(commandEncoder, sourceBuffer, 0, stagingBuffer, 0, byteSize);
            return stagingBuffer;
        }

        // Call after QueueSubmit. Retirement runs on the callback pump or shutdown thread, before device release.
        public static Task<byte[]> MapAsync(
            WebGPU api,
            WebGpuBuffer* stagingBuffer,
            ulong byteSize,
            ManaWebGpuReadbackRegistry registry,
            Action? releaseResources = null)
        {
            var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var buffer = (nint)stagingBuffer;
            registry.Register(
                id =>
                {
                    // Fired from InstanceProcessEvents (ManaWebGpuNativeDevice.PumpCallbacks), never inside another call.
                    var callback = new BufferMapCallbackInfo
                    {
                        Mode = CallbackMode.AllowProcessEvents,
                        Callback = &OnBufferMapped,
                        Userdata1 = (void*)id
                    };
                    api.BufferMapAsync((WebGpuBuffer*)buffer, MapMode.Read, 0, (nuint)byteSize, callback);
                },
                (status, message) =>
                {
                    try
                    {
                        byte[] bytes;
                        try
                        {
                            if (status != MapAsyncStatus.Success)
                            {
                                throw new InvalidOperationException($"WebGPU buffer map failed: {status} {message}");
                            }
                            var mapped = api.BufferGetMappedRange((WebGpuBuffer*)buffer, 0, (nuint)byteSize);
                            if (mapped == null)
                            {
                                throw new InvalidOperationException("WebGPU returned a null mapped range.");
                            }
                            bytes = new byte[checked((int)byteSize)];
                            new ReadOnlySpan<byte>(mapped, bytes.Length).CopyTo(bytes);
                        }
                        finally
                        {
                            Release(status == MapAsyncStatus.Success);
                        }
                        tcs.TrySetResult(bytes);
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                },
                failure =>
                {
                    try
                    {
                        Release(unmap: true);
                        if (failure == null)
                        {
                            tcs.TrySetCanceled();
                        }
                        else
                        {
                            tcs.TrySetException(failure);
                        }
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                });
            return tcs.Task;

            void Release(bool unmap)
            {
                try
                {
                    try
                    {
                        if (unmap)
                        {
                            api.BufferUnmap((WebGpuBuffer*)buffer);
                        }
                    }
                    finally
                    {
                        api.BufferRelease((WebGpuBuffer*)buffer);
                    }
                }
                finally
                {
                    releaseResources?.Invoke();
                }
            }
        }
    }
}
