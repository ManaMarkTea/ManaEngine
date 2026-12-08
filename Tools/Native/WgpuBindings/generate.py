"""Generates ManaGraphics' WebGPU bindings from wgpu-native's headers (webgpu.h, the standard API, and wgpu.h, its
extensions). Both are machine-written and regular, so a small parser reads them as the ABI they are.

    python Tools/Native/WgpuBindings/generate.py <wgpu-native checkout>/ffi

Writes ManaGraphics/Code/Graphics/WebGPU/Bindings/WebGpu.g.cs. Names follow the C ones without the WGPU prefix
(TextureDescriptor, TextureFormat.RGBA8Unorm, Device*); calls go through WebGPU's instance methods (api.DeviceCreateTexture)
as they did with Silk.NET. The browser links Dawn's emdawnwebgpu instead of wgpu-native: wgpu.h's functions, and the
standard ones Dawn lacks (BROWSER_MISSING), are left out of that build.
"""
import os
import re
import sys

# Standard functions emdawnwebgpu (Emscripten 6.0.2's pin, v20260423.175430) does not have.
BROWSER_MISSING = {
    "wgpuComputePassEncoderSetImmediates",
    "wgpuRenderBundleEncoderSetImmediates",
    "wgpuRenderPassEncoderSetImmediates",
}

PRIMITIVES = {
    "void": "void", "char": "byte", "float": "float", "double": "double", "int": "int",
    "uint8_t": "byte", "int8_t": "sbyte", "uint16_t": "ushort", "int16_t": "short",
    "uint32_t": "uint", "int32_t": "int", "uint64_t": "ulong", "int64_t": "long",
    "size_t": "nuint", "WGPUBool": "Bool32", "WGPUFlags": "ulong",
}
KEYWORDS = {"object", "string", "event", "base", "params", "out", "ref", "in", "lock", "checked", "fixed", "operator",
            "internal", "public", "private", "class", "struct", "default", "new", "this", "is", "as", "void", "float"}


def strip_comments(text):
    text = re.sub(r"/\*.*?\*/", "", text, flags=re.S)
    return re.sub(r"//[^\n]*", "", text)


