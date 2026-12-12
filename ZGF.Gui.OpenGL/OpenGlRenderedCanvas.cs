using System.Numerics;
using System.Runtime.InteropServices;
using ZGF.Fonts;
using static GL46;
using static OpenGLSandbox.OpenGlUtils;

namespace ZGF.Gui.OpenGL;

public sealed unsafe class OpenGlRenderedCanvas : RenderedCanvasBase, IDisposable
{
    private readonly GlSharedResources _shared;

    private uint _rectVao, _glyphVao, _imageVao, _shadowVao, _shapeVao;
    private uint _rectInstanceVbo, _glyphInstanceVbo, _imageInstanceVbo, _shadowInstanceVbo, _shapeInstanceVbo;
    // Current element capacity of each instance VBO. The CPU staging arrays grow without
    // bound (see RenderedCanvasBase.EnsureCapacity), so a content-heavy frame — e.g. a
    // minified file with very long lines, whose whole text is shaped per visible row — can
    // stage far more instances than the initial Max* sizes. We grow the GPU buffers to match
    // rather than overrun them: a glBufferSubData past the buffer's size is GL_INVALID_VALUE.
    private int _rectVboCap, _glyphVboCap, _imageVboCap, _shadowVboCap, _shapeVboCap;
    private uint _clipUbo;

    // glDrawArraysInstancedBaseInstance is GL 4.2+. When available we pass the batch's
    // first-instance offset directly and leave the VAO's instance-attribute pointers at
    // offset 0, avoiding the per-draw glVertexAttribPointer rebind. macOS caps GL at 4.1
    // but routes to the Metal backend, so this path is exercised on Windows/Linux, where
    // the forward-compatible context typically reports the driver's real (>= 4.2) version.
    private readonly bool _useBaseInstance;

    private int _atlasUploads;

    public OpenGlRenderedCanvas(
        int width, int height,
        FreeTypeFontBackend fonts,
        FontHandle defaultFont,
        GlSharedResources shared,
        float dpiScale = 1f)
        : base(width, height, fonts, defaultFont, dpiScale)
    {
        _shared = shared;

        _useBaseInstance = DetectBaseInstanceSupport();
        UploadProjection();
        SetupInstanceBuffers();
        SetupClipUbo();
    }

    private static bool DetectBaseInstanceSupport()
    {
        int major = 0, minor = 0;
        glGetIntegerv(GL_MAJOR_VERSION, &major);
        glGetIntegerv(GL_MINOR_VERSION, &minor);
        // A driver can report 4.2 and still not hand out the entry point; calling it then means a
        // null-pointer jump, so the loaded pointer has the final say over the reported version.
        return (major > 4 || (major == 4 && minor >= 2))
               && IsLoaded("glDrawArraysInstancedBaseInstance");
    }

    protected override void OnResize(int width, int height) => UploadProjection();

    /// <summary>Reads the framebuffer back as top-down RGBA (PNG row order) at device-pixel size.
    /// Must run with this canvas's GL context current and after the frame is drawn but before the
    /// buffer swap, so the back buffer still holds the rendered content. RGBA is 4 bytes/pixel, so
    /// the default pack alignment already matches the row stride.</summary>
    public byte[] ReadFramebufferRgba(out int width, out int height)
    {
        width = (int)MathF.Round(Width * DpiScale);
        height = (int)MathF.Round(Height * DpiScale);
        var buf = new byte[width * height * 4];
        fixed (byte* p = buf)
            glReadPixels(0, 0, width, height, GL_RGBA, GL_UNSIGNED_BYTE, p);

        var rowBytes = width * 4;
        var flipped = new byte[buf.Length];
        for (var y = 0; y < height; y++)
            Array.Copy(buf, (height - 1 - y) * rowBytes, flipped, y * rowBytes, rowBytes);
        return flipped;
    }

