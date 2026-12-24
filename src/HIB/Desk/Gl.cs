// H.I.B Desk: the OpenGL ES 3 calls the desk uses, looked up by name. Avalonia hands them out on Windows (ANGLE); tests
// bring their own.
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace HIB.Desk;

public sealed unsafe class Gl
{
    public const int ColorBufferBit = 0x4000, DepthBufferBit = 0x100, Triangles = 4, TriangleStrip = 5, DepthTest = 0xB71, Blend = 0xBE2, CullFace = 0xB44,
        LEqual = 0x203, SrcAlpha = 0x302, OneMinusSrcAlpha = 0x303, Zero = 0, One = 1, UnsignedByte = 0x1401, Byte = 0x1400, UnsignedShort = 0x1403,
        ArrayBuffer = 0x8892, ElementArrayBuffer = 0x8893, StaticDraw = 0x88E4, Texture2D = 0xDE1, Texture0 = 0x84C0, Rgba = 0x1908, Rgba8 = 0x8058,
        MinFilter = 0x2801, MagFilter = 0x2800, WrapS = 0x2802, WrapT = 0x2803, Linear = 0x2601, LinearMipmapLinear = 0x2703, Repeat = 0x2901, ClampToEdge = 0x812F,
        VertexShader = 0x8B31, FragmentShader = 0x8B30, CompileStatus = 0x8B81, LinkStatus = 0x8B82, Framebuffer = 0x8D40, ReadFramebuffer = 0x8CA8,
        DrawFramebuffer = 0x8CA9, Renderbuffer = 0x8D41, ColorAttachment0 = 0x8CE0, DepthAttachment = 0x8D00, DepthComponent24 = 0x81A6, FramebufferComplete = 0x8CD5,
        MaxSamples = 0x8D57, ConstantAlpha = 0x8003, OneMinusConstantAlpha = 0x8004, Renderer = 0x1F01, Version = 0x1F02, ScissorTest = 0xC11, Nearest = 0x2600;

    readonly Func<string, nint> _find;
    nint F(string name) { var p = _find(name); return p != 0 ? p : throw new EntryPointNotFoundException(name); }