class Header:
    def __init__(self):
        self.handles = []        # Device, ...
        self.enums = {}          # name -> [(member, value)]
        self.flags = {}          # name -> [(member, value)]
        self.structs = {}        # name -> [(ctype, field)]
        self.callbacks = {}      # name -> (ret, [(ctype, name)])
        self.functions = []      # (cname, ret, [(ctype, name)], native_only)
        self.order = []          # struct order for output
        self.defaults = {}       # struct -> [(field, C value)] from its _INIT macro

    def read(self, path, native_only):
        raw = open(path, encoding="utf-8").read()
        # The _INIT macros name each field in a comment, so they are read before comments are stripped.
        for m in re.finditer(r"#define WGPU_\w+_INIT _wgpu_MAKE_INIT_STRUCT\((WGPU\w+), \{(.*?)\}\)", raw, flags=re.S):
            pairs = re.findall(r"/\*\.(\w+)=\*/(.*?) _wgpu_COMMA", m.group(2))
            self.defaults[m.group(1)[4:]] = [(field, value.strip()) for field, value in pairs]
        text = strip_comments(raw)
        text = text.replace("WGPU_NULLABLE", "").replace("WGPU_NONNULL", "")
        # NativeDisplayHandle's union: every variant is a pointer, then (Xlib, XCB) an int -- the same layout flattened.
        text = re.sub(r"union\s*\{[^}]*\}\s*data\s*;", "void * dataDisplay; int dataScreen;", text)
        # Plain aliases (typedef uint64_t WGPUSubmissionIndex) read as what they alias.
        for m in re.finditer(r"typedef\s+(\w+)\s+(WGPU\w+)\s*;", text):
            if m.group(1) in PRIMITIVES and m.group(1) != "WGPUFlags" and m.group(2) not in PRIMITIVES:
                PRIMITIVES[m.group(2)] = PRIMITIVES[m.group(1)]
        for m in re.finditer(r"typedef\s+struct\s+(WGPU\w+)Impl\s*\*\s*(WGPU\w+)\s*WGPU_OBJECT_ATTRIBUTE\s*;", text):
            self.handles.append(m.group(2)[4:])
        for m in re.finditer(r"typedef\s+enum\s+(WGPU\w+)\s*\{(.*?)\}\s*\w+", text, flags=re.S):
            members = []
            for e in re.finditer(r"(WGPU\w+?)_(\w+)\s*=\s*(0x[0-9A-Fa-f]+|\d+)", m.group(2)):
                if e.group(2) != "Force32":
                    members.append((e.group(2), int(e.group(3), 0)))
            self.enums[m.group(1)[4:]] = members
        for m in re.finditer(r"typedef\s+WGPUFlags\s+(WGPU\w+)\s*;", text):
            self.flags[m.group(1)[4:]] = []
        for m in re.finditer(r"static\s+const\s+(WGPU\w+)\s+\1_(\w+)\s*=\s*([^;]+);", text):
            name = m.group(1)[4:]
            if name in self.flags and m.group(2) != "Force32":
                self.flags[name].append((m.group(2), flag_value(m.group(3), self.flags[name], m.group(1))))
        for m in re.finditer(r"typedef\s+(\w+)\s*\(\s*\*\s*(WGPU\w+)\s*\)\s*\((.*?)\)\s*(?:WGPU_FUNCTION_ATTRIBUTE)?\s*;", text, flags=re.S):
            # WGPUProc is a plain function pointer; WGPUProc<Name> are the proc-table typedefs, not wanted.
            if m.group(2).startswith("WGPUProc") and m.group(2) != "WGPUProc":
                continue
            self.callbacks[m.group(2)[4:]] = (m.group(1), parse_params(m.group(3)))
        for m in re.finditer(r"typedef\s+struct\s+(WGPU\w+)\s*\{(.*?)\}\s*(WGPU\w+)", text, flags=re.S):
            fields = []
            for line in m.group(2).split(";"):
                line = " ".join(line.split())
                if not line:
                    continue
                fm = re.match(r"(.*?)\s*\b(\w+)$", line)
                fields.append((fm.group(1), fm.group(2)))
            name = m.group(1)[4:]
            self.structs[name] = fields
            self.order.append(name)
        for m in re.finditer(r"(?:^|\n)\s*(?:WGPU_EXPORT\s+)?([\w\s\*]*?)\b(wgpu[A-Z]\w*)\s*\(([^;{]*?)\)\s*(?:WGPU_FUNCTION_ATTRIBUTE)?\s*;", text):
            ret = m.group(1).strip()
            if ret.startswith("typedef") or not ret:
                continue
            self.functions.append((m.group(2), ret, parse_params(m.group(3)), native_only))


def flag_value(expression, known, cname):
    # A literal, a shift (1 << 3), or earlier members combined (WGPUInstanceBackend_Vulkan | WGPUInstanceBackend_Metal).
    table = dict(known)
    expression = re.sub(cname + r"_(\w+)", lambda m: str(table[m.group(1)]), expression)
    expression = re.sub(r"(0x[0-9A-Fa-f]+|\d+)[uUlL]+", r"\1", expression)
    if not re.fullmatch(r"[\s0-9A-Fa-fx()|<~&]+", expression):
        raise ValueError(f"Unexpected flag value: {expression}")
    return eval(expression) & 0xFFFFFFFFFFFFFFFF


def parse_params(text):
    text = " ".join(text.split())
    if text in ("", "void"):
        return []
    params = []
    for part in text.split(","):
        pm = re.match(r"(.*?)\s*\b(\w+)$", part.strip())
        params.append((pm.group(1), pm.group(2)))
    return params