    protected override bool TryGetImage(string imageId, out uint textureId, out Size size) =>
        _shared.ImageManager.TryGetImage(imageId, out textureId, out size);
    public override void LoadImageFromFile(string path) => _shared.ImageManager.LoadImageFromFile(path);
    public override bool CreateOrUpdateRgbaImage(string imageId, int widthPx, int heightPx, ReadOnlySpan<byte> rgbaTopDown) => _shared.ImageManager.CreateOrUpdateRgbaImage(imageId, widthPx, heightPx, rgbaTopDown);
    public override bool SupportsSharedTextures(SharedTextureKind kind) => _shared.ImageManager.SupportsSharedTextures(kind);
    public override GpuAdapterLuid? GpuAdapter => _shared.ImageManager.GpuAdapter;
    public override bool CreateOrUpdateSharedTextureImage(string imageId, in SharedTexture texture) => _shared.ImageManager.CreateOrUpdateSharedTextureImage(imageId, texture);
    protected override Vector4 GetImageSrcUv(string imageId) => _shared.ImageManager.GetSrcUv(imageId);
    public override bool HasImage(string imageId) => _shared.ImageManager.HasImage(imageId);
    public override void RemoveImage(string imageId) => _shared.ImageManager.RemoveImage(imageId);

    protected override void UploadRectInstances(RectInstance[] data, int count)
    {
        if (count == 0) return;
        EnsureInstanceCapacity(_rectInstanceVbo, ref _rectVboCap, count, sizeof(RectInstance));
        glBindBuffer(GL_ARRAY_BUFFER, _rectInstanceVbo);
        fixed (RectInstance* ptr = &data[0])
            glBufferSubData(GL_ARRAY_BUFFER, 0, count * sizeof(RectInstance), ptr);
    }

    protected override void UploadGlyphInstances(GlyphInstance[] data, int count)
    {
        if (count == 0) return;
        EnsureInstanceCapacity(_glyphInstanceVbo, ref _glyphVboCap, count, sizeof(GlyphInstance));
        glBindBuffer(GL_ARRAY_BUFFER, _glyphInstanceVbo);
        fixed (GlyphInstance* ptr = &data[0])
            glBufferSubData(GL_ARRAY_BUFFER, 0, count * sizeof(GlyphInstance), ptr);
    }

    protected override void UploadImageInstances(ImageInstance[] data, int count)
    {
        if (count == 0) return;
        EnsureInstanceCapacity(_imageInstanceVbo, ref _imageVboCap, count, sizeof(ImageInstance));
        glBindBuffer(GL_ARRAY_BUFFER, _imageInstanceVbo);
        fixed (ImageInstance* ptr = &data[0])
            glBufferSubData(GL_ARRAY_BUFFER, 0, count * sizeof(ImageInstance), ptr);
    }

    protected override void UploadShadowInstances(ShadowInstance[] data, int count)
    {
        if (count == 0) return;
        EnsureInstanceCapacity(_shadowInstanceVbo, ref _shadowVboCap, count, sizeof(ShadowInstance));
        glBindBuffer(GL_ARRAY_BUFFER, _shadowInstanceVbo);
        fixed (ShadowInstance* ptr = &data[0])
            glBufferSubData(GL_ARRAY_BUFFER, 0, count * sizeof(ShadowInstance), ptr);
    }

    // Reallocates the buffer's data store (orphaning the old one) when the staged instance
    // count outgrows it. glBufferData on the same buffer id keeps the VAO attribute bindings
    // valid — they reference the buffer object, not its size. Growth is geometric so a file
    // that steadily needs more instances doesn't reallocate every frame.
    private void EnsureInstanceCapacity(uint vbo, ref int capacity, int count, int elemSize)
    {
        if (count <= capacity) return;
        var newCap = Math.Max(count, capacity * 2);
        glBindBuffer(GL_ARRAY_BUFFER, vbo);
        glBufferData(GL_ARRAY_BUFFER, newCap * elemSize, (void*)0, GL_DYNAMIC_DRAW);
        AssertNoGlError();
        capacity = newCap;
    }

    protected override void UploadShapeInstances(ShapeInstance[] data, int count)
    {
        if (count == 0) return;
        EnsureInstanceCapacity(_shapeInstanceVbo, ref _shapeVboCap, count, sizeof(ShapeInstance));
        glBindBuffer(GL_ARRAY_BUFFER, _shapeInstanceVbo);
        fixed (ShapeInstance* ptr = &data[0])
            glBufferSubData(GL_ARRAY_BUFFER, 0, count * sizeof(ShapeInstance), ptr);
    }

