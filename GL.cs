using System.Runtime.InteropServices;
using System.Text;

namespace LavaLamp;

/// <summary>Minimal dependency-free OpenGL 3.3 binding (opengl32 + wglGetProcAddress).</summary>
internal static unsafe class GL
{
    const string Lib = "opengl32.dll";

    public const uint COLOR_BUFFER_BIT = 0x4000, TRIANGLES = 0x0004, TEXTURE_2D = 0x0DE1, RGBA = 0x1908, RGBA8 = 0x8058,
        UNSIGNED_BYTE = 0x1401, TEXTURE_MIN_FILTER = 0x2801, TEXTURE_MAG_FILTER = 0x2800, LINEAR = 0x2601,
        TEXTURE_WRAP_S = 0x2802, TEXTURE_WRAP_T = 0x2803, CLAMP_TO_EDGE = 0x812F, FRAMEBUFFER = 0x8D40,
        READ_FRAMEBUFFER = 0x8CA8, DRAW_FRAMEBUFFER = 0x8CA9, COLOR_ATTACHMENT0 = 0x8CE0, FRAMEBUFFER_COMPLETE = 0x8CD5,
        VERTEX_SHADER = 0x8B31, FRAGMENT_SHADER = 0x8B30, COMPILE_STATUS = 0x8B81, LINK_STATUS = 0x8B82,
        INFO_LOG_LENGTH = 0x8B84, VERSION = 0x1F02, RENDERER = 0x1F01, VENDOR = 0x1F00, PACK_ALIGNMENT = 0x0D05,
        BGRA = 0x80E1, RGBA8UI = 0x8D7C, RGBA_INTEGER = 0x8D99, NEAREST = 0x2600, TEXTURE0 = 0x84C0;

    // ---- OpenGL 1.1 (exported directly) --------------------------------
    [DllImport(Lib)] public static extern IntPtr wglCreateContext(IntPtr hdc);
    [DllImport(Lib)] public static extern bool wglMakeCurrent(IntPtr hdc, IntPtr ctx);
    [DllImport(Lib)] public static extern bool wglDeleteContext(IntPtr ctx);
    [DllImport(Lib, CharSet = CharSet.Ansi)] public static extern IntPtr wglGetProcAddress(string name);
    [DllImport(Lib)] public static extern void glViewport(int x, int y, int w, int h);
    [DllImport(Lib)] public static extern void glClearColor(float r, float g, float b, float a);
    [DllImport(Lib)] public static extern void glClear(uint mask);
    [DllImport(Lib)] public static extern void glDrawArrays(uint mode, int first, int count);
    [DllImport(Lib)] public static extern void glGenTextures(int n, uint* tex);
    [DllImport(Lib)] public static extern void glDeleteTextures(int n, uint* tex);
    [DllImport(Lib)] public static extern void glBindTexture(uint target, uint tex);
    [DllImport(Lib)] public static extern void glTexImage2D(uint target, int level, int internalFmt, int w, int h, int border, uint fmt, uint type, IntPtr data);
    [DllImport(Lib)] public static extern void glTexSubImage2D(uint target, int level, int x, int y, int w, int h, uint format, uint type, IntPtr data);
    [DllImport(Lib)] public static extern void glTexParameteri(uint target, uint pname, int value);
    [DllImport(Lib)] public static extern void glReadPixels(int x, int y, int w, int h, uint fmt, uint type, IntPtr data);
    [DllImport(Lib)] public static extern void glPixelStorei(uint pname, int value);
    [DllImport(Lib)] public static extern IntPtr glGetString(uint name);
    [DllImport(Lib)] public static extern uint glGetError();
    [DllImport(Lib)] public static extern void glFinish();
    [DllImport(Lib)] public static extern void glFlush();