def cs_type(ctype, header):
    ctype = ctype.replace("const", " ").replace("struct ", " ")
    stars = ctype.count("*")
    base = ctype.replace("*", " ").split()[0]
    if base in PRIMITIVES:
        cs = PRIMITIVES[base]
    elif base.startswith("WGPU"):
        name = base[4:]
        if name in header.handles:
            return name + "*" * (stars + 1)
        if name in header.callbacks:
            ret, params = header.callbacks[name]
            types = [cs_type(t, header) for t, _ in params] + [cs_type(ret, header)]
            return "delegate* unmanaged[Cdecl]<" + ", ".join(types) + ">" + "*" * stars
        cs = name
    else:
        raise ValueError(f"Unknown C type: {ctype}")
    return cs + "*" * stars


# The C sentinels a default can name, as C# expressions.
SENTINELS = {
    "WGPU_ARRAY_LAYER_COUNT_UNDEFINED": "uint.MaxValue", "WGPU_COPY_STRIDE_UNDEFINED": "uint.MaxValue",
    "WGPU_DEPTH_SLICE_UNDEFINED": "uint.MaxValue", "WGPU_LIMIT_U32_UNDEFINED": "uint.MaxValue",
    "WGPU_MIP_LEVEL_COUNT_UNDEFINED": "uint.MaxValue", "WGPU_QUERY_SET_INDEX_UNDEFINED": "uint.MaxValue",
    "WGPU_LIMIT_U64_UNDEFINED": "ulong.MaxValue", "WGPU_WHOLE_SIZE": "ulong.MaxValue",
    "WGPU_WHOLE_MAP_SIZE": "nuint.MaxValue", "WGPU_STRLEN": "nuint.MaxValue",
    "WGPU_DEPTH_CLEAR_VALUE_UNDEFINED": "float.NaN", "WGPU_TRUE": "true",
}
# Zero meant "not used" in the API our code was written against; their _INIT says "Undefined" (the default type).
ZERO_DEFAULT = {"BufferBindingLayout", "SamplerBindingLayout", "TextureBindingLayout", "StorageTextureBindingLayout"}


def default_value(value, ctype, header):
    """The C# for one field's default, or None when it is zero (what a C# struct starts as anyway)."""
    if value in ("NULL", "0", "0.", "0.f", "WGPU_FALSE", "_wgpu_STRUCT_ZERO_INIT") or value.startswith("_wgpu_ENUM_ZERO_INIT"):
        return None
    if value in SENTINELS:
        return SENTINELS[value]
    m = re.fullmatch(r"WGPU_(\w+)_INIT", value)
    if m:
        name = ctype.replace("const", "").replace("*", "").split()[0][4:]
        if name in header.defaults and name not in ZERO_DEFAULT and struct_defaults(name, header):
            return f"new {name}()"
        return None
    m = re.fullmatch(r"(?:\(WGPU\w+\))?WGPU([A-Za-z0-9]+)_(\w+)", value)
    if m:
        enum, member = m.group(1), m.group(2)
        members = dict(header.enums.get(enum, []) + header.flags.get(enum, []))
        if members.get(member, 0) == 0:
            return None
        return f"{enum}.{member_name(enum, member)}"
    m = re.fullmatch(r"(0x[0-9A-Fa-f]+|\d+)", value)
    if m:
        return f"unchecked(({cs_type(ctype, header)}){value})"
    m = re.fullmatch(r"(\d+(?:\.\d*)?)f?", value)
    if m:
        return m.group(1).rstrip(".") + "f"
    raise ValueError(f"Unknown default: {value}")


def struct_defaults(name, header):
    if name in ZERO_DEFAULT or name not in header.defaults or name not in header.structs:
        return []
    types = {field: ctype for ctype, field in header.structs[name]}
    out = []
    for field, value in header.defaults[name]:
        if field not in types:
            continue
        cs = default_value(value, types[field], header)
        if cs is not None:
            out.append((field, cs))
    return out


def pascal(name):
    return name[0].upper() + name[1:]


def member_name(enum, member):
    # Digits cannot start an identifier: TextureDimension.2D is Dimension2D, as Silk.NET named it.
    if enum in ("TextureDimension", "TextureViewDimension") and member != "Undefined":
        return "Dimension" + member
    if member[0].isdigit():
        return "_" + member
    return member


def param_name(name):
    if name in KEYWORDS:
        return "@" + name
    return name