    protected override void UploadClips(ReadOnlySpan<Vector4> clips, int count)
    {
        glBindBuffer(GL_UNIFORM_BUFFER, _clipUbo);
        if (clips.Length == 0) return;
        fixed (Vector4* ptr = &clips[0])
            glBufferSubData(GL_UNIFORM_BUFFER, 0, clips.Length * sizeof(Vector4), ptr);
    }

    protected override void UpdateAtlasIfDirty()
    {
        _shared.UploadAtlasIfDirty(ref _atlasUploads);
        LastFrameUploadCount = _atlasUploads;
    }

    protected override void IssueDraws(IReadOnlyList<DrawCall> drawCalls)
    {
        // Per-frame setup: the shared shaders' projection uniform is overwritten by
        // every OTHER canvas that calls UploadProjection, so we must re-establish
        // this canvas's projection at the start of every frame. Same logic applies
        // to glViewport: it's per-context, but it's also per-context state we need
        // to set explicitly when this canvas gets time to draw (window/framebuffer
        // resizes don't auto-update viewport on subsequent context-make-currents).
        UploadProjection();
        glViewport(0, 0, DeviceWidth, DeviceHeight);
        glBindBufferBase(GL_UNIFORM_BUFFER, 0, _clipUbo);

        if (drawCalls.Count == 0) return;

        glDisable(GL_DEPTH_TEST);
        glEnable(GL_BLEND);
        // Separate alpha factors so the destination alpha ends up as real coverage. The usual
        // (SRC_ALPHA, ONE_MINUS_SRC_ALPHA) applied to alpha squares it — a half-covered edge over
        // a cleared framebuffer lands at 0.25 instead of 0.5. Invisible on an opaque window,
        // a soft halo on a transparent one (popups).
        glBlendFuncSeparate(
            GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA,
            GL_ONE, GL_ONE_MINUS_SRC_ALPHA);
        glActiveTexture(GL_TEXTURE0);

        var atlasTex = _shared.FontAtlasTextureId;
        DrawKind boundKind = (DrawKind)255;
        uint boundTexture = 0;

        for (var idx = 0; idx < drawCalls.Count; idx++)
        {
            var call = drawCalls[idx];
            if (call.Kind != boundKind)
            {
                switch (call.Kind)
                {
                    case DrawKind.Rect:
                        glUseProgram(_shared.RectShader);
                        glBindVertexArray(_rectVao);
                        break;
                    case DrawKind.Glyph:
                        glUseProgram(_shared.GlyphShader);
                        glBindVertexArray(_glyphVao);
                        glBindTexture(GL_TEXTURE_2D, atlasTex);
                        boundTexture = atlasTex;
                        break;
                    case DrawKind.Image:
                        glUseProgram(_shared.ImageShader);
                        glBindVertexArray(_imageVao);
                        boundTexture = 0;
                        break;
                    case DrawKind.Shadow:
                        glUseProgram(_shared.ShadowShader);
                        glBindVertexArray(_shadowVao);
                        break;
                    case DrawKind.Shape:
                        glUseProgram(_shared.ShapeShader);
                        glBindVertexArray(_shapeVao);
                        break;
                }
                boundKind = call.Kind;
            }

            if (call.Kind == DrawKind.Image && call.TextureId != boundTexture)
            {
                glBindTexture(GL_TEXTURE_2D, call.TextureId);
                boundTexture = call.TextureId;
            }

            // baseInstance offsets the per-instance attribute fetch, so the VAO keeps its
            // setup-time offset-0 pointers and no per-draw rebind is needed. Older drivers
            // (< GL 4.2) fall back to rebinding the instance attribute pointers per draw.
            if (_useBaseInstance)
            {
                glDrawArraysInstancedBaseInstance(GL_TRIANGLES, 0, 6, call.InstanceCount, (uint)call.InstanceStart);
            }
            else
            {
                switch (call.Kind)
                {
                    case DrawKind.Rect: RebindRectInstancePointers(call.InstanceStart); break;
                    case DrawKind.Glyph: RebindGlyphInstancePointers(call.InstanceStart); break;
                    case DrawKind.Image: RebindImageInstancePointers(call.InstanceStart); break;
                    case DrawKind.Shadow: RebindShadowInstancePointers(call.InstanceStart); break;
                    case DrawKind.Shape: RebindShapeInstancePointers(call.InstanceStart); break;
                }

                glDrawArraysInstanced(GL_TRIANGLES, 0, 6, call.InstanceCount);
            }
        }

        glBindVertexArray(0);
    }