    // ---- extension entry points ----------------------------------------
    public static delegate* unmanaged<uint, void> ActiveTexture;
    public static delegate* unmanaged<uint, uint> CreateShader;
    public static delegate* unmanaged<uint, int, byte**, int*, void> ShaderSource;
    public static delegate* unmanaged<uint, void> CompileShader;
    public static delegate* unmanaged<uint, uint, int*, void> GetShaderiv;
    public static delegate* unmanaged<uint, int, int*, byte*, void> GetShaderInfoLog;
    public static delegate* unmanaged<uint> CreateProgram;
    public static delegate* unmanaged<uint, uint, void> AttachShader;
    public static delegate* unmanaged<uint, void> LinkProgram;
    public static delegate* unmanaged<uint, uint, int*, void> GetProgramiv;
    public static delegate* unmanaged<uint, int, int*, byte*, void> GetProgramInfoLog;
    public static delegate* unmanaged<uint, void> DeleteShader;
    public static delegate* unmanaged<uint, void> DeleteProgram;
    public static delegate* unmanaged<uint, void> UseProgram;
    public static delegate* unmanaged<uint, byte*, int> GetUniformLocation;
    public static delegate* unmanaged<int, float, void> Uniform1f;
    public static delegate* unmanaged<int, float, float, void> Uniform2f;
    public static delegate* unmanaged<int, float, float, float, void> Uniform3f;
    public static delegate* unmanaged<int, int, void> Uniform1i;
    public static delegate* unmanaged<int, int, float*, void> Uniform4fv;
    public static delegate* unmanaged<int, uint*, void> GenVertexArrays;
    public static delegate* unmanaged<uint, void> BindVertexArray;
    public static delegate* unmanaged<int, uint*, void> DeleteVertexArrays;
    public static delegate* unmanaged<int, uint*, void> GenFramebuffers;
    public static delegate* unmanaged<uint, uint, void> BindFramebuffer;
    public static delegate* unmanaged<uint, uint, uint, uint, int, void> FramebufferTexture2D;
    public static delegate* unmanaged<uint, uint> CheckFramebufferStatus;
    public static delegate* unmanaged<int, uint*, void> DeleteFramebuffers;
    public static delegate* unmanaged<int, int, int, int, int, int, int, int, uint, uint, void> BlitFramebuffer;
    public static delegate* unmanaged<int, int> SwapIntervalEXT;

    static bool _loaded;
    static IntPtr _module;