    public Gl(Func<string, nint> find)
    {
        _find = find;
        _viewport = (delegate* unmanaged<int, int, int, int, void>)F("glViewport");
        _clearColor = (delegate* unmanaged<float, float, float, float, void>)F("glClearColor");
        _clear = (delegate* unmanaged<int, void>)F("glClear");
        _enable = (delegate* unmanaged<int, void>)F("glEnable");
        _disable = (delegate* unmanaged<int, void>)F("glDisable");
        _depthMask = (delegate* unmanaged<byte, void>)F("glDepthMask");
        _depthFunc = (delegate* unmanaged<int, void>)F("glDepthFunc");
        _colorMask = (delegate* unmanaged<byte, byte, byte, byte, void>)F("glColorMask");
        _blendSep = (delegate* unmanaged<int, int, int, int, void>)F("glBlendFuncSeparate");
        _useProgram = (delegate* unmanaged<int, void>)F("glUseProgram");
        _blendColor = (delegate* unmanaged<float, float, float, float, void>)F("glBlendColor");
        _u3fv = (delegate* unmanaged<int, int, float*, void>)F("glUniform3fv");
        _u1f = (delegate* unmanaged<int, float, void>)F("glUniform1f");
        _u2f = (delegate* unmanaged<int, float, float, void>)F("glUniform2f");
        _u3f = (delegate* unmanaged<int, float, float, float, void>)F("glUniform3f");
        _u4f = (delegate* unmanaged<int, float, float, float, float, void>)F("glUniform4f");
        _u1i = (delegate* unmanaged<int, int, void>)F("glUniform1i");
        _u2fv = (delegate* unmanaged<int, int, float*, void>)F("glUniform2fv");
        _u4fv = (delegate* unmanaged<int, int, float*, void>)F("glUniform4fv");
        _um4 = (delegate* unmanaged<int, int, byte, float*, void>)F("glUniformMatrix4fv");
        _loc = (delegate* unmanaged<int, byte*, int>)F("glGetUniformLocation");
        _genVao = (delegate* unmanaged<int, int*, void>)F("glGenVertexArrays");
        _bindVao = (delegate* unmanaged<int, void>)F("glBindVertexArray");
        _delVao = (delegate* unmanaged<int, int*, void>)F("glDeleteVertexArrays");
        _genBuf = (delegate* unmanaged<int, int*, void>)F("glGenBuffers");
        _bindBuf = (delegate* unmanaged<int, int, void>)F("glBindBuffer");
        _delBuf = (delegate* unmanaged<int, int*, void>)F("glDeleteBuffers");
        _bufData = (delegate* unmanaged<int, nint, void*, int, void>)F("glBufferData");
        _enableAttr = (delegate* unmanaged<int, void>)F("glEnableVertexAttribArray");
        _attr = (delegate* unmanaged<int, int, int, byte, int, nint, void>)F("glVertexAttribPointer");
        _drawArrays = (delegate* unmanaged<int, int, int, void>)F("glDrawArrays");
        _drawElements = (delegate* unmanaged<int, int, int, nint, void>)F("glDrawElements");
        _genTex = (delegate* unmanaged<int, int*, void>)F("glGenTextures");
        _bindTex = (delegate* unmanaged<int, int, void>)F("glBindTexture");
        _delTex = (delegate* unmanaged<int, int*, void>)F("glDeleteTextures");
        _texImage = (delegate* unmanaged<int, int, int, int, int, int, int, int, void*, void>)F("glTexImage2D");
        _texParam = (delegate* unmanaged<int, int, int, void>)F("glTexParameteri");
        _mipmap = (delegate* unmanaged<int, void>)F("glGenerateMipmap");
        _activeTex = (delegate* unmanaged<int, void>)F("glActiveTexture");
        _createShader = (delegate* unmanaged<int, int>)F("glCreateShader");
        _shaderSource = (delegate* unmanaged<int, int, byte**, int*, void>)F("glShaderSource");
        _compile = (delegate* unmanaged<int, void>)F("glCompileShader");
        _shaderiv = (delegate* unmanaged<int, int, int*, void>)F("glGetShaderiv");
        _shaderLog = (delegate* unmanaged<int, int, int*, byte*, void>)F("glGetShaderInfoLog");
        _delShader = (delegate* unmanaged<int, void>)F("glDeleteShader");
        _createProgram = (delegate* unmanaged<int>)F("glCreateProgram");
        _attach = (delegate* unmanaged<int, int, void>)F("glAttachShader");
        _linkProgram = (delegate* unmanaged<int, void>)F("glLinkProgram");
        _programiv = (delegate* unmanaged<int, int, int*, void>)F("glGetProgramiv");
        _programLog = (delegate* unmanaged<int, int, int*, byte*, void>)F("glGetProgramInfoLog");
        _delProgram = (delegate* unmanaged<int, void>)F("glDeleteProgram");
        _genFb = (delegate* unmanaged<int, int*, void>)F("glGenFramebuffers");
        _bindFb = (delegate* unmanaged<int, int, void>)F("glBindFramebuffer");
        _delFb = (delegate* unmanaged<int, int*, void>)F("glDeleteFramebuffers");
        _fbTex = (delegate* unmanaged<int, int, int, int, int, void>)F("glFramebufferTexture2D");
        _fbRb = (delegate* unmanaged<int, int, int, int, void>)F("glFramebufferRenderbuffer");
        _fbCheck = (delegate* unmanaged<int, int>)F("glCheckFramebufferStatus");
        _genRb = (delegate* unmanaged<int, int*, void>)F("glGenRenderbuffers");
        _bindRb = (delegate* unmanaged<int, int, void>)F("glBindRenderbuffer");
        _delRb = (delegate* unmanaged<int, int*, void>)F("glDeleteRenderbuffers");
        _rbMs = (delegate* unmanaged<int, int, int, int, int, void>)F("glRenderbufferStorageMultisample");
        _blit = (delegate* unmanaged<int, int, int, int, int, int, int, int, int, int, void>)F("glBlitFramebuffer");
        _getError = (delegate* unmanaged<int>)F("glGetError");
        _finish = (delegate* unmanaged<void>)F("glFinish");
        _getInt = (delegate* unmanaged<int, int*, void>)F("glGetIntegerv");
        _getString = (delegate* unmanaged<int, byte*>)F("glGetString");
        _readPixels = (delegate* unmanaged<int, int, int, int, int, int, void*, void>)F("glReadPixels");
    }