    private void UploadProjection()
    {
        var p = Projection;
        var ptr = &p.M11;
        glUseProgram(_shared.RectShader);
        glUniformMatrix4fv(_shared.RectProjLoc, 1, false, ptr);
        glUniform4f(_shared.RectCanvasMetricsLoc, ProjectionWidth, ProjectionHeight, DeviceWidth, DeviceHeight);
        glUseProgram(_shared.GlyphShader);
        glUniformMatrix4fv(_shared.GlyphProjLoc, 1, false, ptr);
        glUseProgram(_shared.ImageShader);
        glUniformMatrix4fv(_shared.ImageProjLoc, 1, false, ptr);
        glUniform4f(_shared.ImageCanvasMetricsLoc, ProjectionWidth, ProjectionHeight, DeviceWidth, DeviceHeight);
        glUseProgram(_shared.ShadowShader);
        glUniformMatrix4fv(_shared.ShadowProjLoc, 1, false, ptr);
        glUseProgram(_shared.ShapeShader);
        glUniformMatrix4fv(_shared.ShapeProjLoc, 1, false, ptr);
        AssertNoGlError();
    }

    private void SetupInstanceBuffers()
    {
        _rectInstanceVbo = AllocInstanceVbo(MaxRects * sizeof(RectInstance));
        _glyphInstanceVbo = AllocInstanceVbo(MaxGlyphs * sizeof(GlyphInstance));
        _imageInstanceVbo = AllocInstanceVbo(MaxImages * sizeof(ImageInstance));
        _shadowInstanceVbo = AllocInstanceVbo(MaxShadows * sizeof(ShadowInstance));
        _shapeInstanceVbo = AllocInstanceVbo(MaxShapes * sizeof(ShapeInstance));

        _rectVboCap = MaxRects;
        _glyphVboCap = MaxGlyphs;
        _imageVboCap = MaxImages;
        _shadowVboCap = MaxShadows;
        _shapeVboCap = MaxShapes;

        _rectVao = CreateRectVao();
        _glyphVao = CreateGlyphVao();
        _imageVao = CreateImageVao();
        _shadowVao = CreateShadowVao();
        _shapeVao = CreateShapeVao();
    }

    private uint AllocInstanceVbo(int sizeBytes)
    {
        uint vbo;
        glGenBuffers(1, &vbo);
        glBindBuffer(GL_ARRAY_BUFFER, vbo);
        glBufferData(GL_ARRAY_BUFFER, sizeBytes, (void*)0, GL_DYNAMIC_DRAW);
        AssertNoGlError();
        return vbo;
    }

    private uint CreateRectVao()
    {
        uint vao;
        glGenVertexArrays(1, &vao);
        glBindVertexArray(vao);
        glBindBuffer(GL_ARRAY_BUFFER, _shared.UnitQuadVbo);
        glVertexAttribPointer(0, 2, GL_FLOAT, false, 2 * sizeof(float), (void*)0);
        glEnableVertexAttribArray(0);
        glBindBuffer(GL_ARRAY_BUFFER, _rectInstanceVbo);
        var stride = sizeof(RectInstance);
        AddFloatInstanceAttrib(1, 4, stride, OffsetOf<RectInstance>(nameof(RectInstance.Rect)));
        AddFloatInstanceAttrib(2, 4, stride, OffsetOf<RectInstance>(nameof(RectInstance.BorderRadius)));
        AddFloatInstanceAttrib(3, 4, stride, OffsetOf<RectInstance>(nameof(RectInstance.BorderSize)));
        AddUintInstanceAttrib(4, stride, OffsetOf<RectInstance>(nameof(RectInstance.BgColor)));
        AddUintInstanceAttrib(5, stride, OffsetOf<RectInstance>(nameof(RectInstance.BorderColorTop)));
        AddUintInstanceAttrib(6, stride, OffsetOf<RectInstance>(nameof(RectInstance.BorderColorRight)));
        AddUintInstanceAttrib(7, stride, OffsetOf<RectInstance>(nameof(RectInstance.BorderColorBottom)));
        AddUintInstanceAttrib(8, stride, OffsetOf<RectInstance>(nameof(RectInstance.BorderColorLeft)));
        AddUintInstanceAttrib(9, stride, OffsetOf<RectInstance>(nameof(RectInstance.ClipIndex)));
        glBindVertexArray(0);
        AssertNoGlError();
        return vao;
    }

