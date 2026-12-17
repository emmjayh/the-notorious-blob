using System.Drawing.Imaging;

namespace LavaLamp;

/// <summary>Owns the GL program for one context and draws a LavaSim with the current settings.</summary>
internal sealed unsafe class LavaRenderer : IDisposable
{
    uint _prog, _vao, _fbo, _tex, _alphaFbo, _alphaTex;
    int _alphaW,_alphaH;
    int _fbW, _fbH;
    uint _imageAtlas, _tileTexture;
    const int TileColumns = 16, TileRows = 12;
    const int PackedColumns = (LavaSim.MaxBlobs + 3) / 4 + 1;
    readonly byte[] _tileIndices = new byte[TileColumns*TileRows*PackedColumns*4];
    public bool TileCull { get; set; } = true;
    int _imageCount;
    string[]? _imageSelection;
    readonly string? _imageDirectory;
    public LavaRenderer(string? imageDirectory = null) => _imageDirectory = imageDirectory;
    LavaSettings? _uploadedPalette;

    readonly float[] _a = new float[LavaSim.MaxBlobs * 4];
    readonly float[] _b = new float[LavaSim.MaxBlobs * 4];
    readonly float[] _c = new float[LavaSim.MaxCutters * 4];

    int uRes, uWorld, uTime, uCount, uBlobA, uBlobB, uCutCount, uCut, uHot, uCool, uGlow, uBgTop, uBgBottom,
        uShape, uMaterial, uInvSpread2, uReach, uThreshold, uHeightK, uGlowAmt, uGloss, uRadius, uUp, uOuterGlass, uImages, uImageCount, uImageAmount, uTiles, uUseTiles, uBackgroundOpacity, uDesktopPass;

    public void Init()
    {
        GL.Load();
        _prog = GL.CompileProgram(Shaders.Vertex, Shaders.Fragment);
        uint vao;
        GL.GenVertexArrays(1, &vao);
        _vao = vao;
        uBackgroundOpacity = U("uBackgroundOpacity"); uDesktopPass = U("uDesktopPass");
        uTiles = U("uTiles"); uUseTiles = U("uUseTiles");
        uImages = U("uImages"); uImageCount = U("uImageCount"); uImageAmount = U("uImageAmount");
        uRes = U("uRes"); uWorld = U("uWorld"); uTime = U("uTime"); uCount = U("uCount");
        uBlobA = U("uBlobA"); uBlobB = U("uBlobB"); uCutCount = U("uCutCount"); uCut = U("uCut");
        uHot = U("uHot"); uCool = U("uCool"); uGlow = U("uGlow"); uBgTop = U("uBgTop"); uBgBottom = U("uBgBottom");
        uShape = U("uShape"); uMaterial = U("uMaterial"); uInvSpread2 = U("uInvSpread2"); uReach = U("uReach");
        uThreshold = U("uThreshold"); uHeightK = U("uHeightK"); uGlowAmt = U("uGlowAmt"); uGloss = U("uGloss"); uOuterGlass = U("uOuterGlass");
        uRadius = U("uRadius"); uUp = U("uUp");
    }

    int U(string n) => GL.Uniform(_prog, n);

    /// <summary>Draws to the window, rendering at a reduced resolution and upscaling when RenderScale &lt; 1.</summary>
    public void Present(LavaSim sim, LavaSettings s, in MouseInput m, int winW, int winH, float time)
    {
        float scale = Math.Clamp(s.RenderScale, 0.2f, 1f);
        if (scale > 0.99f)
        {
            GL.BindFramebuffer(GL.FRAMEBUFFER, 0);
            Draw(sim, s, m, winW, winH, time);
            return;
        }
        int rw = Math.Max(16, (int)(winW * scale)), rh = Math.Max(16, (int)(winH * scale));
        EnsureTarget(rw, rh);
        GL.BindFramebuffer(GL.FRAMEBUFFER, _fbo);
        Draw(sim, s, m, rw, rh, time);
        GL.BindFramebuffer(GL.READ_FRAMEBUFFER, _fbo);
        GL.BindFramebuffer(GL.DRAW_FRAMEBUFFER, 0);
        GL.BlitFramebuffer(0, 0, rw, rh, 0, 0, winW, winH, GL.COLOR_BUFFER_BIT, GL.LINEAR);
        GL.BindFramebuffer(GL.FRAMEBUFFER, 0);
    }