    readonly delegate* unmanaged<int, int, int, int, void> _viewport;
    readonly delegate* unmanaged<float, float, float, float, void> _clearColor, _blendColor;
    readonly delegate* unmanaged<int, void> _clear, _enable, _disable, _depthFunc, _useProgram, _bindVao, _enableAttr, _mipmap, _activeTex, _compile, _delShader, _linkProgram, _delProgram;
    readonly delegate* unmanaged<byte, void> _depthMask;
    readonly delegate* unmanaged<byte, byte, byte, byte, void> _colorMask;
    readonly delegate* unmanaged<int, int, int, int, void> _blendSep, _fbRb;
    readonly delegate* unmanaged<int, float, void> _u1f;
    readonly delegate* unmanaged<int, float, float, void> _u2f;
    readonly delegate* unmanaged<int, float, float, float, void> _u3f;
    readonly delegate* unmanaged<int, float, float, float, float, void> _u4f;
    readonly delegate* unmanaged<int, int, void> _u1i, _bindBuf, _bindTex, _attach, _bindFb, _bindRb;
    readonly delegate* unmanaged<int, int, float*, void> _u2fv, _u3fv, _u4fv;
    readonly delegate* unmanaged<int, int, byte, float*, void> _um4;
    readonly delegate* unmanaged<int, byte*, int> _loc;
    readonly delegate* unmanaged<int, int*, void> _genVao, _delVao, _genBuf, _delBuf, _genTex, _delTex, _genFb, _delFb, _genRb, _delRb, _getInt;
    readonly delegate* unmanaged<int, nint, void*, int, void> _bufData;
    readonly delegate* unmanaged<int, int, int, byte, int, nint, void> _attr;
    readonly delegate* unmanaged<int, int, int, void> _drawArrays, _texParam;
    readonly delegate* unmanaged<int, int, int, nint, void> _drawElements;
    readonly delegate* unmanaged<int, int, int, int, int, int, int, int, void*, void> _texImage;
    readonly delegate* unmanaged<int, int> _createShader, _fbCheck;
    readonly delegate* unmanaged<int, int, byte**, int*, void> _shaderSource;
    readonly delegate* unmanaged<int, int, int*, void> _shaderiv, _programiv;
    readonly delegate* unmanaged<int, int, int*, byte*, void> _shaderLog, _programLog;
    readonly delegate* unmanaged<int> _createProgram, _getError;
    readonly delegate* unmanaged<void> _finish;
    readonly delegate* unmanaged<int, int, int, int, int, void> _fbTex, _rbMs;
    readonly delegate* unmanaged<int, int, int, int, int, int, int, int, int, int, void> _blit;
    readonly delegate* unmanaged<int, byte*> _getString;
    readonly delegate* unmanaged<int, int, int, int, int, int, void*, void> _readPixels;