    private uint CreateGlyphVao()
    {
        uint vao;
        glGenVertexArrays(1, &vao);
        glBindVertexArray(vao);
        glBindBuffer(GL_ARRAY_BUFFER, _shared.UnitQuadVbo);
        glVertexAttribPointer(0, 2, GL_FLOAT, false, 2 * sizeof(float), (void*)0);
        glEnableVertexAttribArray(0);
        glBindBuffer(GL_ARRAY_BUFFER, _glyphInstanceVbo);
        var stride = sizeof(GlyphInstance);
        AddFloatInstanceAttrib(1, 4, stride, OffsetOf<GlyphInstance>(nameof(GlyphInstance.Rect)));
        AddFloatInstanceAttrib(2, 4, stride, OffsetOf<GlyphInstance>(nameof(GlyphInstance.AtlasUV)));
        AddUintInstanceAttrib(3, stride, OffsetOf<GlyphInstance>(nameof(GlyphInstance.Color)));
        AddUintInstanceAttrib(4, stride, OffsetOf<GlyphInstance>(nameof(GlyphInstance.ClipIndex)));
        AddFloatInstanceAttrib(5, 1, stride, OffsetOf<GlyphInstance>(nameof(GlyphInstance.Rotation)));
        glBindVertexArray(0);
        AssertNoGlError();
        return vao;
    }

    private uint CreateImageVao()
    {
        uint vao;
        glGenVertexArrays(1, &vao);
        glBindVertexArray(vao);
        glBindBuffer(GL_ARRAY_BUFFER, _shared.UnitQuadVbo);
        glVertexAttribPointer(0, 2, GL_FLOAT, false, 2 * sizeof(float), (void*)0);
        glEnableVertexAttribArray(0);
        glBindBuffer(GL_ARRAY_BUFFER, _imageInstanceVbo);
        var stride = sizeof(ImageInstance);
        AddFloatInstanceAttrib(1, 4, stride, OffsetOf<ImageInstance>(nameof(ImageInstance.Rect)));
        AddFloatInstanceAttrib(2, 4, stride, OffsetOf<ImageInstance>(nameof(ImageInstance.SrcUV)));
        AddUintInstanceAttrib(3, stride, OffsetOf<ImageInstance>(nameof(ImageInstance.Tint)));
        AddUintInstanceAttrib(4, stride, OffsetOf<ImageInstance>(nameof(ImageInstance.ClipIndex)));
        AddFloatInstanceAttrib(5, 1, stride, OffsetOf<ImageInstance>(nameof(ImageInstance.Rotation)));
        AddFloatInstanceAttrib(6, 4, stride, OffsetOf<ImageInstance>(nameof(ImageInstance.CornerRadius)));
        glBindVertexArray(0);
        AssertNoGlError();
        return vao;
    }