    public void ReadFrame(LavaSim sim, LavaSettings s, in MouseInput m, int w, int h, float time, IntPtr bits)
    {
        EnsureTarget(w, h);
        GL.BindFramebuffer(GL.FRAMEBUFFER, _fbo);
        try
        {
            Draw(sim, s, m, w, h, time);
            // GL's bottom-up BGRA layout can be passed to GDI without a per-frame copy or flip.
            GL.glReadPixels(0, 0, w, h, GL.BGRA, GL.UNSIGNED_BYTE, bits);
        }
        finally { GL.BindFramebuffer(GL.FRAMEBUFFER, 0); }
    }

    public void ReadDesktopPass(LavaSim sim,LavaSettings s,in MouseInput m,int w,int h,float time,IntPtr bits,int pass)
    {
        EnsureTarget(w,h);
        GL.BindFramebuffer(GL.FRAMEBUFFER,_fbo);
        try
        {
            Draw(sim,s,m,w,h,time,pass==1?0f:pass==3?s.BackgroundOpacity:1f,pass);
            GL.glReadPixels(0,0,w,h,GL.BGRA,GL.UNSIGNED_BYTE,bits);
        }
        finally { GL.BindFramebuffer(GL.FRAMEBUFFER,0); }
    }

    public void ReadTransparentFrame(LavaSim sim,LavaSettings s,in MouseInput m,int w,int h,float time,IntPtr bits)
    {
        float scale=Math.Clamp(s.RenderScale,.25f,1f);
        int rw=Math.Max(16,(int)(w*scale)),rh=Math.Max(16,(int)(h*scale));
        EnsureTarget(rw,rh);
        try
        {
            GL.BindFramebuffer(GL.FRAMEBUFFER,_fbo);
            Draw(sim,s,m,rw,rh,time,s.BackgroundOpacity);
            if(rw!=w||rh!=h)
            {
                EnsureAlphaTarget(w,h);
                GL.BindFramebuffer(GL.READ_FRAMEBUFFER,_fbo);
                GL.BindFramebuffer(GL.DRAW_FRAMEBUFFER,_alphaFbo);
                GL.BlitFramebuffer(0,0,rw,rh,0,0,w,h,GL.COLOR_BUFFER_BIT,GL.LINEAR);
                GL.BindFramebuffer(GL.FRAMEBUFFER,_alphaFbo);
            }
            GL.glReadPixels(0,0,w,h,GL.BGRA,GL.UNSIGNED_BYTE,bits);
        }
        finally { GL.BindFramebuffer(GL.FRAMEBUFFER,0); }
    }

    void EnsureAlphaTarget(int w,int h)
    {
        if(_alphaFbo!=0&&_alphaW==w&&_alphaH==h)return;
        DeleteAlphaTarget();
        uint texture,fbo;
        GL.glGenTextures(1,&texture);
        GL.glBindTexture(GL.TEXTURE_2D,texture);
        GL.glTexImage2D(GL.TEXTURE_2D,0,(int)GL.RGBA8,w,h,0,GL.RGBA,GL.UNSIGNED_BYTE,IntPtr.Zero);
        GL.glTexParameteri(GL.TEXTURE_2D,GL.TEXTURE_MIN_FILTER,(int)GL.LINEAR);
        GL.glTexParameteri(GL.TEXTURE_2D,GL.TEXTURE_MAG_FILTER,(int)GL.LINEAR);
        GL.GenFramebuffers(1,&fbo);
        GL.BindFramebuffer(GL.FRAMEBUFFER,fbo);
        GL.FramebufferTexture2D(GL.FRAMEBUFFER,GL.COLOR_ATTACHMENT0,GL.TEXTURE_2D,texture,0);
        if(GL.CheckFramebufferStatus(GL.FRAMEBUFFER)!=GL.FRAMEBUFFER_COMPLETE)
        {
            GL.DeleteFramebuffers(1,&fbo);
            GL.glDeleteTextures(1,&texture);
            throw new InvalidOperationException("Could not create the transparent output buffer.");
        }
        _alphaTex=texture;_alphaFbo=fbo;_alphaW=w;_alphaH=h;
    }