    public void Viewport(int x, int y, int w, int h) => _viewport(x, y, w, h);
    public void ClearColor(float r, float g, float b, float a) => _clearColor(r, g, b, a);
    public void Clear(int what) => _clear(what);
    public void Enable(int what) => _enable(what);
    public void Disable(int what) => _disable(what);
    public void DepthMask(bool on) => _depthMask(on ? (byte)1 : (byte)0);
    public void DepthFunc(int f) => _depthFunc(f);
    public void ColorMask(bool on) { var b = on ? (byte)1 : (byte)0; _colorMask(b, b, b, b); }
    public void BlendFunc(int src, int dst, int srcA, int dstA) => _blendSep(src, dst, srcA, dstA);
    public void BlendAlpha(float a) => _blendColor(0, 0, 0, a);
    public void UseProgram(int p) => _useProgram(p);
    public void Uniform(int at, float x) => _u1f(at, x);
    public void Uniform(int at, float x, float y) => _u2f(at, x, y);
    public void Uniform(int at, float x, float y, float z) => _u3f(at, x, y, z);
    public void Uniform(int at, float x, float y, float z, float w) => _u4f(at, x, y, z, w);
    public void Uniform(int at, int x) => _u1i(at, x);
    public void Uniform2(int at, ReadOnlySpan<float> v) { fixed (float* p = v) _u2fv(at, v.Length / 2, p); }
    public void Uniform3(int at, ReadOnlySpan<float> v) { fixed (float* p = v) _u3fv(at, v.Length / 3, p); }
    public void Uniform4(int at, ReadOnlySpan<float> v) { fixed (float* p = v) _u4fv(at, v.Length / 4, p); }
    public void UniformMatrix(int at, float[] m) { fixed (float* p = m) _um4(at, 1, 0, p); }
    public int UniformAt(int program, string name) { fixed (byte* n = Encoding.ASCII.GetBytes(name + "\0")) return _loc(program, n); }
    static int Make(delegate* unmanaged<int, int*, void> f) { int i; f(1, &i); return i; }
    static void Drop(delegate* unmanaged<int, int*, void> f, int i) { if (i != 0) f(1, &i); }
    public int NewVertexArray() => Make(_genVao);
    public int NewBuffer() => Make(_genBuf);
    public int NewTexture() => Make(_genTex);
    public int NewFramebuffer() => Make(_genFb);
    public int NewRenderbuffer() => Make(_genRb);
    public void DeleteVertexArray(int i) => Drop(_delVao, i);
    public void DeleteBuffer(int i) => Drop(_delBuf, i);
    public void DeleteTexture(int i) => Drop(_delTex, i);
    public void DeleteFramebuffer(int i) => Drop(_delFb, i);
    public void DeleteRenderbuffer(int i) => Drop(_delRb, i);
    public void DeleteProgram(int i) { if (i != 0) _delProgram(i); }
    public void BindVertexArray(int i) => _bindVao(i);
    public void BindBuffer(int kind, int i) => _bindBuf(kind, i);
    public void BufferData(int kind, byte[] data) { fixed (byte* p = data) _bufData(kind, data.Length, p, StaticDraw); }
    public void Attribute(int at, int count, int type, int stride, int offset) { _enableAttr(at); _attr(at, count, type, 1, stride, offset); }
    public void DrawArrays(int mode, int count) => _drawArrays(mode, 0, count);
    public void DrawElements(int count) => _drawElements(Triangles, count, UnsignedShort, 0);
    public void BindTexture(int i) => _bindTex(Texture2D, i);
    public void ActiveTexture(int unit) => _activeTex(Texture0 + unit);
    public void TexImage(int w, int h, byte[]? rgba) { fixed (byte* p = rgba) _texImage(Texture2D, 0, Rgba8, w, h, 0, Rgba, UnsignedByte, p); }
    public void TexParameter(int name, int value) => _texParam(Texture2D, name, value);
    public void GenerateMipmap() => _mipmap(Texture2D);
    public void BindFramebuffer(int kind, int i) => _bindFb(kind, i);
    public void FramebufferTexture(int texture) => _fbTex(Framebuffer, ColorAttachment0, Texture2D, texture, 0);
    public void FramebufferRenderbuffer(int attachment, int rb) => _fbRb(Framebuffer, attachment, Renderbuffer, rb);
    public bool FramebufferOk() => _fbCheck(Framebuffer) == FramebufferComplete;
    public void RenderbufferStorage(int rb, int samples, int format, int w, int h) { _bindRb(Renderbuffer, rb); _rbMs(Renderbuffer, samples, format, w, h); }
    public void Blit(int w, int h) => _blit(0, 0, w, h, 0, 0, w, h, ColorBufferBit, Nearest);
    public int Error() => _getError();
    /// <summary>Throws away what others left behind.</summary>
    public void ForgetErrors() { for (var i = 0; i < 8 && _getError() is not (0 or 0x507); i++) { } }
    /// <summary>Waits until the card has done everything it was told.</summary>
    public void Finish() => _finish();
    public int Integer(int name) { int i; _getInt(name, &i); return i; }
    public string Text(int name) => Marshal.PtrToStringAnsi((nint)_getString(name)) ?? "";
    public byte[] ReadPixels(int w, int h) { var b = new byte[w * h * 4]; fixed (byte* p = b) _readPixels(0, 0, w, h, Rgba, UnsignedByte, p); return b; }

    /// <summary>A program from its two shaders; throws with the driver's own words when it can't be built.</summary>
    public int Program(string vertex, string fragment)
    {
        var p = _createProgram();
        foreach (var (type, text) in new[] { (VertexShader, vertex), (FragmentShader, fragment) })
        {
            var s = _createShader(type);
            var bytes = Encoding.UTF8.GetBytes(text);
            fixed (byte* b = bytes) { var q = b; var n = bytes.Length; _shaderSource(s, 1, &q, &n); }
            _compile(s);
            int ok; _shaderiv(s, CompileStatus, &ok);
            if (ok == 0) throw new InvalidOperationException("Shader: " + Log(_shaderLog, s));
            _attach(p, s);
            _delShader(s);
        }
        _linkProgram(p);
        int linked; _programiv(p, LinkStatus, &linked);
        return linked != 0 ? p : throw new InvalidOperationException("Shaders: " + Log(_programLog, p));
    }

    static string Log(delegate* unmanaged<int, int, int*, byte*, void> f, int id)
    {
        var b = new byte[2000]; int n;
        fixed (byte* p = b) f(id, b.Length, &n, p);
        return Encoding.UTF8.GetString(b, 0, Math.Clamp(n, 0, b.Length)).Trim();
    }
}