    private uint CreateShadowVao()
    {
        uint vao;
        glGenVertexArrays(1, &vao);
        glBindVertexArray(vao);
        glBindBuffer(GL_ARRAY_BUFFER, _shared.UnitQuadVbo);
        glVertexAttribPointer(0, 2, GL_FLOAT, false, 2 * sizeof(float), (void*)0);
        glEnableVertexAttribArray(0);
        glBindBuffer(GL_ARRAY_BUFFER, _shadowInstanceVbo);
        var stride = sizeof(ShadowInstance);
        AddFloatInstanceAttrib(1, 4, stride, OffsetOf<ShadowInstance>(nameof(ShadowInstance.OuterRect)));
        AddFloatInstanceAttrib(2, 4, stride, OffsetOf<ShadowInstance>(nameof(ShadowInstance.ShadowRect)));
        AddFloatInstanceAttrib(3, 4, stride, OffsetOf<ShadowInstance>(nameof(ShadowInstance.BorderRadius)));
        AddFloatInstanceAttrib(4, 1, stride, OffsetOf<ShadowInstance>(nameof(ShadowInstance.Sigma)));
        AddUintInstanceAttrib(5, stride, OffsetOf<ShadowInstance>(nameof(ShadowInstance.Color)));
        AddUintInstanceAttrib(6, stride, OffsetOf<ShadowInstance>(nameof(ShadowInstance.ClipIndex)));
        glBindVertexArray(0);
        AssertNoGlError();
        return vao;
    }

    private uint CreateShapeVao()
    {
        uint vao;
        glGenVertexArrays(1, &vao);
        glBindVertexArray(vao);
        glBindBuffer(GL_ARRAY_BUFFER, _shared.UnitQuadVbo);
        glVertexAttribPointer(0, 2, GL_FLOAT, false, 2 * sizeof(float), (void*)0);
        glEnableVertexAttribArray(0);
        glBindBuffer(GL_ARRAY_BUFFER, _shapeInstanceVbo);
        var stride = sizeof(ShapeInstance);
        AddFloatInstanceAttrib(1, 4, stride, OffsetOf<ShapeInstance>(nameof(ShapeInstance.OuterRect)));
        AddFloatInstanceAttrib(2, 4, stride, OffsetOf<ShapeInstance>(nameof(ShapeInstance.ShapeData)));
        AddFloatInstanceAttrib(3, 4, stride, OffsetOf<ShapeInstance>(nameof(ShapeInstance.ShapeData2)));
        AddFloatInstanceAttrib(4, 1, stride, OffsetOf<ShapeInstance>(nameof(ShapeInstance.HalfWidth)));
        AddUintInstanceAttrib(5, stride, OffsetOf<ShapeInstance>(nameof(ShapeInstance.Color)));
        AddUintInstanceAttrib(6, stride, OffsetOf<ShapeInstance>(nameof(ShapeInstance.ShapeType)));
        AddUintInstanceAttrib(7, stride, OffsetOf<ShapeInstance>(nameof(ShapeInstance.ClipIndex)));
        AddUintInstanceAttrib(8, stride, OffsetOf<ShapeInstance>(nameof(ShapeInstance.Color2)));
        AddUintInstanceAttrib(9, stride, OffsetOf<ShapeInstance>(nameof(ShapeInstance.Flags)));
        glBindVertexArray(0);
        AssertNoGlError();
        return vao;
    }

    private static void AddFloatInstanceAttrib(uint index, int components, int stride, int offset)
    {
        glVertexAttribPointer(index, components, GL_FLOAT, false, stride, (void*)offset);
        glEnableVertexAttribArray(index);
        glVertexAttribDivisor(index, 1);
    }

    private static void AddUintInstanceAttrib(uint index, int stride, int offset)
    {
        glVertexAttribIPointer(index, 1, GL_UNSIGNED_INT, stride, (void*)offset);
        glEnableVertexAttribArray(index);
        glVertexAttribDivisor(index, 1);
    }

    private static void SetFloatInstancePointer(uint index, int components, int stride, int offset)
    {
        glVertexAttribPointer(index, components, GL_FLOAT, false, stride, (void*)offset);
    }

    private static void SetUintInstancePointer(uint index, int stride, int offset)
    {
        glVertexAttribIPointer(index, 1, GL_UNSIGNED_INT, stride, (void*)offset);
    }

    private static int OffsetOf<T>(string field) => (int)Marshal.OffsetOf<T>(field);