    /// <summary>Loads entry points. Must be called with a context current.</summary>
    public static void Load()
    {
        if (_loaded) return;
        _module = Native.LoadLibrary(Lib);
        ActiveTexture = (delegate* unmanaged<uint, void>)Get("glActiveTexture");
        CreateShader = (delegate* unmanaged<uint, uint>)Get("glCreateShader");
        ShaderSource = (delegate* unmanaged<uint, int, byte**, int*, void>)Get("glShaderSource");
        CompileShader = (delegate* unmanaged<uint, void>)Get("glCompileShader");
        GetShaderiv = (delegate* unmanaged<uint, uint, int*, void>)Get("glGetShaderiv");
        GetShaderInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)Get("glGetShaderInfoLog");
        CreateProgram = (delegate* unmanaged<uint>)Get("glCreateProgram");
        AttachShader = (delegate* unmanaged<uint, uint, void>)Get("glAttachShader");
        LinkProgram = (delegate* unmanaged<uint, void>)Get("glLinkProgram");
        GetProgramiv = (delegate* unmanaged<uint, uint, int*, void>)Get("glGetProgramiv");
        GetProgramInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)Get("glGetProgramInfoLog");
        DeleteShader = (delegate* unmanaged<uint, void>)Get("glDeleteShader");
        DeleteProgram = (delegate* unmanaged<uint, void>)Get("glDeleteProgram");
        UseProgram = (delegate* unmanaged<uint, void>)Get("glUseProgram");
        GetUniformLocation = (delegate* unmanaged<uint, byte*, int>)Get("glGetUniformLocation");
        Uniform1f = (delegate* unmanaged<int, float, void>)Get("glUniform1f");
        Uniform2f = (delegate* unmanaged<int, float, float, void>)Get("glUniform2f");
        Uniform3f = (delegate* unmanaged<int, float, float, float, void>)Get("glUniform3f");
        Uniform1i = (delegate* unmanaged<int, int, void>)Get("glUniform1i");
        Uniform4fv = (delegate* unmanaged<int, int, float*, void>)Get("glUniform4fv");
        GenVertexArrays = (delegate* unmanaged<int, uint*, void>)Get("glGenVertexArrays");
        BindVertexArray = (delegate* unmanaged<uint, void>)Get("glBindVertexArray");
        DeleteVertexArrays = (delegate* unmanaged<int, uint*, void>)Get("glDeleteVertexArrays");
        GenFramebuffers = (delegate* unmanaged<int, uint*, void>)Get("glGenFramebuffers");
        BindFramebuffer = (delegate* unmanaged<uint, uint, void>)Get("glBindFramebuffer");
        FramebufferTexture2D = (delegate* unmanaged<uint, uint, uint, uint, int, void>)Get("glFramebufferTexture2D");
        CheckFramebufferStatus = (delegate* unmanaged<uint, uint>)Get("glCheckFramebufferStatus");
        DeleteFramebuffers = (delegate* unmanaged<int, uint*, void>)Get("glDeleteFramebuffers");
        BlitFramebuffer = (delegate* unmanaged<int, int, int, int, int, int, int, int, uint, uint, void>)Get("glBlitFramebuffer");
        SwapIntervalEXT = (delegate* unmanaged<int, int>)Get("wglSwapIntervalEXT", optional: true);
        _loaded = true;
    }

    static IntPtr Get(string name, bool optional = false)
    {
        IntPtr p = wglGetProcAddress(name);
        long v = p.ToInt64();
        if (v is 0 or 1 or 2 or 3 or -1) p = Native.GetProcAddress(_module, name);
        if (p == IntPtr.Zero && !optional) throw new InvalidOperationException($"OpenGL entry point {name} unavailable (OpenGL 3.3 required).");
        return p;
    }

    public static string GetString(uint name)
    {
        IntPtr p = glGetString(name);
        return p == IntPtr.Zero ? "?" : Marshal.PtrToStringAnsi(p) ?? "?";
    }

    public static uint CompileProgram(string vs, string fs)
    {
        uint v = Compile(VERTEX_SHADER, vs);
        uint f = Compile(FRAGMENT_SHADER, fs);
        uint prog = CreateProgram();
        AttachShader(prog, v);
        AttachShader(prog, f);
        LinkProgram(prog);
        int ok;
        GetProgramiv(prog, LINK_STATUS, &ok);
        if (ok == 0)
        {
            int len; GetProgramiv(prog, INFO_LOG_LENGTH, &len);
            var buf = new byte[Math.Max(len, 1)];
            fixed (byte* b = buf) GetProgramInfoLog(prog, buf.Length, &len, b);
            throw new InvalidOperationException("Shader link failed: " + Encoding.ASCII.GetString(buf, 0, Math.Max(0, len)));
        }
        DeleteShader(v);
        DeleteShader(f);
        return prog;
    }

    static uint Compile(uint type, string src)
    {
        uint sh = CreateShader(type);
        byte[] bytes = Encoding.ASCII.GetBytes(src);
        fixed (byte* p = bytes)
        {
            byte* ptr = p;
            int len = bytes.Length;
            ShaderSource(sh, 1, &ptr, &len);
        }
        CompileShader(sh);
        int ok;
        GetShaderiv(sh, COMPILE_STATUS, &ok);
        if (ok == 0)
        {
            int len; GetShaderiv(sh, INFO_LOG_LENGTH, &len);
            var buf = new byte[Math.Max(len, 1)];
            fixed (byte* b = buf) GetShaderInfoLog(sh, buf.Length, &len, b);
            throw new InvalidOperationException((type == VERTEX_SHADER ? "Vertex" : "Fragment") +
                " shader compile failed: " + Encoding.ASCII.GetString(buf, 0, Math.Max(0, len)));
        }
        return sh;
    }

    public static int Uniform(uint prog, string name)
    {
        byte[] b = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* p = b) return GetUniformLocation(prog, p);
    }
}
