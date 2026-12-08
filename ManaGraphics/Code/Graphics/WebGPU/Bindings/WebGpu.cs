using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace ManaGraphics.Code.Graphics.Bindings
{
    /// <summary>WGPUBool: a 32-bit truth value, read and written as a bool.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct Bool32
    {
        public readonly uint Value;

        public Bool32(bool value)
        {
            Value = 0;
            if (value)
            {
                Value = 1;
            }
        }

        public static implicit operator bool(Bool32 value) => value.Value != 0;
        public static implicit operator Bool32(bool value) => new(value);
        public override string ToString() => (Value != 0).ToString();
    }

    public static class OptionalBools
    {
        public static OptionalBool From(bool value)
        {
            if (value)
            {
                return OptionalBool.True;
            }
            return OptionalBool.False;
        }
    }

    public partial struct Color
    {
        public Color(double r, double g, double b, double a)
        {
            R = r;
            G = g;
            B = b;
            A = a;
        }
    }

    public partial struct Extent3D
    {
        public Extent3D(uint width, uint height, uint depthOrArrayLayers)
        {
            Width = width;
            Height = height;
            DepthOrArrayLayers = depthOrArrayLayers;
        }
    }

    public partial struct Origin3D
    {
        public Origin3D(uint x, uint y, uint z)
        {
            X = x;
            Y = y;
            Z = z;
        }
    }

    public unsafe partial struct StringView
    {
        /// <summary>WGPU_STRLEN: the length of a string that ends at its NUL.</summary>
        public static readonly nuint NullTerminated = nuint.MaxValue;

        /// <summary>A NUL-terminated UTF-8 string, or (null) no string at all.</summary>
        public StringView(byte* text)
        {
            Data = text;
            Length = NullTerminated;
        }

        public static implicit operator StringView(byte* text) => new(text);

        public override string ToString()
        {
            if (Data == null)
            {
                return "";
            }
            if (Length == NullTerminated)
            {
                return Marshal.PtrToStringUTF8((nint)Data) ?? "";
            }
            return Encoding.UTF8.GetString(Data, checked((int)Length));
        }
    }

    public static partial class WgpuNative
    {
#if MANA_BROWSER
        // Emdawnwebgpu is linked into the wasm module; this name only has to match its NativeFileReference.
        public const string Library = "mana_webgpu";
#else
        public const string Library = "wgpu_native";

        private static string? _libraryPath;

        /// <summary>The wgpu-native the imports were routed to; null when found the default way (the package's).</summary>
        public static string? LibraryPath => _libraryPath;

        /// <summary>wgpu-native's version as major.minor.patch.build.</summary>
        public static string VersionText()
        {
            var version = GetVersion();
            return $"{version >> 24}.{(version >> 16) & 0xff}.{(version >> 8) & 0xff}.{version & 0xff}";
        }

        /// <summary>
        /// Where wgpu-native is, when it is not beside the app (the iOS framework). Set before the first call; the
        /// DllImports are routed there by a resolver.
        /// </summary>
        public static void UseLibrary(string path)
        {
            if (_libraryPath != null)
            {
                return;
            }
            _libraryPath = path;
            NativeLibrary.SetDllImportResolver(typeof(WgpuNative).Assembly, Resolve);
        }

        private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (name == Library && _libraryPath != null)
            {
                return NativeLibrary.Load(_libraryPath);
            }
            return 0;
        }
#endif
    }

    public sealed partial class WebGPU
    {
        private static readonly WebGPU Shared = new();

#if !MANA_BROWSER
        /// <summary>Our own build beside the app (Windows: it has the VR exports) wins over the package's stock one.</summary>
        public static readonly string ManaLibraryName = "wgpu_native_mana.dll";

        static WebGPU()
        {
            var own = Path.Combine(AppContext.BaseDirectory, ManaLibraryName);
            if (File.Exists(own))
            {
                WgpuNative.UseLibrary(own);
            }
        }
#endif

        /// <summary>The one API object: calls are static underneath, so every user can share it.</summary>
        public static WebGPU GetApi() => Shared;
    }
}
