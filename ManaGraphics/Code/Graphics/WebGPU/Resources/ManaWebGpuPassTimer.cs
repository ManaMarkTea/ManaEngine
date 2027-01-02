using System.Buffers.Binary;
using System.Runtime.InteropServices;
using ManaCore.Diagnostics;
using ManaGraphics.Code.Graphics.Bindings;
using WebGpuBuffer = ManaGraphics.Code.Graphics.Bindings.Buffer;

namespace ManaGraphics.Code.Graphics.Resources
{
    /// <summary>
    /// How long the GPU spends in each pass, for <see cref="ManaProfileCapture"/>. Each pass writes the time it starts and
    /// ends; the frame's times are copied out as it is submitted and read when the GPU is done with them. Works only while
    /// a capture is recording, and names the pass for the draw counts even where the GPU cannot be timed.
    /// </summary>
    internal sealed unsafe class ManaWebGpuPassTimer(WebGPU api, ManaWebGpuNativeDevice native, ManaWebGpuReadbackRegistry readbacks) : IDisposable
    {
        /// <summary>Passes timed in one frame; any past it go untimed.</summary>
        private const int MaxPasses = 96;
        private const ulong ByteSize = MaxPasses * 2 * sizeof(ulong);

        private readonly List<string> _names = [];
        private QuerySet* _queries;
        private WebGpuBuffer* _resolved;
        private WebGpuBuffer* _staging;
        private PassTimestampWrites* _writes;
        private double _msPerTick;

        /// <summary>Times the render pass this descriptor begins, under <paramref name="name"/>; passes of one name are summed.</summary>
        public void Time(string name, RenderPassDescriptor* descriptor)
        {
            if (ManaProfileCapture.Recording)
            {
                descriptor->TimestampWrites = Next(name);
            }
        }

        public void Time(string name, ComputePassDescriptor* descriptor)
        {
            if (ManaProfileCapture.Recording)
            {
                descriptor->TimestampWrites = Next(name);
            }
        }

        private PassTimestampWrites* Next(string name)
        {
            ManaProfileCapture.EnterPass(name);
            if (!native.SupportsTimestamps || _names.Count >= MaxPasses)
            {
                return null;
            }
            if (_queries == null)
            {
                var queries = new QuerySetDescriptor { Type = QueryType.Timestamp, Count = MaxPasses * 2 };
                _queries = api.DeviceCreateQuerySet(native.Device, &queries);
                var buffer = new BufferDescriptor { Usage = BufferUsage.QueryResolve | BufferUsage.CopySrc, Size = ByteSize };
                _resolved = api.DeviceCreateBuffer(native.Device, &buffer);
                _writes = (PassTimestampWrites*)NativeMemory.AllocZeroed(MaxPasses, (nuint)sizeof(PassTimestampWrites));
#if !MANA_BROWSER
                _msPerTick = api.QueueGetTimestampPeriod(native.Queue) / 1_000_000.0;
#endif
            }
            var index = (uint)_names.Count;
            _names.Add(name);
            _writes[index] = new PassTimestampWrites { QuerySet = _queries, BeginningOfPassWriteIndex = index * 2, EndOfPassWriteIndex = index * 2 + 1 };
            return &_writes[index];
        }

        /// <summary>Copies the frame's times out; call with every pass ended, before the encoder is finished.</summary>
        public void Resolve(CommandEncoder* encoder)
        {
            if (_names.Count == 0)
            {
                return;
            }
            api.CommandEncoderResolveQuerySet(encoder, _queries, 0, (uint)_names.Count * 2, _resolved, 0);
            _staging = ManaWebGpuBufferReadback.EncodeCopyToStaging(api, native.Device, encoder, _resolved, ByteSize);
        }

        /// <summary>Asks for the times back; call once the frame is submitted.</summary>
        public void Submitted()
        {
            if (_staging == null)
            {
                return;
            }
            var names = _names.ToArray();
            _names.Clear();
            var staging = _staging;
            _staging = null;
            var msPerTick = _msPerTick;
            ManaWebGpuBufferReadback.MapAsync(api, staging, ByteSize, readbacks).ContinueWith(read =>
            {
                if (read.IsCompletedSuccessfully)
                {
                    ManaProfileCapture.AddGpuFrame(Read(names, read.Result, msPerTick));
                }
            }, TaskScheduler.Default);
        }

        /// <summary>A frame that is never submitted: forget its passes.</summary>
        public void Abandon()
        {
            _names.Clear();
            if (_staging != null)
            {
                api.BufferRelease(_staging);
                _staging = null;
            }
        }

        // No frame takes this long: AMD's Vulkan driver now and then leaves a stray number for a time, and one of them
        // drowned a whole profile. Such a frame is left out.
        private const double LongestMs = 2000.0;

        // A pass the GPU skipped leaves zeros, or an end before its start.
        private static List<(string, double, double)> Read(string[] names, byte[] bytes, double msPerTick)
        {
            var passes = new List<(string, double, double)>(names.Length);
            var origin = ulong.MaxValue;
            for (var i = 0; i < names.Length; i++)
            {
                var start = Tick(bytes, i * 2);
                if (start != 0)
                {
                    origin = Math.Min(origin, start);
                }
            }
            for (var i = 0; i < names.Length; i++)
            {
                var start = Tick(bytes, i * 2);
                var end = Tick(bytes, i * 2 + 1);
                if (start != 0 && end >= start)
                {
                    var ended = (end - origin) * msPerTick;
                    if (ended > LongestMs)
                    {
                        return [];
                    }
                    passes.Add((names[i], (start - origin) * msPerTick, ended));
                }
            }
            return passes;
        }

        private static ulong Tick(byte[] bytes, int index) =>
            BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(index * sizeof(ulong)));

        public void Dispose()
        {
            Abandon();
            if (_queries != null)
            {
                api.QuerySetRelease(_queries);
                _queries = null;
            }
            if (_resolved != null)
            {
                api.BufferRelease(_resolved);
                _resolved = null;
            }
            NativeMemory.Free(_writes);
            _writes = null;
        }
    }
}