    private void RebindRectInstancePointers(int firstInstance)
    {
        glBindBuffer(GL_ARRAY_BUFFER, _rectInstanceVbo);
        var stride = sizeof(RectInstance);
        var baseBytes = firstInstance * stride;
        SetFloatInstancePointer(1, 4, stride, baseBytes + OffsetOf<RectInstance>(nameof(RectInstance.Rect)));
        SetFloatInstancePointer(2, 4, stride, baseBytes + OffsetOf<RectInstance>(nameof(RectInstance.BorderRadius)));
        SetFloatInstancePointer(3, 4, stride, baseBytes + OffsetOf<RectInstance>(nameof(RectInstance.BorderSize)));
        SetUintInstancePointer(4, stride, baseBytes + OffsetOf<RectInstance>(nameof(RectInstance.BgColor)));
        SetUintInstancePointer(5, stride, baseBytes + OffsetOf<RectInstance>(nameof(RectInstance.BorderColorTop)));
        SetUintInstancePointer(6, stride, baseBytes + OffsetOf<RectInstance>(nameof(RectInstance.BorderColorRight)));
        SetUintInstancePointer(7, stride, baseBytes + OffsetOf<RectInstance>(nameof(RectInstance.BorderColorBottom)));
        SetUintInstancePointer(8, stride, baseBytes + OffsetOf<RectInstance>(nameof(RectInstance.BorderColorLeft)));
        SetUintInstancePointer(9, stride, baseBytes + OffsetOf<RectInstance>(nameof(RectInstance.ClipIndex)));
    }

    private void RebindGlyphInstancePointers(int firstInstance)
    {
        glBindBuffer(GL_ARRAY_BUFFER, _glyphInstanceVbo);
        var stride = sizeof(GlyphInstance);
        var baseBytes = firstInstance * stride;
        SetFloatInstancePointer(1, 4, stride, baseBytes + OffsetOf<GlyphInstance>(nameof(GlyphInstance.Rect)));
        SetFloatInstancePointer(2, 4, stride, baseBytes + OffsetOf<GlyphInstance>(nameof(GlyphInstance.AtlasUV)));
        SetUintInstancePointer(3, stride, baseBytes + OffsetOf<GlyphInstance>(nameof(GlyphInstance.Color)));
        SetUintInstancePointer(4, stride, baseBytes + OffsetOf<GlyphInstance>(nameof(GlyphInstance.ClipIndex)));
        SetFloatInstancePointer(5, 1, stride, baseBytes + OffsetOf<GlyphInstance>(nameof(GlyphInstance.Rotation)));
    }

    private void RebindImageInstancePointers(int firstInstance)
    {
        glBindBuffer(GL_ARRAY_BUFFER, _imageInstanceVbo);
        var stride = sizeof(ImageInstance);
        var baseBytes = firstInstance * stride;
        SetFloatInstancePointer(1, 4, stride, baseBytes + OffsetOf<ImageInstance>(nameof(ImageInstance.Rect)));
        SetFloatInstancePointer(2, 4, stride, baseBytes + OffsetOf<ImageInstance>(nameof(ImageInstance.SrcUV)));
        SetUintInstancePointer(3, stride, baseBytes + OffsetOf<ImageInstance>(nameof(ImageInstance.Tint)));
        SetUintInstancePointer(4, stride, baseBytes + OffsetOf<ImageInstance>(nameof(ImageInstance.ClipIndex)));
        SetFloatInstancePointer(5, 1, stride, baseBytes + OffsetOf<ImageInstance>(nameof(ImageInstance.Rotation)));
        SetFloatInstancePointer(6, 4, stride, baseBytes + OffsetOf<ImageInstance>(nameof(ImageInstance.CornerRadius)));
    }