    void DeleteAlphaTarget()
    {
        if(_alphaFbo!=0){uint f=_alphaFbo;GL.DeleteFramebuffers(1,&f);_alphaFbo=0;}
        if(_alphaTex!=0){uint t=_alphaTex;GL.glDeleteTextures(1,&t);_alphaTex=0;}
    }

    public void EnsureTarget(int w, int h)
    {
        if (_fbo != 0 && w == _fbW && h == _fbH) return;
        DeleteTarget();
        uint tex, fbo;
        GL.glGenTextures(1, &tex);
        GL.glBindTexture(GL.TEXTURE_2D, tex);
        GL.glTexImage2D(GL.TEXTURE_2D, 0, (int)GL.RGBA8, w, h, 0, GL.RGBA, GL.UNSIGNED_BYTE, IntPtr.Zero);
        GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MIN_FILTER, (int)GL.LINEAR);
        GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MAG_FILTER, (int)GL.LINEAR);
        GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_WRAP_S, (int)GL.CLAMP_TO_EDGE);
        GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_WRAP_T, (int)GL.CLAMP_TO_EDGE);
        GL.GenFramebuffers(1, &fbo);
        GL.BindFramebuffer(GL.FRAMEBUFFER, fbo);
        GL.FramebufferTexture2D(GL.FRAMEBUFFER, GL.COLOR_ATTACHMENT0, GL.TEXTURE_2D, tex, 0);
        uint status = GL.CheckFramebufferStatus(GL.FRAMEBUFFER);
        GL.BindFramebuffer(GL.FRAMEBUFFER, 0);
        if (status != GL.FRAMEBUFFER_COMPLETE)
        {
            GL.DeleteFramebuffers(1, &fbo);
            GL.glDeleteTextures(1, &tex);
            throw new InvalidOperationException($"OpenGL framebuffer incomplete: 0x{status:X}");
        }
        _tex = tex; _fbo = fbo; _fbW = w; _fbH = h;
    }

    public uint TargetFbo => _fbo;

    void DeleteTarget()
    {
        if (_fbo != 0) { uint f = _fbo; GL.DeleteFramebuffers(1, &f); _fbo = 0; }
        if (_tex != 0) { uint t = _tex; GL.glDeleteTextures(1, &t); _tex = 0; }
    }

    /// <summary>Draws into the currently bound framebuffer.</summary>
    public void Draw(LavaSim sim, LavaSettings s, in MouseInput m, int w, int h, float time, float opacity=1f, int desktopPass=0)
    {
        GL.glViewport(0, 0, w, h);
        GL.UseProgram(_prog);
        GL.BindVertexArray(_vao);
        UpdateImageAtlas(s.BlobImageIds ?? Array.Empty<string>());
        GL.glBindTexture(GL.TEXTURE_2D, _imageAtlas);
        GL.Uniform1i(uImages, 0);
        GL.Uniform1i(uImageCount, _imageCount);
        GL.Uniform1f(uImageAmount, Math.Clamp(s.BlobImageAmount, 0f, 1f));

        int n = sim.ExportBlobs(_a, _b, s.Shape);
        int nc = sim.ExportCutters(_c, s, m);

        // Gooeyness -> kernel spread. Larger spread = fields reach further = blobs fuse sooner.
        float spread = 1.35f + Math.Clamp(s.Gooeyness, 0f, 1f) * 0.9f;
        float inv2 = 1f / (spread * spread);
        float threshold = MathF.Pow(1f - inv2, 3f);
        float radius = 0.075f * s.BlobSize;
        float heightK = radius * spread * 0.577f / (1f - inv2) * 0.85f;
        float shapeReach = s.Shape switch
        {
            BlobShape.Round => 1.32f,
            BlobShape.SoftCube => 1.2f,
            BlobShape.Stretchy => 2.5f,
            BlobShape.Teardrop => 3.2f,
            BlobShape.Star => 1.35f,
            _ => 1.0f,
        };

        GL.Uniform2f(uRes, w, h);
        GL.Uniform2f(uWorld, sim.W, sim.H);
        GL.Uniform1f(uTime, time);
        GL.Uniform1i(uCount, n);
        fixed (float* pa = _a) GL.Uniform4fv(uBlobA, Math.Max(n, 1), pa);
        fixed (float* pb = _b) GL.Uniform4fv(uBlobB, Math.Max(n, 1), pb);
        GL.Uniform1i(uCutCount, nc);
        if (nc > 0) fixed (float* pc = _c) GL.Uniform4fv(uCut, nc, pc);
        if (!ReferenceEquals(_uploadedPalette, s))
        {
            SetColor(uHot, s.HotColor);
            SetColor(uCool, s.CoolColor);
            SetColor(uGlow, s.GlowColor);
            SetColor(uBgTop, s.BackgroundTop);
            SetColor(uBgBottom, s.BackgroundBottom);
            _uploadedPalette = s;
        }
        GL.Uniform1i(uShape, (int)s.Shape);
        GL.Uniform1i(uMaterial, (int)s.Material);
        GL.Uniform1f(uInvSpread2, inv2);
        float reach = spread * shapeReach * 1.02f;
        GL.Uniform1f(uReach, reach);
        FillTileLists(n, sim.W, sim.H, reach, w, h);
        GL.Uniform1f(uThreshold, threshold);
        GL.Uniform1f(uHeightK, heightK);
        GL.Uniform1f(uGlowAmt, s.Glow);
        GL.Uniform1f(uGloss, s.Gloss);
        GL.Uniform1f(uOuterGlass, Math.Clamp(s.OuterGlassShine, 0f, 1f));
        GL.Uniform1f(uBackgroundOpacity,Math.Clamp(opacity,0f,1f));
        GL.Uniform1i(uDesktopPass,desktopPass);
        GL.Uniform1f(uRadius, radius);
        GL.Uniform2f(uUp, sim.Up.X, sim.Up.Y);

        GL.glDrawArrays(GL.TRIANGLES, 0, 3);
    }

    void FillTileLists(int count, float worldW, float worldH, float reach, int w, int h)
    {
        bool use = TileCull && count >= 5;
        GL.Uniform1i(uTiles, 1);
        GL.Uniform1i(uUseTiles, use ? 1 : 0);
        if (!use) return;

        const int stride = PackedColumns*4;
        for (int t=0; t<TileColumns*TileRows; t++) _tileIndices[t*stride] = 0;
        float stepX = TileColumns/worldW, stepY = TileRows/worldH;
        // The shader still tests the original circular bound. Inflate this
        // conservative rectangle by a pixel so rounding can't miss an edge.
        float padding = MathF.Max(worldW/w,worldH/h);
        for (int i=0;i<count;i++)
        {
            int j=i*4;
            float radius=_a[j+2]*reach+padding;
            int x0=Math.Clamp((int)MathF.Floor((_a[j]-radius)*stepX),0,TileColumns-1);
            int x1=Math.Clamp((int)MathF.Floor((_a[j]+radius)*stepX),0,TileColumns-1);
            int y0=Math.Clamp((int)MathF.Floor((_a[j+1]-radius)*stepY),0,TileRows-1);
            int y1=Math.Clamp((int)MathF.Floor((_a[j+1]+radius)*stepY),0,TileRows-1);
            for (int y=y0;y<=y1;y++)
                for(int x=x0;x<=x1;x++)
                {
                    int item=(y*TileColumns+x)*stride;
                    int old=_tileIndices[item];
                    _tileIndices[item+4+old]=(byte)i;
                    _tileIndices[item]=(byte)(old+1);
                }
        }

        GL.ActiveTexture(GL.TEXTURE0+1);
        try
        {
            bool fresh=_tileTexture==0;
            if (fresh)
            {
                uint tex; GL.glGenTextures(1,&tex); _tileTexture=tex;
            }
            GL.glBindTexture(GL.TEXTURE_2D,_tileTexture);
            if(fresh)
            {
                GL.glTexImage2D(GL.TEXTURE_2D,0,(int)GL.RGBA8UI,PackedColumns,TileColumns*TileRows,
                    0,GL.RGBA_INTEGER,GL.UNSIGNED_BYTE,IntPtr.Zero);
                GL.glTexParameteri(GL.TEXTURE_2D,GL.TEXTURE_MIN_FILTER,(int)GL.NEAREST);
                GL.glTexParameteri(GL.TEXTURE_2D,GL.TEXTURE_MAG_FILTER,(int)GL.NEAREST);
            }
            fixed(byte* bits=_tileIndices)
                GL.glTexSubImage2D(GL.TEXTURE_2D,0,0,0,PackedColumns,TileColumns*TileRows,
                    GL.RGBA_INTEGER,GL.UNSIGNED_BYTE,(IntPtr)bits);
        }
        finally { GL.ActiveTexture(GL.TEXTURE0); }
    }

    void UpdateImageAtlas(string[] ids)
    {
        if (ReferenceEquals(ids, _imageSelection)) return;
        _imageSelection = ids;
        DeleteImages();
        if (ids.Length == 0) return;
        try
        {
            using var bitmap = BlobImages.BuildAtlas(ids, out int count, _imageDirectory);
            if (bitmap is null || count <= 0) return;
            uint tex;
            GL.glGenTextures(1, &tex);
            _imageAtlas = tex;
            GL.glBindTexture(GL.TEXTURE_2D, tex);
            var pix = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                GL.glTexImage2D(GL.TEXTURE_2D, 0, (int)GL.RGBA8, bitmap.Width, bitmap.Height,
                    0, GL.BGRA, GL.UNSIGNED_BYTE, pix.Scan0);
            }
            finally { bitmap.UnlockBits(pix); }
            GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MIN_FILTER, (int)GL.LINEAR);
            GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MAG_FILTER, (int)GL.LINEAR);
            GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_WRAP_S, (int)GL.CLAMP_TO_EDGE);
            GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_WRAP_T, (int)GL.CLAMP_TO_EDGE);
            _imageCount = count;
        }
        catch (Exception ex)
        {
            DeleteImages();
            Log.Write("Couldn't load blob images: " + ex.Message);
        }
    }

    void DeleteImages()
    {
        if (_imageAtlas != 0) { uint t = _imageAtlas; GL.glDeleteTextures(1, &t); _imageAtlas = 0; }
        _imageCount = 0;
    }

    static void SetColor(int loc, string hex)
    {
        var c = ColorUtil.Parse(hex);
        GL.Uniform3f(loc, ColorUtil.ToLinear(c.R), ColorUtil.ToLinear(c.G), ColorUtil.ToLinear(c.B));
    }

    public void Dispose()
    {
        DeleteImages();
        DeleteAlphaTarget();
        if (_tileTexture != 0) { uint t = _tileTexture; GL.glDeleteTextures(1,&t); _tileTexture=0; }
        DeleteTarget();
        if (_vao != 0) { uint v = _vao; GL.DeleteVertexArrays(1, &v); _vao = 0; }
        if (_prog != 0) { GL.DeleteProgram(_prog); _prog = 0; }
    }
}

internal static class ColorUtil
{
    public static Color Parse(string hex)
    {
        try
        {
            hex = hex.Trim().TrimStart('#');
            if (hex.Length == 6)
                return Color.FromArgb(Convert.ToInt32(hex[..2], 16), Convert.ToInt32(hex.Substring(2, 2), 16), Convert.ToInt32(hex.Substring(4, 2), 16));
        }
        catch { }
        return Color.Magenta;
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static float ToLinear(byte v)
    {
        float c = v / 255f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }
}