def generate(header):
    out = ["// <auto-generated> by Tools/Native/WgpuBindings/generate.py from wgpu-native's webgpu.h and wgpu.h. Do not edit.",
           "#pragma warning disable CS1591, CS0649, CS8981",
           "using System.Runtime.InteropServices;",
           "",
           "namespace ManaGraphics.Code.Graphics.Bindings",
           "{"]
    for handle in sorted(set(header.handles)):
        out.append(f"    public struct {handle} {{ }}")
    out.append("")
    for name, members in header.enums.items():
        out.append(f"    public enum {name} : int")
        out.append("    {")
        for member, value in members:
            out.append(f"        {member_name(name, member)} = 0x{value:08X},")
        out.append("    }")
        out.append("")
    for name, members in header.flags.items():
        out.append("    [System.Flags]")
        out.append(f"    public enum {name} : ulong")
        out.append("    {")
        for member, value in members:
            out.append(f"        {member_name(name, member)} = 0x{value:X},")
        out.append("    }")
        out.append("")
    for name in header.order:
        out.append("    [StructLayout(LayoutKind.Sequential)]")
        out.append(f"    public unsafe partial struct {name}")
        out.append("    {")
        for ctype, field in header.structs[name]:
            field_name = pascal(field)
            if field_name == name:
                field_name += "Value"
            out.append(f"        public {cs_type(ctype, header)} {field_name};")
        defaults = struct_defaults(name, header)
        if defaults:
            # The C API's defaults (its _INIT macro): `new T { ... }` starts from them, as C code does.
            out.append("")
            out.append(f"        public {name}()")
            out.append("        {")
            for field, cs in defaults:
                field_name = pascal(field)
                if field_name == name:
                    field_name += "Value"
                out.append(f"            {field_name} = {cs};")
            out.append("        }")
        out.append("    }")
        out.append("")

    # The import boundary carries WGPUBool as a plain uint: no single-field struct crosses an ABI (the wasm P/Invoke
    # table least of all). The API class converts.
    def raw_type(ctype):
        cs = cs_type(ctype, header)
        if cs == "Bool32":
            return "uint"
        return cs

    def by_value(ctype):
        return cs_type(ctype, header) in header.structs

    out.append("    /// <summary>The C entry points, one to one.</summary>")
    out.append("    public static unsafe partial class WgpuNative")
    out.append("    {")
    for cname, ret, params, native_only in header.functions:
        guard = native_only or cname in BROWSER_MISSING
        shimmed = not guard and (by_value(ret) or any(by_value(t) for t, _ in params))
        if guard:
            out.append("#if !MANA_BROWSER")
        if shimmed:
            out.append("#if MANA_BROWSER")
            # Structs by value go through mana_webgpu.c as pointers: the wasm P/Invoke table cannot pass them.
            args = [f"{raw_type(t)}* {param_name(n)}" if by_value(t) else f"{raw_type(t)} {param_name(n)}" for t, n in params]
            shim_ret = raw_type(ret)
            if by_value(ret):
                args.append(f"{raw_type(ret)}* result")
                shim_ret = "void"
            out.append(f"        [DllImport(Library, EntryPoint = \"mana_{cname}\", CallingConvention = CallingConvention.Cdecl)]")
            out.append(f"        public static extern {shim_ret} {cname[4:]}({', '.join(args)});")
            out.append("#else")
        args = ", ".join(f"{raw_type(t)} {param_name(n)}" for t, n in params)
        out.append(f"        [DllImport(Library, EntryPoint = \"{cname}\", CallingConvention = CallingConvention.Cdecl)]")
        out.append(f"        public static extern {raw_type(ret)} {cname[4:]}({args});")
        if shimmed or guard:
            out.append("#endif")
    out.append("    }")
    out.append("")
    out.append("    /// <summary>The API as Silk.NET shaped it: <c>api.DeviceCreateTexture(device, &amp;descriptor)</c>.</summary>")
    out.append("    public sealed unsafe partial class WebGPU")
    out.append("    {")
    for cname, ret, params, native_only in header.functions:
        guard = native_only or cname in BROWSER_MISSING
        shimmed = not guard and (by_value(ret) or any(by_value(t) for t, _ in params))
        if guard:
            out.append("#if !MANA_BROWSER")
        args = ", ".join(f"{cs_type(t, header)} {param_name(n)}" for t, n in params)
        ret_cs = cs_type(ret, header)

        def call(names):
            text = f"WgpuNative.{cname[4:]}({', '.join(names)})"
            if ret_cs == "Bool32":
                return f"new Bool32({text} != 0)"
            return text

        plain = [f"{param_name(n)}.Value" if cs_type(t, header) == "Bool32" else param_name(n) for t, n in params]
        if shimmed:
            out.append("#if MANA_BROWSER")
            pointed = [f"&{param_name(n)}" if by_value(t) else name for (t, n), name in zip(params, plain)]
            if by_value(ret):
                out.append(f"        public {ret_cs} {cname[4:]}({args})")
                out.append("        {")
                out.append(f"            {ret_cs} result;")
                out.append(f"            {call(pointed + ['&result'])};")
                out.append("            return result;")
                out.append("        }")
            else:
                out.append(f"        public {ret_cs} {cname[4:]}({args}) => {call(pointed)};")
            out.append("#else")
        out.append(f"        public {ret_cs} {cname[4:]}({args}) => {call(plain)};")
        if shimmed or guard:
            out.append("#endif")
    out.append("    }")
    out.append("}")
    return "\n".join(out) + "\n"