    private void RebindShadowInstancePointers(int firstInstance)
    {
        glBindBuffer(GL_ARRAY_BUFFER, _shadowInstanceVbo);
        var stride = sizeof(ShadowInstance);
        var baseBytes = firstInstance * stride;
        SetFloatInstancePointer(1, 4, stride, baseBytes + OffsetOf<ShadowInstance>(nameof(ShadowInstance.OuterRect)));
        SetFloatInstancePointer(2, 4, stride, baseBytes + OffsetOf<ShadowInstance>(nameof(ShadowInstance.ShadowRect)));
        SetFloatInstancePointer(3, 4, stride, baseBytes + OffsetOf<ShadowInstance>(nameof(ShadowInstance.BorderRadius)));
        SetFloatInstancePointer(4, 1, stride, baseBytes + OffsetOf<ShadowInstance>(nameof(ShadowInstance.Sigma)));
        SetUintInstancePointer(5, stride, baseBytes + OffsetOf<ShadowInstance>(nameof(ShadowInstance.Color)));
        SetUintInstancePointer(6, stride, baseBytes + OffsetOf<ShadowInstance>(nameof(ShadowInstance.ClipIndex)));
    }

    private void RebindShapeInstancePointers(int firstInstance)
    {
        glBindBuffer(GL_ARRAY_BUFFER, _shapeInstanceVbo);
        var stride = sizeof(ShapeInstance);
        var baseBytes = firstInstance * stride;
        SetFloatInstancePointer(1, 4, stride, baseBytes + OffsetOf<ShapeInstance>(nameof(ShapeInstance.OuterRect)));
        SetFloatInstancePointer(2, 4, stride, baseBytes + OffsetOf<ShapeInstance>(nameof(ShapeInstance.ShapeData)));
        SetFloatInstancePointer(3, 4, stride, baseBytes + OffsetOf<ShapeInstance>(nameof(ShapeInstance.ShapeData2)));
        SetFloatInstancePointer(4, 1, stride, baseBytes + OffsetOf<ShapeInstance>(nameof(ShapeInstance.HalfWidth)));
        SetUintInstancePointer(5, stride, baseBytes + OffsetOf<ShapeInstance>(nameof(ShapeInstance.Color)));
        SetUintInstancePointer(6, stride, baseBytes + OffsetOf<ShapeInstance>(nameof(ShapeInstance.ShapeType)));
        SetUintInstancePointer(7, stride, baseBytes + OffsetOf<ShapeInstance>(nameof(ShapeInstance.ClipIndex)));
        SetUintInstancePointer(8, stride, baseBytes + OffsetOf<ShapeInstance>(nameof(ShapeInstance.Color2)));
        SetUintInstancePointer(9, stride, baseBytes + OffsetOf<ShapeInstance>(nameof(ShapeInstance.Flags)));
    }

    private void SetupClipUbo()
    {
        uint ubo;
        glGenBuffers(1, &ubo);
        glBindBuffer(GL_UNIFORM_BUFFER, ubo);
        // The rects, the rounded rects and the radii of the ClipRects block, MaxClips of each.
        glBufferData(GL_UNIFORM_BUFFER, MaxClips * 3 * sizeof(Vector4), (void*)0, GL_DYNAMIC_DRAW);
        glBindBufferBase(GL_UNIFORM_BUFFER, 0, ubo);
        AssertNoGlError();
        _clipUbo = ubo;
    }

    protected override void HoldTexture(uint textureId) => _shared.ImageManager.HoldTexture(textureId);

    protected override void ReleaseTexture(uint textureId) => _shared.ImageManager.ReleaseTexture(textureId);

    public void Dispose()
    {
        AbortFrame();
        DeleteBuffer(ref _rectInstanceVbo);
        DeleteBuffer(ref _glyphInstanceVbo);
        DeleteBuffer(ref _imageInstanceVbo);
        DeleteBuffer(ref _shadowInstanceVbo);
        DeleteBuffer(ref _shapeInstanceVbo);
        DeleteBuffer(ref _clipUbo);
        DeleteVao(ref _rectVao);
        DeleteVao(ref _glyphVao);
        DeleteVao(ref _imageVao);
        DeleteVao(ref _shadowVao);
        DeleteVao(ref _shapeVao);
    }

    private static void DeleteBuffer(ref uint buf)
    {
        if (buf == 0) return;
        var id = buf;
        glDeleteBuffers(1, &id);
        buf = 0;
    }

    private static void DeleteVao(ref uint vao)
    {
        if (vao == 0) return;
        var id = vao;
        glDeleteVertexArrays(1, &id);
        vao = 0;
    }
}