def generate_shim(header):
    """mana_webgpu.c: a pointer-taking twin of every standard function that passes a struct by value, for the browser."""
    out = ["// <auto-generated> by Tools/Native/WgpuBindings/generate.py. Do not edit.",
           "// The browser build's native module: Emscripten links Dawn's emdawnwebgpu (--use-port=emdawnwebgpu), whose",
           "// functions the bindings import directly, except those passing a struct by value, which .NET's wasm P/Invoke",
           "// table cannot -- these twins take pointers instead.",
           "#include <webgpu/webgpu.h>",
           ""]
    for cname, ret, params, native_only in header.functions:
        if native_only or cname in BROWSER_MISSING:
            continue
        values = [cs_type(t, header) in header.structs for t, _ in params]
        returns_struct = cs_type(ret, header) in header.structs
        if not returns_struct and not any(values):
            continue
        args = []
        names = []
        for (t, n), is_value in zip(params, values):
            if is_value:
                args.append(f"{t} const* {n}")
                names.append(f"*{n}")
            else:
                args.append(f"{t} {n}")
                names.append(n)
        call = f"{cname}({', '.join(names)})"
        if returns_struct:
            args.append(f"{ret}* result")
            body = f"*result = {call};"
            out_ret = "void"
        elif ret == "void":
            body = f"{call};"
            out_ret = "void"
        else:
            body = f"return {call};"
            out_ret = ret
        out.append(f"{out_ret} mana_{cname}({', '.join(args)}) {{ {body} }}")
    return "\n".join(out) + "\n"


def main():
    ffi = sys.argv[1]
    header = Header()
    header.read(os.path.join(ffi, "webgpu-headers", "webgpu.h"), False)
    header.read(os.path.join(ffi, "wgpu.h"), True)
    repo = os.path.dirname(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))))
    target = os.path.join(repo, "ManaGraphics", "Code", "Graphics", "WebGPU", "Bindings", "WebGpu.g.cs")
    os.makedirs(os.path.dirname(target), exist_ok=True)
    with open(target, "w", encoding="utf-8", newline="\n") as f:
        f.write(generate(header))
    with open(os.path.join(repo, "ManaGraphics", "Native", "mana_webgpu.c"), "w", encoding="utf-8", newline="\n") as f:
        f.write(generate_shim(header))
    print(f"{target}: {len(header.handles)} handles, {len(header.enums)} enums, {len(header.flags)} flags, "
          f"{len(header.structs)} structs, {len(header.callbacks)} callbacks, {len(header.functions)} functions")


if __name__ == "__main__":
    main()
